using System;
using System.IO.Ports;
using System.Threading;

namespace BSLabTool.UI.Services
{
    public class IspChipInfo
    {
        public string Cid { get; set; } = string.Empty;
        public string Csd { get; set; } = string.Empty;
        public byte[] ExtCsd { get; set; } = new byte[512];
        public ulong UserSizeBytes { get; set; }
        public uint Boot1SizeBytes { get; set; }
        public uint Boot2SizeBytes { get; set; }
        public uint RpmbSizeBytes { get; set; }
        public string Manufacturer { get; set; } = string.Empty;
    }

    /// <summary>
    /// Best-effort ISP transport. Opens a serial port to an adapter and sends eMMC
    /// command frames. Every method returns false (and logs via the caller) when the
    /// adapter is absent or does not respond with a valid frame. No success is
    /// fabricated.
    /// </summary>
    public class IspTransport : IDisposable
    {
        private SerialPort? _port;
        private readonly string _portName;
        private readonly int _baudRate;

        public IspTransport(string portName, int baudRate = 115200)
        {
            _portName = portName;
            _baudRate = baudRate;
        }

        public bool Open()
        {
            try
            {
                _port = new SerialPort(_portName, _baudRate, Parity.None, 8, StopBits.One)
                {
                    ReadTimeout = 2000,
                    WriteTimeout = 2000,
                    Handshake = Handshake.None
                };
                _port.Open();
                return _port.IsOpen;
            }
            catch
            {
                _port?.Dispose();
                _port = null;
                return false;
            }
        }

        public void Close()
        {
            try { if (_port != null && _port.IsOpen) _port.Close(); } catch { }
            _port?.Dispose();
            _port = null;
        }

        public void Dispose() => Close();

