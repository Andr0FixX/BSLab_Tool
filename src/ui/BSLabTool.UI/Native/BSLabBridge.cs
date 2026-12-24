using System;
using System.Runtime.InteropServices;
using System.Text;

namespace BSLabTool.UI.Native
{
    public enum BSLabLogLevel
    {
        Info = 0,
        Brom = 1,
        Success = 2,
        Warn = 3,
        Error = 4,
        Debug = 5
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void BSLabLogCallback(int logLevel, [MarshalAs(UnmanagedType.LPStr)] string message);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void BSLabProgressCallback(int overallPct, int filePct, [MarshalAs(UnmanagedType.LPStr)] string partName, [MarshalAs(UnmanagedType.LPStr)] string statusText);

    public class GptPartitionModel
    {
        public int Index { get; set; }
        public string Name { get; set; } = string.Empty;
        public ulong StartLba { get; set; }
        public ulong EndLba { get; set; }
        public ulong SectorCount { get; set; }
        public ulong Sectors => SectorCount;
        public ulong SizeBytes { get; set; }
        public string SizeStr { get; set; } = string.Empty;
        public string SizeMb => SizeStr;
        public string Filesystem { get; set; } = "raw";
        public string Status { get; set; } = "ACTIVE [OK]";
        public bool IsSlotA { get; set; }
        public bool IsSlotB { get; set; }
        public bool IsChecked { get; set; } = true;
    }

    public class BackupVaultEntry
    {
        public int Index { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Type { get; set; } = "Firmware Dump";
        public string TargetChipset { get; set; } = "MediaTek / Qualcomm";
        public string SizeStr { get; set; } = "0 MB";
        public string DateCreated { get; set; } = string.Empty;
        public string Status { get; set; } = "VERIFIED [OK]";
        public string FullPath { get; set; } = string.Empty;
    }

    /// <summary>
    /// Marks a P/Invoke whose native export is intentionally unused in this build.
    /// The C++ function stays in BSLabCore.dll for ABI stability, but no UI code may
    /// call it: <c>NativeAbortAndCallbackGuardTests</c> fails the build if one is used
    /// without first deleting this attribute and wiring the export deliberately.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class RetiredExportAttribute : Attribute
    {
        public RetiredExportAttribute(string reason) => Reason = reason;
        public string Reason { get; }
    }

    public static class BSLabBridge
    {
        private const string DllName = "BSLabCore.dll";

        [DllImport(DllName, EntryPoint = "BSLab_GetAbiVersion", CallingConvention = CallingConvention.Cdecl)]
        private static extern uint BSLab_GetAbiVersion_Native();

        public const uint ExpectedAbiVersion = 1;

        /// <summary>Fails closed before any other native call if an incompatible DLL is deployed.</summary>
        public static void EnsureCompatibleAbi()
        {
            uint actual;
            try { actual = BSLab_GetAbiVersion_Native(); }
            catch (EntryPointNotFoundException ex)
            {
                throw new InvalidOperationException("The installed BSLabCore.dll does not expose the required ABI version contract. Replace it with a current native build.", ex);
            }
            if (actual != ExpectedAbiVersion)
                throw new InvalidOperationException($"Incompatible BSLabCore.dll ABI version {actual}. This application requires ABI version {ExpectedAbiVersion}.");
        }


