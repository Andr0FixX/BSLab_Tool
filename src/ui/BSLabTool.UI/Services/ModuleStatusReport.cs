using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace BSLabTool.UI.Services
{
    /// <summary>
    /// Renders the "Verified Module Status" markdown block from <see cref="FeatureGate"/>
    /// plus <see cref="ModuleStatusCatalog"/>. The README block is generated from this,
    /// so the documentation and the runtime gate cannot disagree.
    /// </summary>
    public static class ModuleStatusReport
    {
        public const string BeginMarker =
            "<!-- BEGIN MODULE STATUS (generated from FeatureGate; run: dotnet run --project tools/ModuleStatusGen) -->";

        public const string EndMarker = "<!-- END MODULE STATUS -->";

        /// <summary>Where the block is inserted when the README does not have it yet.</summary>
        public const string InsertBeforeHeading = "## ✨ Key Features";

        /// <param name="newLine">Line ending to emit; pass the document's own style so
        /// regeneration never rewrites unrelated lines.</param>
        public static string BuildMarkdown(string newLine = "\n")
        {
            if (string.IsNullOrEmpty(newLine)) newLine = "\n";

            var rows = ModuleStatusCatalog.All
                .Select(descriptor => new ModuleRow(descriptor, FeatureGate.ModeOf(descriptor.Id)))
                .OrderBy(row => ModeOrder(row.Mode))
                .ThenBy(row => row.Descriptor.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var lines = new List<string>
            {
                BeginMarker,
                "### 🧭 Verified Module Status",
                string.Empty,
                "Generated from `FeatureGate`, the same registry the app uses to enable or block writes.",
                "Anything that is not `REAL` or `BETA` cannot change device state, and every reported success must carry evidence.",
                string.Empty,
                "| Module | Mode | Badge | Device writes | What is actually implemented |",
                "| :--- | :--- | :--- | :--- | :--- |"
            };

            foreach (ModuleRow row in rows)
            {
                string badge = FeatureGate.BadgeText(row.Mode);
                string writes = FeatureGate.IsWriteAllowed(row.Descriptor.Id) ? "Allowed" : "Blocked";

                lines.Add(
                    $"| {Escape(row.Descriptor.DisplayName)} | `{ModeToken(row.Mode)}` | " +
                    $"{(badge.Length == 0 ? "—" : Escape(badge))} | {writes} | {Escape(row.Descriptor.Note)} |");
            }

            lines.Add(string.Empty);
            lines.Add(BuildTotals(rows));
            lines.Add(EndMarker);

            return string.Join(newLine, lines);
        }

        /// <summary>
        /// Replaces the generated block inside an existing document, or inserts it before the
        /// features section when the markers are missing. Returns false when the document is
        /// malformed (only one marker present, or no insertion point).
        /// </summary>
        public static bool TryApply(string? document, out string updated, string? newLine = null)
        {
            updated = document ?? string.Empty;
            if (document == null) return false;

            string lineEnding = newLine ?? (document.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n");
            string block = BuildMarkdown(lineEnding);
            int begin = document.IndexOf(BeginMarker, StringComparison.Ordinal);
            int end = document.IndexOf(EndMarker, StringComparison.Ordinal);

            if (begin >= 0 && end > begin)
            {
                updated = document.Substring(0, begin) + block +
                          document.Substring(end + EndMarker.Length);
                return true;
            }

            if (begin >= 0 || end >= 0) return false;

            int heading = document.IndexOf(InsertBeforeHeading, StringComparison.Ordinal);
            if (heading < 0) return false;

            updated = document.Substring(0, heading) + block + lineEnding + lineEnding +
                      document.Substring(heading);
            return true;
        }

        private static string BuildTotals(IReadOnlyList<ModuleRow> rows)
        {
            var counts = new List<string>();
            foreach (ModuleMode mode in new[]
                     {
                         ModuleMode.Real, ModuleMode.Beta, ModuleMode.Lab,
                         ModuleMode.Simulation, ModuleMode.Unsupported
                     })
            {
                int count = rows.Count(r => r.Mode == mode);
                counts.Add($"{count} {ModeToken(mode).ToLowerInvariant()}");
            }

            return $"**Totals:** {string.Join(" · ", counts)} ({rows.Count} modules).";
        }

        private static string ModeToken(ModuleMode mode) => mode switch
        {
            ModuleMode.Real => "REAL",
            ModuleMode.Beta => "BETA",
            ModuleMode.Lab => "LAB",
            ModuleMode.Simulation => "SIMULATION",
            _ => "UNSUPPORTED"
        };

        private static int ModeOrder(ModuleMode mode) => mode switch
        {
            ModuleMode.Real => 0,
            ModuleMode.Beta => 1,
            ModuleMode.Lab => 2,
            ModuleMode.Simulation => 3,
            _ => 4
        };

        private static string Escape(string value) =>
            string.IsNullOrEmpty(value) ? string.Empty : value.Replace("|", "\\|");

        private readonly struct ModuleRow
        {
            public ModuleRow(ModuleDescriptor descriptor, ModuleMode mode)
            {
                Descriptor = descriptor;
                Mode = mode;
            }

            public ModuleDescriptor Descriptor { get; }
            public ModuleMode Mode { get; }
        }
    }
}