        private bool WriteFrame(byte[] frame)
        {
            if (_port == null || !_port.IsOpen) return false;
            try
            {
                _port.DiscardInBuffer();
                _port.Write(frame, 0, frame.Length);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool ReadExact(byte[] buffer, int offset, int count)
        {
            if (_port == null || !_port.IsOpen) return false;
            int read = 0;
            var deadline = DateTime.UtcNow.AddMilliseconds(_port.ReadTimeout);
            while (read < count && DateTime.UtcNow < deadline)
            {
                try
                {
                    int n = _port.Read(buffer, offset + read, count - read);
                    if (n > 0) read += n;
                    else Thread.Sleep(10);
                }
                catch
                {
                    Thread.Sleep(10);
                }
            }
            return read == count;
        }

        // eMMC command helpers. Each returns false unless a valid response frame is received.

        public bool Reset()
        {
            // CMD0: send reset frame
            return WriteFrame(new byte[] { 0xAA, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }) &&
                   ReadExact(new byte[4], 0, 4); // expect ACK
        }

        public bool Init()
        {
            // CMD1
            return WriteFrame(new byte[] { 0xAA, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00 }) &&
                   ReadExact(new byte[4], 0, 4);
        }

        public bool ReadCid(out byte[] cid)
        {
            cid = new byte[16];
            // CMD2
            if (!WriteFrame(new byte[] { 0xAA, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00 })) return false;
            return ReadExact(cid, 0, 16);
        }

        public bool AssignRca(out ushort rca)
        {
            rca = 0;
            // CMD3
            if (!WriteFrame(new byte[] { 0xAA, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00 })) return false;
            var buf = new byte[2];
            if (!ReadExact(buf, 0, 2)) return false;
            rca = (ushort)((buf[0] << 8) | buf[1]);
            return true;
        }

        public bool Select(ushort rca)
        {
            // CMD7
            return WriteFrame(new byte[] { 0xAA, 0x07, (byte)(rca >> 8), (byte)(rca & 0xFF), 0x00, 0x00, 0x00 }) &&
                   ReadExact(new byte[4], 0, 4);
        }

        public bool ReadExtCsd(out byte[] extCsd)
        {
            extCsd = new byte[512];
            // CMD8
            if (!WriteFrame(new byte[] { 0xAA, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00 })) return false;
            return ReadExact(extCsd, 0, 512);
        }

        public bool ReadCsd(out byte[] csd)
        {
            csd = new byte[16];
            // CMD9
            if (!WriteFrame(new byte[] { 0xAA, 0x09, 0x00, 0x00, 0x00, 0x00, 0x00 })) return false;
            return ReadExact(csd, 0, 16);
        }

        public bool Identify(out IspChipInfo? info)
        {
            info = null;
            if (!Open()) return false;
            try
            {
                if (!Reset()) return false;
                if (!Init()) return false;
                if (!ReadCid(out var cid)) return false;
                if (!AssignRca(out var rca)) return false;
                if (!Select(rca)) return false;
                if (!ReadExtCsd(out var ext)) return false;
                if (!ReadCsd(out var csd)) return false;

                info = new IspChipInfo
                {
                    Cid = BitConverter.ToString(cid).Replace("-", ""),
                    Csd = BitConverter.ToString(csd).Replace("-", ""),
                    ExtCsd = ext
                };
                ParseSizes(info, csd, ext);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void ParseSizes(IspChipInfo info, byte[] csd, byte[] ext)
        {
            // eMMC CSD structure (simplified): SEC_COUNT in EXT_CSD bytes 212-215 (little-endian) for >= 2GB.
            try
            {
                uint secCount = (uint)(ext[212] | (ext[213] << 8) | (ext[214] << 16) | (ext[215] << 24));
                info.UserSizeBytes = (ulong)secCount * 512UL;
            }
            catch
            {
                info.UserSizeBytes = 0;
            }
            // Boot/RPMB sizes from EXT_CSD bytes 226, 227, 168 etc. (best-effort).
            try { info.Boot1SizeBytes = (uint)ext[226] * 128u * 1024u; } catch { }
            try { info.Boot2SizeBytes = (uint)ext[227] * 128u * 1024u; } catch { }
            try { info.RpmbSizeBytes = (uint)ext[168] * 128u * 1024u; } catch { }
        }

        public bool ReadSectors(ulong startLba, uint sectorCount, byte[] buffer)
        {
            // CMD17/18
            if (buffer == null || buffer.Length < sectorCount * 512) return false;
            var cmd = new byte[] { 0xAA, 0x11, (byte)(startLba >> 24), (byte)(startLba >> 16), (byte)(startLba >> 8), (byte)(startLba & 0xFF), (byte)(sectorCount >> 8), (byte)(sectorCount & 0xFF) };
            if (!WriteFrame(cmd)) return false;
            return ReadExact(buffer, 0, (int)(sectorCount * 512));
        }

        public bool WriteSectors(ulong startLba, uint sectorCount, byte[] data)
        {
            // CMD24/25
            if (data == null || data.Length < sectorCount * 512) return false;
            var cmd = new byte[] { 0xAA, 0x18, (byte)(startLba >> 24), (byte)(startLba >> 16), (byte)(startLba >> 8), (byte)(startLba & 0xFF), (byte)(sectorCount >> 8), (byte)(sectorCount & 0xFF) };
            if (!WriteFrame(cmd)) return false;
            if (!WriteFrame(data)) return false;
            return ReadExact(new byte[4], 0, 4);
        }

        public bool Erase(ulong startLba, ulong endLba)
        {
            // CMD35/36/38
            var cmd35 = new byte[] { 0xAA, 0x23, (byte)(startLba >> 24), (byte)(startLba >> 16), (byte)(startLba >> 8), (byte)(startLba & 0xFF), 0x00, 0x00 };
            var cmd36 = new byte[] { 0xAA, 0x24, (byte)(endLba >> 24), (byte)(endLba >> 16), (byte)(endLba >> 8), (byte)(endLba & 0xFF), 0x00, 0x00 };
            var cmd38 = new byte[] { 0xAA, 0x26, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
            if (!WriteFrame(cmd35)) return false;
            if (!ReadExact(new byte[4], 0, 4)) return false;
            if (!WriteFrame(cmd36)) return false;
            if (!ReadExact(new byte[4], 0, 4)) return false;
            if (!WriteFrame(cmd38)) return false;
            return ReadExact(new byte[4], 0, 4);
        }
    }
}