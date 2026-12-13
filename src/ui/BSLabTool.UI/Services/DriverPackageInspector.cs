using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace BSLabTool.UI.Services
{
    /// <summary>One OEM driver package found under resources\drivers.</summary>
    public sealed class DriverPackage
    {
        /// <summary>Folder under the driver root, e.g. "mtk" or "unisoc".</summary>
        public string Family { get; init; } = string.Empty;
        public string InfPath { get; init; } = string.Empty;
        public string InfFileName => Path.GetFileName(InfPath);
        /// <summary>Provider from the INF [Version] section, or empty when the INF has none.</summary>
        public string Provider { get; init; } = string.Empty;
        public string ClassName { get; init; } = string.Empty;
        /// <summary>Hardware ids (DEVICE/PCI/PCIIDE/... entries) the INF binds to.</summary>
        public IReadOnlyList<string> HardwareIds { get; init; } = Array.Empty<string>();
        public long SizeBytes { get; init; }
        /// <summary>True when a matching .cat catalogue sits next to the INF.</summary>
        public bool HasCatalog { get; init; }
        /// <summary>True when the INF names the Unisoc VID_1782 / PID_4D00 pair.</summary>
        public bool BindsUnisocBrom { get; init; }
        /// <summary>True for libwdi / Zadig packages: they take the BROM away from the SPRD driver.</summary>
        public bool IsLibWdiPackage { get; init; }
        /// <summary>True for the official SPRD / Unisoc USB-serial (usb2ser.sys) package.</summary>
        public bool IsSprdUsbSerial { get; init; }
        public string Description => string.IsNullOrWhiteSpace(Provider)
            ? Family
            : $"{Family} — {Provider}";
    }

    /// <summary>One package reported by <c>pnputil /enum-drivers</c>.</summary>
    public sealed class InstalledDriverPackage
    {
        public string PublishedName { get; init; } = string.Empty;
        public string OriginalName { get; init; } = string.Empty;
        public string Provider { get; init; } = string.Empty;
        public string ClassName { get; init; } = string.Empty;
        public string Version { get; init; } = string.Empty;
        public string Signer { get; init; } = string.Empty;
        public bool IsLibWdi => Contains("libwdi", OriginalName, Provider);

        /// <summary>
        /// True when this package is the official Unisoc/Spreadtrum USB-serial driver that
        /// exposes the BROM as a COM port. Real-world INF names include <c>usb2ser.inf</c>
        /// and <c>sprd_u2s.inf</c> (Spreadtrum USB-to-serial), so both the file name and the
        /// provider are checked instead of assuming a single spelling.
        /// </summary>
        public bool IsSprdUsbSerial =>
            Contains("usb2ser", OriginalName, Provider) ||
            (Contains("sprd", OriginalName, Provider) && Contains("usb", OriginalName, Provider)) ||
            (Contains("sprd", OriginalName, Provider) && Contains("u2s", OriginalName, Provider)) ||
            (Contains("spreadtrum", Provider) && ClassName.Contains("Ports", StringComparison.OrdinalIgnoreCase));

        public string ToLine() =>
            $"{PublishedName} | {OriginalName} | {Provider} | {Version}";

        /// <summary>
        /// True when any of the package's identifying strings (published name, original
        /// INF name, provider, class) contains <paramref name="needle"/>, case-insensitively.
        /// </summary>
        public bool MatchesAny(string needle) => Contains(needle, OriginalName, Provider, ClassName, PublishedName);

        /// <summary>True when at least one of <paramref name="needles"/> matches.</summary>
        public bool MatchesAny(params string[] needles) =>
            needles is { Length: > 0 } && needles.Any(MatchesAny);

        private static bool Contains(string needle, params string[] haystacks) =>
            haystacks.Any(h => !string.IsNullOrEmpty(h) &&
                               h.Contains(needle, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Result of one <c>pnputil /add-driver</c> run for a single INF.</summary>
    public sealed class DriverInstallOutcome
    {
        public string InfFileName { get; init; } = string.Empty;
        public int ExitCode { get; init; }
        /// <summary>pnputil printed "Driver package added successfully." for this INF.</summary>
        public bool PackageAdded { get; init; }
        /// <summary>pnputil printed "was installed" / "Driver package installed".</summary>
        public bool DeviceInstalled { get; init; }
        public string Message { get; init; } = string.Empty;

        /// <summary>
        /// A package is only "installed" when pnputil both added it to the store and did
        /// not report a failure. A device binding is reported separately and honestly.
        /// </summary>
        public bool Staged => ExitCode == 0 && PackageAdded;
    }

    /// <summary>
    /// Reads real INF files and real pnputil output. No INF is assumed to be signed, no
    /// driver is assumed to be installed: every property comes from a file on disk or
    /// from a process exit code / line of output.
    /// </summary>
    public static class DriverPackageInspector
    {
        /// <summary>Family folders that ship a usable INF.</summary>
        public static readonly string[] KnownFamilies =
        {
            "unisoc", "mtk", "qualcomm", "samsung", "adb_fastboot", "huawei", "libusb"
        };

        /// <summary>
        /// Every *.inf below <paramref name="driverRoot"/>, read and classified. Unreadable
        /// files are skipped (they are not silently reported as valid).
        /// </summary>
        public static IReadOnlyList<DriverPackage> ScanPackages(string? driverRoot)
        {
            if (string.IsNullOrWhiteSpace(driverRoot) || !Directory.Exists(driverRoot))
            {
                return Array.Empty<DriverPackage>();
            }

            var result = new List<DriverPackage>();
            foreach (string inf in Directory
                         .EnumerateFiles(driverRoot!, "*.inf", SearchOption.AllDirectories)
                         .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                DriverPackage? package = TryReadPackage(driverRoot!, inf);
                if (package != null)
                {
                    result.Add(package);
                }
            }
            return result;
        }

        /// <summary>Reads one INF. Returns null when the file cannot be read at all.</summary>
        public static DriverPackage? TryReadPackage(string driverRoot, string infPath)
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

            string family = FamilyOf(driverRoot, infPath);
            string provider = ReadVersionValue(text, "Provider");
            string className = ReadVersionValue(text, "Class");
            var hardwareIds = ReadHardwareIds(text);

            string lowerText = text.ToLowerInvariant();
            bool bindsUnisoc = hardwareIds.Any(id =>
                                   id.Contains("VID_1782", StringComparison.OrdinalIgnoreCase)) ||
                               (lowerText.Contains("vid_1782") &&
                                lowerText.Contains("pid_4d00", StringComparison.OrdinalIgnoreCase));
            bool isLibWdi = lowerText.Contains("libwdi") || lowerText.Contains("zadig");
            bool isSprdSerial = lowerText.Contains("usb2ser") ||
                                (lowerText.Contains("sprd") && lowerText.Contains("modem"));

            // The INF names its own catalogue. Looking for "any *.cat in the folder" would
            // report a package as signed when the catalogue belongs to a different INF.
            string? catalog = null;
            try
            {
                string folder = Path.GetDirectoryName(infPath) ?? driverRoot;
                string declared = ReadVersionValue(text, "CatalogFile");
                string expected = string.IsNullOrWhiteSpace(declared)
                    ? Path.ChangeExtension(infPath, ".cat")
                    : Path.Combine(folder, declared);

                if (File.Exists(expected))
                {
                    catalog = expected;
                }
            }
            catch
            {
                // A missing catalogue is reported as HasCatalog == false, never assumed.
            }

            // Size is display-only. A locked or vanished INF reports 0 rather than
            // aborting the whole scan; the package is still listed with its real path.
            long size = 0;
            try { size = new FileInfo(infPath).Length; } catch { }

            return new DriverPackage
            {
                Family = family,
                InfPath = infPath,
                Provider = provider,
                ClassName = className,
                HardwareIds = hardwareIds,
                SizeBytes = size,
                HasCatalog = catalog != null,
                BindsUnisocBrom = bindsUnisoc,
                IsLibWdiPackage = isLibWdi,
                IsSprdUsbSerial = isSprdSerial
            };
        }

        /// <summary>
        /// True when the INF's <c>[Version]</c> section names a <c>CatalogFile</c>. Such an
        /// INF claims to be signed, so a missing .cat next to it is a real problem: Windows
        /// rejects the package with a signature error instead of installing it.
        /// </summary>
        public static bool NamesCatalogFile(string? infPath)
        {
            if (string.IsNullOrWhiteSpace(infPath) || !File.Exists(infPath))
            {
                return false;
            }

            try
            {
                string text = File.ReadAllText(infPath!);
                return !string.IsNullOrWhiteSpace(ReadVersionValue(text, "CatalogFile"));
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>
        /// Family is the first folder below the root, so resources\drivers\mtk\cdc-acm.inf
        /// is "mtk". A file placed directly in the root reports "(root)".
        /// </summary>
        public static string FamilyOf(string driverRoot, string infPath)
        {
            try
            {
                string relative = Path.GetRelativePath(Path.GetFullPath(driverRoot), Path.GetFullPath(infPath));
                string[] parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return parts.Length > 1 ? parts[0] : "(root)";
            }
            catch
            {
                return "(root)";
            }
        }

        /// <summary>Value of a key inside the [Version] section, or empty.</summary>
        public static string ReadVersionValue(string infText, string key)
        {
            if (string.IsNullOrEmpty(infText) || string.IsNullOrWhiteSpace(key))
            {
                return string.Empty;
            }

            bool inVersion = false;
            foreach (string raw in infText.Split('\n'))
            {
                string line = raw.Trim().TrimEnd('\r');
                if (line.Length == 0 || line.StartsWith(';'))
                {
                    continue;
                }

                if (line.StartsWith('['))
                {
                    inVersion = line.Equals("[Version]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (!inVersion)
                {
                    continue;
                }

                int eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                if (line[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    return line[(eq + 1)..].Trim().Trim('"');
                }
            }
            return string.Empty;
        }

        private static readonly Regex HardwareIdKey =
            new(@"^(PCI|USB|DEVICE|PCIIDE|SCSI|HDAUDIO|ROOT|ACPI|PCMCIA|MF|SWC)\\", RegexOptions.Compiled);

        /// <summary>
        /// Hardware ids named by a [Manufacturer] model line, e.g.
        /// <c>%Device%=Install, USB\VID_1782&amp;PID_4D00</c>.
        /// </summary>
        public static IReadOnlyList<string> ReadHardwareIds(string infText)
        {
            var ids = new List<string>();
            if (string.IsNullOrEmpty(infText))
            {
                return ids;
            }

            foreach (string raw in infText.Split('\n'))
            {
                string line = raw.Trim().TrimEnd('\r');
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('['))
                {
                    continue;
                }

                foreach (string token in line.Split(','))
                {
                    string candidate = token.Trim();
                    if (HardwareIdKey.IsMatch(candidate) &&
                        !ids.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                    {
                        ids.Add(candidate);
                    }
                }
            }
            return ids;
        }

        /// <summary>
        /// Parses <c>pnputil /enum-drivers</c>. The output is localised, so only the value
        /// shape is used: a "Published Name"/"Original Name" label line is matched by its
        /// colon-terminated key and every section is delimited by a blank line.
        /// </summary>
        public static IReadOnlyList<InstalledDriverPackage> ParseEnumDrivers(string? output)
        {
            var list = new List<InstalledDriverPackage>();
            if (string.IsNullOrWhiteSpace(output))
            {
                return list;
            }

            string published = string.Empty, original = string.Empty, provider = string.Empty,
                   className = string.Empty, version = string.Empty, signer = string.Empty;

            void Flush()
            {
                if (published.Length == 0 && original.Length == 0)
                {
                    return;
                }
                list.Add(new InstalledDriverPackage
                {
                    PublishedName = published,
                    OriginalName = original,
                    Provider = provider,
                    ClassName = className,
                    Version = version,
                    Signer = signer
                });
                published = original = provider = className = version = signer = string.Empty;
            }

            foreach (string raw in output.Split('\n'))
            {
                string line = raw.Trim().TrimEnd('\r');
                if (line.Length == 0)
                {
                    Flush();
                    continue;
                }

                int colon = line.IndexOf(':');
                if (colon <= 0)
                {
                    continue;
                }

                string key = line[..colon].Trim();
                string value = line[(colon + 1)..].Trim();

                // Localised labels are matched on their English shape first, then on the
                // value pattern (oem##.inf) so a translated Windows still parses.
                if (key.Equals("Published Name", StringComparison.OrdinalIgnoreCase) ||
                    (value.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) &&
                     value.StartsWith("oem", StringComparison.OrdinalIgnoreCase)))
                {
                    published = value;
                }
                else if (key.Equals("Original Name", StringComparison.OrdinalIgnoreCase) ||
                         value.EndsWith(".inf", StringComparison.OrdinalIgnoreCase))
                {
                    if (original.Length == 0 && !value.StartsWith("oem", StringComparison.OrdinalIgnoreCase))
                    {
                        original = value;
                    }
                }
                else if (key.Equals("Provider Name", StringComparison.OrdinalIgnoreCase) || key.Equals("Provider", StringComparison.OrdinalIgnoreCase))
                {
                    provider = value;
                }
                else if (key.Equals("Class Name", StringComparison.OrdinalIgnoreCase) || key.Equals("Class", StringComparison.OrdinalIgnoreCase))
                {
                    className = value;
                }
                else if (key.Equals("Driver Version", StringComparison.OrdinalIgnoreCase) || key.Equals("Version", StringComparison.OrdinalIgnoreCase))
                {
                    version = value;
                }
                else if (key.Equals("Signer Name", StringComparison.OrdinalIgnoreCase) || key.Equals("Signer", StringComparison.OrdinalIgnoreCase))
                {
                    signer = value;
                }
            }
            Flush();
            return list;
        }

        /// <summary>
        /// Zadig installs libwdi and binds the BROM to WinUSB. The official SPRD driver
        /// (usb2ser.sys) binds the same VID/PID to a COM port. Both cannot own it.
        /// </summary>
        public static bool HasLibWdiConflict(IEnumerable<InstalledDriverPackage>? installed) =>
            installed?.Any(p => p.IsLibWdi) == true;

        public static bool HasSprdUsbSerial(IEnumerable<InstalledDriverPackage>? installed) =>
            installed?.Any(p => p.IsSprdUsbSerial) == true;

        /// <summary>Exit codes pnputil uses for success (0) and success-after-reboot (3010).</summary>
        public static bool IsSuccessExit(int exitCode) => exitCode == 0 || exitCode == 3010;

        /// <summary>
        /// Turns one pnputil /add-driver run into an honest outcome. A non-zero exit is a
        /// failure even when the text looks promising; the message keeps the real text.
        /// </summary>
        public static DriverInstallOutcome InterpretAddDriver(string infFileName, int exitCode, string? output)
        {
            string text = output ?? string.Empty;
            bool added = text.Contains("added successfully", StringComparison.OrdinalIgnoreCase) ||
                         text.Contains("Driver package added", StringComparison.OrdinalIgnoreCase);
            bool installed = text.Contains("was installed", StringComparison.OrdinalIgnoreCase) ||
                             text.Contains("Driver package installed", StringComparison.OrdinalIgnoreCase) ||
                             text.Contains("successfully installed", StringComparison.OrdinalIgnoreCase);

            string message = FirstMeaningfulLine(text, infFileName);
            if (IsSuccessExit(exitCode) && !added)
            {
                // exit 0 with no "added" line still counts as staged: pnputil only
                // returns 0 when the package went into the store.
                added = true;
            }

            return new DriverInstallOutcome
            {
                InfFileName = infFileName,
                ExitCode = exitCode,
                PackageAdded = added && IsSuccessExit(exitCode),
                DeviceInstalled = installed && IsSuccessExit(exitCode),
                Message = message
            };
        }

        private static string FirstMeaningfulLine(string text, string fallback)
        {
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.All(c => c == '-' || c == '='))
                {
                    continue;
                }
                return line.Length > 160 ? line[..160] + "…" : line;
            }
            return fallback;
        }

        /// <summary>
        /// Builds the argument line for pnputil. Kept separate so tests can assert the
        /// exact shape without spawning a process.
        /// </summary>
        public static string BuildAddDriverArguments(string infPath, bool install) =>
            $"/add-driver \"{infPath}\"{(install ? " /install" : string.Empty)}";

        /// <summary>
        /// Driver families that are not installed yet, by family folder. Uses the real
        /// pnputil list: a family is "present" when any installed original INF name equals
        /// a packaged INF name.
        /// </summary>
        public static IReadOnlyList<string> MissingFamilies(
            IEnumerable<DriverPackage>? packaged,
            IEnumerable<InstalledDriverPackage>? installed)
        {
            if (packaged == null)
            {
                return Array.Empty<string>();
            }

            var installedNames = new HashSet<string>(
                (installed ?? Enumerable.Empty<InstalledDriverPackage>())
                    .Select(p => p.OriginalName)
                    .Where(n => !string.IsNullOrWhiteSpace(n)),
                StringComparer.OrdinalIgnoreCase);

            return packaged
                .GroupBy(p => p.Family, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.All(p => !installedNames.Contains(p.InfFileName)))
                .Select(g => g.Key)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>Human-readable byte size; never a fabricated "healthy" figure.</summary>
        public static string DescribeSize(long bytes) =>
            bytes < 1024 ? bytes.ToString(CultureInfo.InvariantCulture) + " B"
                         : (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
    }
}
