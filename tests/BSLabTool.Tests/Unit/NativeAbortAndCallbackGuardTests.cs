using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    /// <summary>
    /// Guards the two contracts that are easy to break silently:
    ///  1. the universal Abort button signals every native engine, not just Unisoc;
    ///  2. a native progress callback delegate is kept alive for the whole native call,
    ///     so the GC can never collect it under a running C++ progress tick.
    /// A regression here does not fail the build, it fails a phone - so it is tested.
    /// </summary>
    public class NativeAbortAndCallbackGuardTests
    {
        private static string ReadUiSource(string relativePath)
        {
            string root = FindRepositoryRoot();
            string path = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            File.Exists(path).Should().BeTrue($"the guard test needs {relativePath} to exist at {path}");
            return File.ReadAllText(path);
        }

        private static string FindRepositoryRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "BSLabTool.sln")))
            {
                dir = dir.Parent;
            }

            dir.Should().NotBeNull("the repository root (BSLabTool.sln) must be reachable from the test binary");
            return dir!.FullName;
        }

        /// <summary>Body of a named method, brace-matched from its declaration.</summary>
        private static string ExtractMethodBody(string source, string methodName)
        {
            Match declaration = Regex.Match(
                source,
                @"(?:private|public|internal|protected)\s+(?:async\s+)?\w+\s+" + Regex.Escape(methodName) + @"\s*\([^)]*\)\s*\{");
            declaration.Success.Should().BeTrue($"method {methodName} must exist");

            int start = declaration.Index + declaration.Length - 1;
            int depth = 0;
            for (int i = start; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return source.Substring(start, i - start + 1);
                    }
                }
            }

            throw new InvalidOperationException($"Unbalanced braces while reading {methodName}.");
        }

        [Fact]
        public void EmergencyAbort_SignalsEveryNativeEngine()
        {
            string source = ReadUiSource("src/ui/BSLabTool.UI/MainWindow.xaml.cs");
            string body = ExtractMethodBody(source, "OnEmergencyAbortClicked");

            // One abort export per native engine. If an engine is added later and its abort
            // is not called here, the technician's Abort leaves that engine running.
            string[] required =
            {
                "BSLab_Unisoc_Abort",
                "BSLab_QC_Abort",
                "BSLab_QC_Diag_Abort",
                "BSLab_MTK_RequestAbort",
                "BSLab_Samsung_Abort",
                "BSLab_Huawei_Abort",
                "BSLab_Unpacker_Abort"
            };

            foreach (string export in required)
            {
                body.Should().Contain(export,
                    $"the universal Abort must signal {export}; otherwise that engine keeps running");
            }
        }

        [Fact]
        public void EmergencyAbort_GuardsEachNativeCall()
        {
            string source = ReadUiSource("src/ui/BSLabTool.UI/MainWindow.xaml.cs");
            string body = ExtractMethodBody(source, "OnEmergencyAbortClicked");

            // A missing export throws EntryPointNotFoundException. One unguarded call would
            // stop the remaining engines from ever being signalled.
            // The export names differ (…_Abort, …_RequestAbort), so match any abort export.
            MatchCollection guarded = Regex.Matches(
                body,
                @"try\s*\{\s*BSLabBridge\.BSLab_\w*(?:Abort)\w*\(\)\s*;\s*\}\s*catch");

            guarded.Count.Should().BeGreaterThanOrEqualTo(7,
                "every abort export must be called inside its own try/catch");
        }

        [Fact]
        public void UnisocHandshake_ObservesTheAbortFlagWhileWaiting()
        {
            string source = ReadUiSource("src/ui/BSLabTool.UI/MainWindow.xaml.cs");
            string body = ExtractMethodBody(source, "OnUnisocBromHandshakeClicked");

            body.Should().Contain("Task.WhenAny",
                "the handshake must be awaited in a loop so Abort can be observed mid-sync");
            body.Should().Contain("_isOperationCancelled",
                "the handshake loop must check the cancellation flag");
            body.Should().Contain("BSLab_Unisoc_Abort",
                "a mid-handshake Abort must be forwarded to the native sync loop");
        }

        [Fact]
        public void NativeProgressDelegates_AreKeptAliveUntilTheNativeCallReturns()
        {
            string source = ReadUiSource("src/ui/BSLabTool.UI/MainWindow.xaml.cs");

            // Every place that creates a progress delegate for a native call must also pin
            // it. The native engine stores the raw function pointer for the whole operation.
            MatchCollection created = Regex.Matches(source, @"new\s+BSLabProgressCallback\s*\(");
            MatchCollection pinned = Regex.Matches(source, @"GC\.KeepAlive\s*\(");

            created.Count.Should().BeGreaterThan(0, "the UI does call native engines with progress");
            pinned.Count.Should().BeGreaterThanOrEqualTo(created.Count,
                $"every progress delegate needs a GC.KeepAlive ({created.Count} delegates, {pinned.Count} pins)");
        }

        [Fact]
        public void NoButtonHandlerIsSilentlyEmpty()
        {
            string source = ReadUiSource("src/ui/BSLabTool.UI/MainWindow.xaml.cs");

            // A click handler with an empty body looks like a working button that does
            // nothing. Such a handler must either do real work or report the gap.
            var emptyHandlers = new List<string>();
            MatchCollection handlers = Regex.Matches(
                source,
                @"private\s+(?:async\s+)?void\s+(On\w+)\s*\(object\s+sender,\s*RoutedEventArgs\s+e\)\s*\{\s*\}");

            foreach (Match handler in handlers)
            {
                emptyHandlers.Add(handler.Groups[1].Value);
            }

            emptyHandlers.Should().BeEmpty(
                "an empty click handler must call ReportUnsupportedAsync instead of doing nothing: " +
                string.Join(", ", emptyHandlers));
        }

        // ── Retired native exports ────────────────────────────────────────────────

        /// <summary>
        /// Every retired export must carry <c>[RetiredExport]</c>, and every export that
        /// carries it must really have no caller. This keeps the retirement list honest:
        /// a retired export that gets wired by accident fails here, and a newly orphaned
        /// export cannot be left undocumented.
        /// </summary>
        [Fact]
        public void RetiredExports_HaveNoCaller()
        {
            string bridge = ReadUiSource("src/ui/BSLabTool.UI/Native/BSLabBridge.cs");
            string ui = ReadAllUiSources();

            MatchCollection retired = Regex.Matches(bridge, @"\[RetiredExport\(""(\w+):");

            retired.Count.Should().BeGreaterThan(0, "the retirement list must not be empty");

            var stillCalled = new List<string>();
            foreach (Match match in retired)
            {
                string export = match.Groups[1].Value;

                // One hit is the declaration itself; anything more means real usage.
                int references = Regex.Matches(ui, @"\b" + Regex.Escape(export) + @"\s*\(").Count;
                if (references > 1)
                {
                    stillCalled.Add($"{export} ({references} references)");
                }
            }

            stillCalled.Should().BeEmpty(
                "a retired export must not be called; remove [RetiredExport] when wiring it deliberately: " +
                string.Join(", ", stillCalled));
        }

        [Fact]
        public void RetiredExports_AreDocumentedInTheBridge()
        {
            string bridge = ReadUiSource("src/ui/BSLabTool.UI/Native/BSLabBridge.cs");

            // The attribute alone is easy to add mechanically; the comment is what a human
            // reads before deciding to wire the export.
            MatchCollection attributes = Regex.Matches(bridge, @"\[RetiredExport\(");
            MatchCollection markers = Regex.Matches(bridge, @"// ⚠ RETIRED — DO NOT WIRE WITHOUT REVIEW");

            markers.Count.Should().Be(attributes.Count,
                $"each retired export needs both the attribute and the comment ({attributes.Count} attributes, {markers.Count} comments)");
        }

        [Fact]
        public void RetiredExports_StillDeclareTheirNativeEntryPoint()
        {
            string bridge = ReadUiSource("src/ui/BSLabTool.UI/Native/BSLabBridge.cs");

            // Retirement means "unused", never "deleted": the C++ export stays in the DLL
            // for ABI stability, so its P/Invoke declaration must stay too.
            var missing = new List<string>();
            foreach (Match match in Regex.Matches(bridge, @"\[RetiredExport\(""(\w+):"))
            {
                string export = match.Groups[1].Value;
                bool declared = Regex.IsMatch(bridge, @"extern\s+\w+\s+" + Regex.Escape(export) + @"\s*\(");
                if (!declared)
                {
                    missing.Add(export);
                }
            }

            missing.Should().BeEmpty(
                "a retired export keeps its extern declaration; only the caller is removed: " +
                string.Join(", ", missing));
        }

        private static string ReadAllUiSources()
        {
            string root = FindRepositoryRoot();
            string uiRoot = Path.Combine(root, "src", "ui", "BSLabTool.UI");
            var builder = new System.Text.StringBuilder();

            foreach (string file in Directory.EnumerateFiles(uiRoot, "*.cs", SearchOption.AllDirectories))
            {
                builder.AppendLine(File.ReadAllText(file));
            }

            return builder.ToString();
        }
    }
}
