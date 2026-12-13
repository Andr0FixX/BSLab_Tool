using System;
using System.Collections.Generic;
using System.Linq;

namespace BSLabTool.UI.Services
{
    /// <summary>
    /// How much of a module is actually backed by hardware/verified I/O.
    /// </summary>
    public enum ModuleMode
    {
        /// <summary>Real device I/O; every reported success carries evidence.</summary>
        Real = 0,

        /// <summary>Real I/O with known gaps; write actions are limited.</summary>
        Beta = 1,

        /// <summary>Read-only diagnostics / instructions; no device write is possible.</summary>
        Lab = 2,

        /// <summary>Training simulation. Output never reflects a real device.</summary>
        Simulation = 3,

        /// <summary>Deliberately not available in this build.</summary>
        Unsupported = 4
    }

    /// <summary>
    /// Central module state registry (Phase 0.2). Replaces scattered `DemoOnly = true`
    /// constants and makes the honesty state of every module visible in one place.
    /// </summary>
    public static class FeatureGate
    {
        // Stable module ids — use these constants instead of string literals in UI code.
        public const string PartitionManager = "PartitionManager";
        public const string UniversalFrpWizard = "UniversalFrpWizard";
        public const string NetworkBaseband = "NetworkBaseband";
        public const string UsbDriverDoctor = "UsbDriverDoctor";
        public const string SamsungKnoxGuard = "SamsungKnoxGuard";
        public const string DirectIspJtag = "DirectIspJtag";
        public const string FirmwareDownloader = "FirmwareDownloader";
        public const string CloudLoaderManager = "CloudLoaderManager";
        public const string CloudWallet = "CloudWallet";
        public const string VirtualSimulator = "VirtualSimulator";
        public const string UsbSniffer = "UsbSniffer";
        public const string WorkshopPos = "WorkshopPos";
        public const string VisualTestPoint = "VisualTestPoint";
        public const string AutoUpdater = "AutoUpdater";
        public const string AiAssistant = "AiAssistant";
        public const string TempRoot = "TempRoot";

        private static readonly object Sync = new();
        private static readonly Dictionary<string, ModuleMode> Modes =
            new(StringComparer.OrdinalIgnoreCase)
            {
                // Real, evidence-backed today.
                [PartitionManager] = ModuleMode.Real,
                // Real manifest fetch + real download with SHA256 check.
                [CloudLoaderManager] = ModuleMode.Real,
                [WorkshopPos] = ModuleMode.Real,
                [VisualTestPoint] = ModuleMode.Real,
                [AutoUpdater] = ModuleMode.Real,
                [AiAssistant] = ModuleMode.Real,
                // Real ADB probe, real SHA256-verified APK download, real adb install.
                [TempRoot] = ModuleMode.Beta,

                // Partially real.
                [UniversalFrpWizard] = ModuleMode.Beta,
                [NetworkBaseband] = ModuleMode.Beta,
                [UsbDriverDoctor] = ModuleMode.Beta,
                [UsbSniffer] = ModuleMode.Lab,

                // Demo / lab until the roadmap phases land.
                [SamsungKnoxGuard] = ModuleMode.Lab,
                [DirectIspJtag] = ModuleMode.Lab,
                [FirmwareDownloader] = ModuleMode.Simulation,
                [CloudWallet] = ModuleMode.Simulation,
                [VirtualSimulator] = ModuleMode.Simulation
            };

        public static ModuleMode ModeOf(string moduleId)
        {
            if (string.IsNullOrWhiteSpace(moduleId)) return ModuleMode.Unsupported;

            lock (Sync)
            {
                return Modes.TryGetValue(moduleId.Trim(), out ModuleMode mode)
                    ? mode
                    : ModuleMode.Unsupported;
            }
        }

        /// <summary>
        /// True only for modules allowed to change device state or write data.
        /// Simulation/Lab/Unsupported modules must disable their write buttons.
        /// </summary>
        public static bool IsWriteAllowed(string moduleId)
        {
            ModuleMode mode = ModeOf(moduleId);
            return mode == ModuleMode.Real || mode == ModuleMode.Beta;
        }

        /// <summary>
        /// Badge shown in the module header. Real modules carry no badge on purpose.
        /// </summary>
        public static string BadgeText(string moduleId) => BadgeText(ModeOf(moduleId));

        public static string BadgeText(ModuleMode mode)
        {
            return mode switch
            {
                ModuleMode.Real => string.Empty,
                ModuleMode.Beta => "BETA",
                ModuleMode.Lab => "LAB — NO DEVICE WRITE",
                ModuleMode.Simulation => "SIMULATION / TRAINING",
                _ => "UNSUPPORTED"
            };
        }

        /// <summary>
        /// Banner text for the log/console header, or null when no badge is needed.
        /// </summary>
        public static string? LogBanner(string moduleId)
        {
            string badge = BadgeText(moduleId);
            return string.IsNullOrEmpty(badge) ? null : $"MODULE STATUS: {badge}";
        }

        /// <summary>
        /// Runtime override used by tests and by release builds that ship partial modules.
        /// </summary>
        public static void SetMode(string moduleId, ModuleMode mode)
        {
            if (string.IsNullOrWhiteSpace(moduleId)) return;

            lock (Sync)
            {
                Modes[moduleId.Trim()] = mode;
            }
        }

        public static IReadOnlyDictionary<string, ModuleMode> Snapshot()
        {
            lock (Sync)
            {
                return Modes.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            }
        }

        public static IReadOnlyList<string> ModulesRequiringBadge()
        {
            lock (Sync)
            {
                return Modes
                    .Where(kv => kv.Value != ModuleMode.Real)
                    .Select(kv => kv.Key)
                    .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }
    }
}