        [DllImport(DllName, EntryPoint = "BSLab_GetVersion", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr BSLab_GetVersion_Native();

        public static string BSLab_GetVersion()
        {
            IntPtr ptr = BSLab_GetVersion_Native();
            return ptr != IntPtr.Zero ? Marshal.PtrToStringAnsi(ptr) ?? string.Empty : string.Empty;
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Initialize(BSLabLogCallback logCb);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void BSLab_Shutdown();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_SyncHandshake(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            int timeoutMs,
            out ushort outHwCode
        );

        // ====================================================================
        // PHASE 2: DA LOADER & GPT PARTITION ENGINE
        // ====================================================================

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_LoadDA(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string daPath,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_ReadGPT(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [Out] StringBuilder outJsonBuffer,
            int maxBufferLen,
            out int outPartitionCount
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_FlashPartition(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string partitionName,
            ulong startLba,
            [MarshalAs(UnmanagedType.LPWStr)] string imagePath,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_DumpPartition(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string partitionName,
            ulong startLba,
            ulong sectorCount,
            [MarshalAs(UnmanagedType.LPWStr)] string outputPath,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_ErasePartition(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string partitionName,
            ulong startLba,
            ulong sectorCount,
            BSLabProgressCallback progressCb
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Superseded by BSLab_MTK_FlashFirmwareEx, which carries the selected-partition CSV and the
        // DA path. The old overload cannot express a partial flash, so it must not be used.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_MTK_FlashFirmware: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_MTK_FlashFirmware(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string scatterPath,
            [MarshalAs(UnmanagedType.LPStr)] string daPath,
            [MarshalAs(UnmanagedType.LPStr)] string preloaderPath,
            [MarshalAs(UnmanagedType.LPStr)] string authPath,
            [MarshalAs(UnmanagedType.I1)] bool forceBrom,
            [MarshalAs(UnmanagedType.I1)] bool rebootAfter,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_FlashFirmwareEx(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string scatterPath,
            [MarshalAs(UnmanagedType.LPStr)] string daPath,
            [MarshalAs(UnmanagedType.LPStr)] string selectedPartitionsCsv,
            [MarshalAs(UnmanagedType.I1)] bool protectBootloaders,
            [MarshalAs(UnmanagedType.I1)] bool rebootAfter,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void BSLab_MTK_RequestAbort();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_ResetFRP(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string daPath,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_FactoryReset(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string daPath,
            [MarshalAs(UnmanagedType.I1)] bool wipeFrp,
            BSLabProgressCallback progressCb
        );

        // ====================================================================
        // PHASE 3: 1-CLICK SERVICE OPERATIONS
        // ====================================================================

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_ResetMiAccount(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_BackupNVRAM(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPWStr)] string backupFolder,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_RestoreNVRAM(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPWStr)] string backupFolder,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_UnlockBootloader(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            BSLabProgressCallback progressCb
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. Kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_MTK_ForceBROM: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_MTK_ForceBROM(
            [MarshalAs(UnmanagedType.LPStr)] string portName
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_Reboot(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            int rebootMode
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_BypassSlaDaa(
            [MarshalAs(UnmanagedType.LPStr)] string portName
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_CrashPreloaderToBrom(
            [MarshalAs(UnmanagedType.LPStr)] string portName
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_MTK_DumpPreloader(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string outPath
        );

        // ====================================================================
        // PHASE 4: QUALCOMM SNAPDRAGON EDL 9008 SAHARA & FIREHOSE
        // ====================================================================

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_ConnectEDL(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPWStr)] string programmerPath,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_SaharaConnect(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            out uint outHwId,
            out uint outOemId,
            out uint outModelId,
            [Out] StringBuilder outPkHash,
            int pkHashLen
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_BootFirehose(
            [MarshalAs(UnmanagedType.LPWStr)] string programmerPath,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void BSLab_QC_CloseSession();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_ReadGPT(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [Out] StringBuilder outJsonBuffer,
            int maxBufferLen,
            out int outPartitionCount
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_FlashPartition(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string partitionName,
            ulong startLba,
            ulong sectorCount,
            [MarshalAs(UnmanagedType.LPWStr)] string imagePath,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void BSLab_QC_Abort();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_ReadPartition(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string partitionName,
            ulong startLba,
            ulong sectorCount,
            [MarshalAs(UnmanagedType.LPWStr)] string outPath,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_ErasePartition(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string partitionName,
            ulong startLba,
            ulong sectorCount,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_ResetFRP(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_FactoryReset(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.I1)] bool wipeFrp,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_Reboot(
            [MarshalAs(UnmanagedType.LPStr)] string portName
        );

        // ====================================================================
        // PHASE 5: SAMSUNG ODIN & MODEM PROTOCOL NATIVE ENGINE
        // ====================================================================

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Superseded by the managed Samsung Odin engine (Core.SamsungOdinLokeFlasher / SamsungPitReader).
        // The C# engine handles PIT parsing, tar/MD5 verification and the Loke flash handshake in-process.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Samsung_ScanDevices: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Samsung_ScanDevices(
            [Out] StringBuilder outJsonBuffer,
            int maxBufferLen,
            out int outDeviceCount
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Superseded by the managed Samsung Odin engine (Core.SamsungOdinLokeFlasher / SamsungPitReader).
        // The C# engine handles PIT parsing, tar/MD5 verification and the Loke flash handshake in-process.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Samsung_VerifyTarMd5: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Samsung_VerifyTarMd5(
            [MarshalAs(UnmanagedType.LPStr)] string filePath,
            BSLabProgressCallback progressCb,
            [Out] StringBuilder outStatusMsg,
            int maxMsgLen
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Superseded by the managed Samsung Odin engine (Core.SamsungOdinLokeFlasher / SamsungPitReader).
        // The C# engine handles PIT parsing, tar/MD5 verification and the Loke flash handshake in-process.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Samsung_InspectTar: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Samsung_InspectTar(
            [MarshalAs(UnmanagedType.LPStr)] string filePath,
            [Out] StringBuilder outJsonBuffer,
            int maxBufferLen,
            out int outMemberCount
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Samsung_ParsePit(
            [MarshalAs(UnmanagedType.LPStr)] string pitPath,
            [Out] StringBuilder outJsonBuffer,
            int maxBufferLen,
            out int outEntryCount
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Superseded by the managed Samsung Odin engine (Core.SamsungOdinLokeFlasher / SamsungPitReader).
        // The C# engine handles PIT parsing, tar/MD5 verification and the Loke flash handshake in-process.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Samsung_Handshake: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Samsung_Handshake(
            [MarshalAs(UnmanagedType.LPStr)] string portName
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Superseded by the managed Samsung Odin engine (Core.SamsungOdinLokeFlasher / SamsungPitReader).
        // The C# engine handles PIT parsing, tar/MD5 verification and the Loke flash handshake in-process.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Samsung_FlashFirmware: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Samsung_FlashFirmware(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string blPath,
            [MarshalAs(UnmanagedType.LPStr)] string apPath,
            [MarshalAs(UnmanagedType.LPStr)] string cpPath,
            [MarshalAs(UnmanagedType.LPStr)] string cscPath,
            [MarshalAs(UnmanagedType.LPStr)] string pitPath,
            [MarshalAs(UnmanagedType.I1)] bool repartition,
            [MarshalAs(UnmanagedType.I1)] bool autoReboot,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void BSLab_Samsung_Abort();

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Superseded by the managed Samsung Odin engine (Core.SamsungOdinLokeFlasher / SamsungPitReader).
        // The C# engine handles PIT parsing, tar/MD5 verification and the Loke flash handshake in-process.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Samsung_LaunchOfficialOdin: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Samsung_LaunchOfficialOdin(
            [MarshalAs(UnmanagedType.LPStr)] string blPath,
            [MarshalAs(UnmanagedType.LPStr)] string apPath,
            [MarshalAs(UnmanagedType.LPStr)] string cpPath,
            [MarshalAs(UnmanagedType.LPStr)] string cscPath,
            [MarshalAs(UnmanagedType.LPStr)] string pitPath,
            [MarshalAs(UnmanagedType.I1)] bool repartition,
            [MarshalAs(UnmanagedType.I1)] bool autoReboot
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Superseded by the managed Samsung Odin engine (Core.SamsungOdinLokeFlasher / SamsungPitReader).
        // The C# engine handles PIT parsing, tar/MD5 verification and the Loke flash handshake in-process.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Samsung_Modem_ReadInfo: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Samsung_Modem_ReadInfo(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [Out] StringBuilder outJsonBuffer,
            int maxBufferLen
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Superseded by the managed Samsung Odin engine (Core.SamsungOdinLokeFlasher / SamsungPitReader).
        // The C# engine handles PIT parsing, tar/MD5 verification and the Loke flash handshake in-process.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Samsung_Modem_RebootDownload: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Samsung_Modem_RebootDownload(
            [MarshalAs(UnmanagedType.LPStr)] string portName
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Superseded by the managed Samsung Odin engine (Core.SamsungOdinLokeFlasher / SamsungPitReader).
        // The C# engine handles PIT parsing, tar/MD5 verification and the Loke flash handshake in-process.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Samsung_Modem_ChangeCSC: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Samsung_Modem_ChangeCSC(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string targetCsc,
            [MarshalAs(UnmanagedType.I1)] bool rebootAfter
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Superseded by the managed Samsung Odin engine (Core.SamsungOdinLokeFlasher / SamsungPitReader).
        // The C# engine handles PIT parsing, tar/MD5 verification and the Loke flash handshake in-process.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Samsung_Modem_ReadKnoxSecurity: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Samsung_Modem_ReadKnoxSecurity(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [Out] StringBuilder outJsonBuffer,
            int maxBufferLen
        );

        // ====================================================================
        // PHASE 4: UNISOC / SPREADTRUM (SPD) HIGH-SPEED BSL ENGINE
        // ====================================================================

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. The Unisoc path uses BSLab_Unisoc_Connect / _FlashSelected /
        // _ReadGPT; this export is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Unisoc_ScanPorts: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Unisoc_ScanPorts(
            [Out] StringBuilder outJsonBuffer,
            int maxBufferLen,
            out int outPortCount
        );

        /// <summary>
        /// 1 when a Unisoc USB device (VID_1782&amp;PID_4D00) is plugged in, else 0.
        /// Presence only; the connect log says whether WinUSB owns the device.
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int BSLab_Unisoc_UsbBulkPresence();

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. The Unisoc path uses BSLab_Unisoc_Connect / _FlashSelected /
        // _ReadGPT; this export is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Unisoc_ParsePac: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Unisoc_ParsePac(
            [MarshalAs(UnmanagedType.LPStr)] string pacPath,
            [Out] StringBuilder outJsonBuffer,
            int maxBufferLen,
            out int outFileCount
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Unisoc_Connect(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string pacPath,
            BSLabProgressCallback? progressCb,
            int baudRate = 115200
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Unisoc_SetFdlPaths(
            [MarshalAs(UnmanagedType.LPStr)] string fdl1Path,
            [MarshalAs(UnmanagedType.LPStr)] string fdl2Path
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. The Unisoc path uses BSLab_Unisoc_Connect / _FlashSelected /
        // _ReadGPT; this export is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Unisoc_FlashFirmware: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Unisoc_FlashFirmware(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string pacPath,
            [MarshalAs(UnmanagedType.I1)] bool rebootAfter,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Unisoc_FlashSelected(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string pacPath,
            [MarshalAs(UnmanagedType.LPStr)] string partitionsCsv,
            [MarshalAs(UnmanagedType.I1)] bool rebootAfter,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Unisoc_ResetFRP(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string pacPath,
            BSLabProgressCallback? progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Unisoc_FactoryReset(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string pacPath,
            BSLabProgressCallback? progressCb
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. The Unisoc path uses BSLab_Unisoc_Connect / _FlashSelected /
        // _ReadGPT; this export is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Unisoc_Reboot: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Unisoc_Reboot(
            [MarshalAs(UnmanagedType.LPStr)] string portName
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void BSLab_Unisoc_Abort();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Unisoc_ReadPartition(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string pacPath,
            [MarshalAs(UnmanagedType.LPStr)] string partitionName,
            ulong sizeBytes,
            [MarshalAs(UnmanagedType.LPWStr)] string outPath,
            BSLabProgressCallback? progressCb
        );

        /// <summary>
        /// Writes one raw image file into one Unisoc partition through the FDL write path.
        /// The native engine reads the file first and refuses an empty image or one that
        /// does not fit the partition. ACK-only: the content is not read back.
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Unisoc_FlashPartition(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string pacPath,
            [MarshalAs(UnmanagedType.LPStr)] string partitionName,
            [MarshalAs(UnmanagedType.LPWStr)] string imagePath,
            BSLabProgressCallback? progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Unisoc_ReadGPT(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string pacPath,
            [Out] StringBuilder outJsonBuffer,
            int maxBufferLen,
            out int outPartitionCount,
            BSLabProgressCallback? progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Unisoc_BackupSecurity(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string pacPath,
            [MarshalAs(UnmanagedType.LPWStr)] string outDir,
            [MarshalAs(UnmanagedType.LPStr)] string partitionsCsv,
            [Out] StringBuilder outManifestJson,
            int maxBufferLen,
            BSLabProgressCallback? progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Unisoc_ErasePartition(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string pacPath,
            [MarshalAs(UnmanagedType.LPStr)] string partitionName,
            BSLabProgressCallback? progressCb
        );

        // ====================================================================
        // PHASE 5: HUAWEI / HISILICON KIRIN RESCUE & MANUFACTURE MODE ENGINE
        // ====================================================================

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. The Huawei path goes through the Fastboot CLI and the PCUI engine
        // wrapper; this export is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Huawei_ScanPorts: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Huawei_ScanPorts(
            [Out] StringBuilder outJsonBuffer,
            int maxBufferLen,
            out int outPortCount
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. The Huawei path goes through the Fastboot CLI and the PCUI engine
        // wrapper; this export is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Huawei_Kirin_BootRescue: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Huawei_Kirin_BootRescue(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string chipsetHint,
            BSLabProgressCallback progressCb
        );

        // Wired: Huawei tab "Read Device Info" calls this export (PCUI AT^ telemetry).
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Huawei_PCUI_ReadInfo(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [Out] StringBuilder outJsonBuffer,
            int maxBufferLen
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. The Huawei path goes through the Fastboot CLI and the PCUI engine
        // wrapper; this export is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Huawei_PCUI_SendAt: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Huawei_PCUI_SendAt(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string atCommand,
            [Out] StringBuilder outResponseBuffer,
            int maxBufferLen
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. The Huawei path goes through the Fastboot CLI and the PCUI engine
        // wrapper; this export is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Huawei_PCUI_RebootFastboot: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Huawei_PCUI_RebootFastboot(
            [MarshalAs(UnmanagedType.LPStr)] string portName
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. The Huawei path goes through the Fastboot CLI and the PCUI engine
        // wrapper; this export is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Huawei_Fastboot_ResetFRP: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Huawei_Fastboot_ResetFRP(
            [MarshalAs(UnmanagedType.LPStr)] string targetSerial
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. The Huawei path goes through the Fastboot CLI and the PCUI engine
        // wrapper; this export is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Huawei_Fastboot_GetVar: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Huawei_Fastboot_GetVar(
            [MarshalAs(UnmanagedType.LPStr)] string varName,
            [MarshalAs(UnmanagedType.LPStr)] string targetSerial,
            [Out] StringBuilder outResponseBuffer,
            int maxBufferLen
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. The Huawei path goes through the Fastboot CLI and the PCUI engine
        // wrapper; this export is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Huawei_Fastboot_Reboot: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Huawei_Fastboot_Reboot(
            [MarshalAs(UnmanagedType.LPStr)] string targetSerial
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void BSLab_Huawei_Abort();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Huawei_RunKirinExploit(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string xloaderPath,
            [MarshalAs(UnmanagedType.LPStr)] string chipset,
            BSLabLogCallback logCb
        );

        // ====================================================================
        // PHASE 6: PARTITION DOCTOR & SURGICAL FLASHER (ZERO DATA LOSS ENGINE)
        // ====================================================================

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_PartitionDoctor_IdentifyMagic(
            byte[] buffer,
            int bufferSize,
            [Out] StringBuilder outMagicName,
            int maxNameLen
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_PartitionDoctor_IsProtected(
            [MarshalAs(UnmanagedType.LPStr)] string partitionName
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. Partition Doctor uses the GPT parser and the native unpacker;
        // this export is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_PartitionDoctor_InspectHeader: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_PartitionDoctor_InspectHeader(
            [MarshalAs(UnmanagedType.LPStr)] string partitionName,
            byte[] headerBuffer,
            int bufferSize,
            [Out] StringBuilder outJsonBuffer,
            int maxJsonLen
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_PartitionDoctor_VerifyImageBeforeFlash(
            [MarshalAs(UnmanagedType.LPStr)] string partitionName,
            [MarshalAs(UnmanagedType.LPStr)] string imagePath,
            [Out] StringBuilder outErrorBuffer,
            int maxErrorLen
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_PartitionDoctor_AnalyzeFastbootGetvar(
            [MarshalAs(UnmanagedType.LPStr)] string getvarAllOutput,
            [Out] StringBuilder outJsonBuffer,
            int maxJsonLen
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. Partition Doctor uses the GPT parser and the native unpacker;
        // this export is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_PartitionDoctor_ExtractSingleImage: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_PartitionDoctor_ExtractSingleImage(
            [MarshalAs(UnmanagedType.LPStr)] string sourcePath,
            [MarshalAs(UnmanagedType.LPStr)] string targetPartition,
            [MarshalAs(UnmanagedType.LPStr)] string destinationDir,
            [Out] StringBuilder outImagePath,
            int maxPathLen,
            [Out] StringBuilder outErrorBuffer,
            int maxErrorLen
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. Partition Doctor uses the GPT parser and the native unpacker;
        // this export is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_PartitionDoctor_SurgicalFlashFastboot: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_PartitionDoctor_SurgicalFlashFastboot(
            [MarshalAs(UnmanagedType.LPStr)] string targetPartition,
            [MarshalAs(UnmanagedType.LPStr)] string imagePath,
            [MarshalAs(UnmanagedType.LPStr)] string serial,
            [Out] StringBuilder outLogBuffer,
            int maxLogLen,
            [Out] StringBuilder outErrorBuffer,
            int maxErrorLen
        );

        // ====================================================================
        // PHASE 7: QUALCOMM DIAGNOSTIC PROTOCOL & QCN BASEBAND ENGINE
        // ====================================================================

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_Diag_ValidateImei(
            [MarshalAs(UnmanagedType.LPStr)] string imei,
            [Out] StringBuilder outFullImei,
            int maxImeiLen,
            [Out] StringBuilder outError,
            int maxErrLen
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. QCN/IMEI work is done by the native QcDiagQcnEngine through the
        // wired exports; this helper is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_QC_Diag_EncodeImeiBcd: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_QC_Diag_EncodeImeiBcd(
            [MarshalAs(UnmanagedType.LPStr)] string imei15,
            byte[] outBcd9,
            int maxBcdLen
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. QCN/IMEI work is done by the native QcDiagQcnEngine through the
        // wired exports; this helper is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_QC_Diag_DecodeImeiBcd: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_QC_Diag_DecodeImeiBcd(
            byte[] bcd9,
            int bcdLen,
            [Out] StringBuilder outImei15,
            int maxImeiLen
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_Diag_InspectQcn(
            [MarshalAs(UnmanagedType.LPStr)] string qcnPath,
            [Out] StringBuilder outJsonBuffer,
            int maxJsonLen,
            out int outRecordCount
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. QCN/IMEI work is done by the native QcDiagQcnEngine through the
        // wired exports; this helper is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_QC_Diag_PatchQcnFile: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_QC_Diag_PatchQcnFile(
            [MarshalAs(UnmanagedType.LPStr)] string inQcnPath,
            [MarshalAs(UnmanagedType.LPStr)] string outQcnPath,
            [MarshalAs(UnmanagedType.LPStr)] string imei1,
            [MarshalAs(UnmanagedType.LPStr)] string imei2,
            out int outPatchedCount,
            [Out] StringBuilder outStatusMsg,
            int maxMsgLen
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_Diag_SendSPC(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string spcCode,
            [MarshalAs(UnmanagedType.I1)] out bool outUnlocked
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_Diag_ReadIMEI(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [Out] StringBuilder outImei1,
            int maxLen1,
            [Out] StringBuilder outImei2,
            int maxLen2
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_Diag_WriteIMEI(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string imei1,
            [MarshalAs(UnmanagedType.LPStr)] string imei2
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_Diag_RestoreQCN(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string qcnPath,
            [MarshalAs(UnmanagedType.LPStr)] string customImei1,
            [MarshalAs(UnmanagedType.LPStr)] string customImei2,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_Diag_BackupQCN(
            [MarshalAs(UnmanagedType.LPStr)] string portName,
            [MarshalAs(UnmanagedType.LPStr)] string outQcnPath,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_QC_Diag_Reboot(
            [MarshalAs(UnmanagedType.LPStr)] string portName
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void BSLab_QC_Diag_Abort();

        // ====================================================================
        // PHASE 8: UNIVERSAL FIRMWARE UNPACKER ENGINE (PAYLOAD.BIN, SPARSE, SUPER, APP)
        // ====================================================================

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int BSLab_Unpacker_IdentifyType(
            [MarshalAs(UnmanagedType.LPStr)] string filePath,
            [Out] StringBuilder outTypeName,
            int maxNameLen
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Unpacker_UnsparseImage(
            [MarshalAs(UnmanagedType.LPStr)] string sparsePath,
            [MarshalAs(UnmanagedType.LPStr)] string outRawPath,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Unpacker_UnpackSuper(
            [MarshalAs(UnmanagedType.LPStr)] string superPath,
            [MarshalAs(UnmanagedType.LPStr)] string outDir,
            [Out] StringBuilder outJsonBuffer,
            int maxJsonLen,
            out int outFileCount,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Unpacker_InspectPayloadBin(
            [MarshalAs(UnmanagedType.LPStr)] string payloadPath,
            [Out] StringBuilder outJsonBuffer,
            int maxJsonLen,
            out int outPartitionCount
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BSLab_Unpacker_UnpackPayloadBin(
            [MarshalAs(UnmanagedType.LPStr)] string payloadPath,
            [MarshalAs(UnmanagedType.LPStr)] string outDir,
            [MarshalAs(UnmanagedType.LPStr)] string targetPartitionsCsv,
            [Out] StringBuilder outJsonBuffer,
            int maxJsonLen,
            out int outFileCount,
            BSLabProgressCallback progressCb
        );

        // ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW
        // Orphaned: no C# caller in this build.
        // Not called by the UI. The unpacker is driven through IdentifyType / UnpackSuper /
        // UnpackPayloadBin / UnsparseImage; this export is kept for ABI compatibility only.
        // The native function is intentionally NOT deleted (ABI stability); it is simply unused.
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        [RetiredExport("BSLab_Unpacker_UnpackHuaweiApp: no caller in this build; native export kept for ABI stability.")]
        public static extern bool BSLab_Unpacker_UnpackHuaweiApp(
            [MarshalAs(UnmanagedType.LPStr)] string appPath,
            [MarshalAs(UnmanagedType.LPStr)] string outDir,
            [Out] StringBuilder outJsonBuffer,
            int maxJsonLen,
            out int outFileCount,
            BSLabProgressCallback progressCb
        );

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void BSLab_Unpacker_Abort();
    }
}
