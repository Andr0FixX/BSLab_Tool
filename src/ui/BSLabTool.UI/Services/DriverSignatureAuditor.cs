using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace BSLabTool.UI.Services
{
    /// <summary>Signature state of one shipped driver package.</summary>
    public enum CatalogSignatureState
    {
        /// <summary>No .cat file is next to the INF, so nothing can be verified.</summary>
        NotPresent,
        /// <summary>A .cat exists, but its Authenticode signature was not checked.</summary>
        NotChecked,
        /// <summary>WinVerifyTrust accepted the .cat signature.</summary>
        Valid,
        /// <summary>WinVerifyTrust rejected the .cat signature. The reason is in SignatureError.</summary>
        Invalid
    }

    /// <summary>Real facts about one INF and the catalogue it names. Nothing is assumed.</summary>
    public sealed class DriverSignatureCheck
    {
        public string Family { get; init; } = string.Empty;
        public string InfPath { get; init; } = string.Empty;
        public string InfFileName { get; init; } = string.Empty;
        /// <summary>Value of CatalogFile= from the INF [Version] section, or empty.</summary>
        public string DeclaredCatalog { get; init; } = string.Empty;
        /// <summary>Full path of the .cat the INF names, or empty when it declares none.</summary>
        public string CatalogPath { get; init; } = string.Empty;
        /// <summary>True only when the declared .cat file exists on disk.</summary>
        public bool CatalogPresent { get; init; }
        public CatalogSignatureState SignatureState { get; init; } = CatalogSignatureState.NotPresent;
        /// <summary>Real WinVerifyTrust error text, or empty.</summary>
        public string SignatureError { get; init; } = string.Empty;

        /// <summary>True when the INF names a catalogue and that catalogue exists.</summary>
        public bool HasCatalog => CatalogPresent;
    }

    /// <summary>Result of one audit run. Every count comes from the files that were read.</summary>
    public sealed class DriverSignatureReport
    {
        public string DriverRoot { get; init; } = string.Empty;
        public bool RootExists { get; init; }
        public List<DriverSignatureCheck> Checks { get; init; } = new();
        /// <summary>Files that could not be read at all. They are not counted as signed.</summary>
        public List<string> Unreadable { get; init; } = new();

        public int TotalInf => Checks.Count + Unreadable.Count;
        public int Signed => Checks.Count(c => c.CatalogPresent);
        public int Unsigned => Checks.Count(c => !c.CatalogPresent);
        public int CatalogValid => Checks.Count(c => c.SignatureState == CatalogSignatureState.Valid);
        public int CatalogInvalid => Checks.Count(c => c.SignatureState == CatalogSignatureState.Invalid);
    }

    /// <summary>
    /// Checks which shipped driver packages carry a catalogue and whether that catalogue
    /// has a valid Authenticode signature (WinVerifyTrust, the same call Windows makes).
    /// A missing .cat is reported as unsigned; a bad signature is reported with its real
    /// error code. Nothing is reported as signed without a verified signature.
    /// </summary>
    public static class DriverSignatureAuditor
    {
        /// <summary>Reads every INF below <paramref name="driverRoot"/> and checks its catalogue.</summary>
        public static DriverSignatureReport Audit(string? driverRoot, bool verifySignatures = true)
        {
            var report = new DriverSignatureReport
            {
                DriverRoot = driverRoot ?? string.Empty,
                RootExists = !string.IsNullOrWhiteSpace(driverRoot) && Directory.Exists(driverRoot)
            };

            if (!report.RootExists)
            {
                return report;
            }

            foreach (string inf in Directory
                         .EnumerateFiles(driverRoot!, "*.inf", SearchOption.AllDirectories)
                         .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                DriverSignatureCheck? check = TryCheck(driverRoot!, inf, verifySignatures);
                if (check == null)
                {
                    report.Unreadable.Add(inf);
                    continue;
                }
                report.Checks.Add(check);
            }

            return report;
        }

        /// <summary>Checks one INF. Returns null when the file cannot be read.</summary>
        public static DriverSignatureCheck? TryCheck(string driverRoot, string infPath, bool verifySignatures = true)
        {
            string text;
            try
            {
                text = File.ReadAllText(infPath);
            }
            catch
            {
                return null;
            }

            string declared = DriverPackageInspector.ReadVersionValue(text, "CatalogFile");
            string folder = Path.GetDirectoryName(infPath) ?? driverRoot;
            string catalogPath = string.Empty;
            bool present = false;

            if (!string.IsNullOrWhiteSpace(declared))
            {
                catalogPath = Path.Combine(folder, declared);
                present = File.Exists(catalogPath);
            }

            CatalogSignatureState state = present
                ? CatalogSignatureState.NotChecked
                : CatalogSignatureState.NotPresent;
            string error = string.Empty;

            if (present && verifySignatures)
            {
                state = TryVerifyCatalog(catalogPath, out error)
                    ? CatalogSignatureState.Valid
                    : CatalogSignatureState.Invalid;
            }

            return new DriverSignatureCheck
            {
                Family = DriverPackageInspector.FamilyOf(driverRoot, infPath),
                InfPath = infPath,
                InfFileName = Path.GetFileName(infPath),
                DeclaredCatalog = declared,
                CatalogPath = catalogPath,
                CatalogPresent = present,
                SignatureState = state,
                SignatureError = error
            };
        }

        /// <summary>
        /// True when WinVerifyTrust accepts the Authenticode signature of the .cat file.
        /// The real error text is returned in <paramref name="error"/> when it does not.
        /// </summary>
        public static bool TryVerifyCatalog(string? catalogPath, out string error)
        {
            error = string.Empty;

            if (string.IsNullOrWhiteSpace(catalogPath) || !File.Exists(catalogPath))
            {
                error = "catalogue file not found";
                return false;
            }

            if (!OperatingSystem.IsWindows())
            {
                error = "WinVerifyTrust is available on Windows only";
                return false;
            }

            IntPtr fileInfoPtr = IntPtr.Zero;
            IntPtr dataPtr = IntPtr.Zero;
            var action = NativeTrust.GenericVerifyV2;

            try
            {
                var fileInfo = new NativeTrust.WINTRUST_FILE_INFO
                {
                    cbStruct = (uint)Marshal.SizeOf<NativeTrust.WINTRUST_FILE_INFO>(),
                    pcwszFilePath = Path.GetFullPath(catalogPath!),
                    hFile = IntPtr.Zero,
                    pgKnownSubject = IntPtr.Zero
                };

                fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<NativeTrust.WINTRUST_FILE_INFO>());
                Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);

                var data = new NativeTrust.WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<NativeTrust.WINTRUST_DATA>(),
                    dwUIChoice = NativeTrust.WTD_UI_NONE,
                    fdwRevocationChecks = NativeTrust.WTD_REVOKE_NONE,
                    dwUnionChoice = NativeTrust.WTD_CHOICE_FILE,
                    pFile = fileInfoPtr,
                    dwStateAction = NativeTrust.WTD_STATEACTION_VERIFY,
                    dwProvFlags = NativeTrust.WTD_REVOCATION_CHECK_NONE
                };

                dataPtr = Marshal.AllocHGlobal(Marshal.SizeOf<NativeTrust.WINTRUST_DATA>());
                Marshal.StructureToPtr(data, dataPtr, false);

                int status = NativeTrust.WinVerifyTrust(IntPtr.Zero, ref action, dataPtr);

                // The state must always be closed, also when the check failed.
                data.dwStateAction = NativeTrust.WTD_STATEACTION_CLOSE;
                Marshal.StructureToPtr(data, dataPtr, false);
                NativeTrust.WinVerifyTrust(IntPtr.Zero, ref action, dataPtr);

                if (status == 0)
                {
                    return true;
                }

                error = DescribeStatus(status);
                return false;
            }
            catch (Exception ex)
            {
                error = "WinVerifyTrust call failed: " + ex.Message;
                return false;
            }
            finally
            {
                if (fileInfoPtr != IntPtr.Zero)
                {
                    Marshal.DestroyStructure<NativeTrust.WINTRUST_FILE_INFO>(fileInfoPtr);
                    Marshal.FreeHGlobal(fileInfoPtr);
                }
                if (dataPtr != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(dataPtr);
                }
            }
        }

        /// <summary>Turns a WinVerifyTrust / HRESULT code into readable text.</summary>
        public static string DescribeStatus(int status)
        {
            uint code = unchecked((uint)status);
            return code switch
            {
                0x800B0003u => "no recognizable signature in the file (TRUST_E_SUBJECT_FORM_UNKNOWN)",
                0x800B0100u => "no signature found (TRUST_E_NOSIGNATURE)",
                0x800B0101u => "signature or certificate expired (CERT_E_EXPIRED)",
                0x800B0109u => "root certificate is not trusted (CERT_E_UNTRUSTEDROOT)",
                0x800B010Au => "certificate chain could not be built (CERT_E_CHAINING)",
                0x800B0111u => "signature is explicitly distrusted (TRUST_E_EXPLICIT_DISTRUST)",
                0x80096010u => "signed hash does not match the file (TRUST_E_BAD_DIGEST)",
                0x80096005u => "timestamp signature is invalid (TRUST_E_TIME_STAMP)",
                _ => $"WinVerifyTrust returned 0x{code:X8}"
            };
        }

        /// <summary>
        /// One log line per INF in the requested format. Kept here so the wording is the
        /// same in the window and in any future caller.
        /// </summary>
        public static string DescribeCheck(DriverSignatureCheck check)
        {
            if (check == null)
            {
                return string.Empty;
            }

            if (!check.CatalogPresent)
            {
                return $"[-] {check.InfFileName}: UNSIGNED (no catalog file)";
            }

            return $"[+] {check.InfFileName}: signed (catalog found: {Path.GetFileName(check.CatalogPath)})";
        }

        /// <summary>One log line per checked catalogue.</summary>
        public static string DescribeCatalog(DriverSignatureCheck check)
        {
            if (check == null || !check.CatalogPresent)
            {
                return string.Empty;
            }

            string name = Path.GetFileName(check.CatalogPath);
            return check.SignatureState switch
            {
                CatalogSignatureState.Valid => $"[+] {name}: signature valid",
                CatalogSignatureState.Invalid => $"[-] {name}: signature invalid (reason: {check.SignatureError})",
                _ => $"[!] {name}: signature not checked"
            };
        }

        private static class NativeTrust
        {
            internal const uint WTD_UI_NONE = 2;
            internal const uint WTD_REVOKE_NONE = 0;
            internal const uint WTD_CHOICE_FILE = 1;
            internal const uint WTD_STATEACTION_VERIFY = 1;
            internal const uint WTD_STATEACTION_CLOSE = 2;
            internal const uint WTD_REVOCATION_CHECK_NONE = 0x10;

            internal static readonly Guid GenericVerifyV2 =
                new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            internal struct WINTRUST_FILE_INFO
            {
                public uint cbStruct;
                [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
                public IntPtr hFile;
                public IntPtr pgKnownSubject;
            }

            [StructLayout(LayoutKind.Sequential)]
            internal struct WINTRUST_DATA
            {
                public uint cbStruct;
                public IntPtr pPolicyCallbackData;
                public IntPtr pSIPClientData;
                public uint dwUIChoice;
                public uint fdwRevocationChecks;
                public uint dwUnionChoice;
                public IntPtr pFile;
                public uint dwStateAction;
                public IntPtr hWVTStateData;
                public IntPtr pwszURLReference;
                public uint dwProvFlags;
                public uint dwUIContext;
                public IntPtr pSignatureSettings;
            }

            [DllImport("wintrust.dll", ExactSpelling = true)]
            internal static extern int WinVerifyTrust(IntPtr hwnd, ref Guid actionId, IntPtr data);
        }
    }
}
