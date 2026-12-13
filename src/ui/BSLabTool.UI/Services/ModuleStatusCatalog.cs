using System;
using System.Collections.Generic;
using System.Linq;

namespace BSLabTool.UI.Services
{
    /// <summary>
    /// Documentation-side description of one gated module: the display name used in
    /// generated docs and an honest one-line statement of what the module actually does.
    /// The mode itself lives in <see cref="FeatureGate"/> — never duplicate it here.
    /// </summary>
    public sealed class ModuleDescriptor
    {
        public ModuleDescriptor(string id, string displayName, string note)
        {
            Id = id;
            DisplayName = displayName;
            Note = note;
        }

        public string Id { get; }
        public string DisplayName { get; }
        public string Note { get; }
    }

    /// <summary>
    /// Descriptions for every module registered in <see cref="FeatureGate"/>.
    /// A conformance test fails when a module is added to the gate without an entry here,
    /// so generated docs can never silently miss (or invent) a module.
    /// </summary>
    public static class ModuleStatusCatalog
    {
        private static readonly ModuleDescriptor[] Descriptors =
        {
            new(
                FeatureGate.PartitionManager,
                "Partition Manager",
                "Flash and erase are read back and compared before success; FRP sector and factory reset need a typed confirmation."),
            new(
                FeatureGate.UniversalFrpWizard,
                "Universal FRP Wizard",
                "ADB / fastboot / AT steps run on the device; only steps with a device acknowledgement are reported as done."),
            new(
                FeatureGate.NetworkBaseband,
                "Network & Baseband Suite",
                "Device state is queried first; IMEI is written through Qualcomm Diag NV 550/650 and confirmed by read-back."),
            new(
                FeatureGate.UsbDriverDoctor,
                "USB Driver Doctor",
                "Scans Windows, installs only what pnputil confirms, removes ghost ports and restarts USB hubs."),
            new(
                FeatureGate.SamsungKnoxGuard,
                "Samsung Knox Guard / PayJoy",
                "Path A only: ADB property read and read-back verified package removal. Path B is refused until legal sign-off."),
            new(
                FeatureGate.DirectIspJtag,
                "Direct ISP / JTAG Flasher",
                "No ISP transport is implemented: no CID/EXT_CSD read, no dump, no write and no RPMB access."),
            new(
                FeatureGate.FirmwareDownloader,
                "Official Firmware Downloader",
                "No vendor server query and no download path; the window is a walkthrough of a planned service."),
            new(
                FeatureGate.CloudLoaderManager,
                "Cloud Loader Manager",
                "Downloads loader files from the public GitHub manifest (SHA256 verified, per-device folders). " +
                "It only fetches files; no device is touched and no flash is started from this window."),
            new(
                FeatureGate.CloudWallet,
                "Cloud Wallet",
                "No payment provider is configured; balances and top-ups are not real."),
            new(
                FeatureGate.VirtualSimulator,
                "Virtual Device Simulator",
                "Training simulation: every output is synthetic and never reflects a real device."),
            new(
                FeatureGate.UsbSniffer,
                "Live USB Sniffer",
                "Passive device/interface enumeration only; bulk URB capture needs a filter driver and is not enabled."),
            new(
                FeatureGate.WorkshopPos,
                "Workshop POS & Invoicing",
                "Local ticket and invoice records on this PC; no cloud sync."),
            new(
                FeatureGate.VisualTestPoint,
                "Visual Test Point",
                "Bundled board diagrams and test-point references; no device I/O."),
            new(
                FeatureGate.AutoUpdater,
                "Auto Updater",
                "Update package is verified (Authenticode / checksum) before anything is installed."),
            new(
                FeatureGate.AiAssistant,
                "AI Co-pilot",
                "Opt-in API client that explains results; it never sends device commands on its own."),
            new(
                FeatureGate.TempRoot,
                "Temp Root (AI)",
                "ADB-only: reads the real device identity, downloads a loader APK from the pinned manifest " +
                "with SHA256 verification, installs it with adb install -r and reports su -c id as read back. " +
                "Temporary root disappears on reboot; no BootROM/EDL path is touched."),
        };

        public static IReadOnlyList<ModuleDescriptor> All => Descriptors;

        public static ModuleDescriptor? Find(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;

            return Descriptors.FirstOrDefault(
                d => string.Equals(d.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }
}
