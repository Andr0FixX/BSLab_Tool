using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace BSLabTool.UI
{
    public partial class MainWindow
    {
        // =====================================================================
        //  GLOBAL UI POLISH: logs, tooltips, button hierarchy, cards, top bar,
        //  sidebar navigation, grouped tabs, brand matrix.
        // =====================================================================

        private DispatcherTimer? _topStatusTimer;
        private bool _topStatusBusy;
        private int _topStatusTick;
        private bool _brandMatrixAllShown;

        private static readonly SolidColorBrush UiBrushGreen = new(Color.FromRgb(0x34, 0xD3, 0x99));
        private static readonly SolidColorBrush UiBrushAmber = new(Color.FromRgb(0xFB, 0xBF, 0x24));
        private static readonly SolidColorBrush UiBrushRed = new(Color.FromRgb(0xF8, 0x71, 0x71));
        private static readonly SolidColorBrush UiBrushBlue = new(Color.FromRgb(0x60, 0xA5, 0xFA));
        private static readonly SolidColorBrush UiBrushGray = new(Color.FromRgb(0x94, 0xA3, 0xB8));
        private static readonly SolidColorBrush UiBrushNeutral = new(Color.FromRgb(0xCB, 0xD5, 0xE1));
        private static readonly SolidColorBrush UiBrushTime = new(Color.FromRgb(0x64, 0x74, 0x8B));
        private static readonly SolidColorBrush UiBrushCyan = new(Color.FromRgb(0x4D, 0xD0, 0xE1));

        private const int UiLogMaxLines = 3000;

        // ---------------------------------------------------------------------
        //  Color-coded log helpers (used by every RichTextBox log console)
        // ---------------------------------------------------------------------
        private static (string Icon, string ColorHex, string Text) ClassifyUiLog(string message)
        {
            string trimmed = message.TrimStart();
            if (trimmed.StartsWith("[+]", StringComparison.Ordinal)) return ("✓", "#34D399", trimmed.Substring(3).TrimStart());
            if (trimmed.StartsWith("[!]", StringComparison.Ordinal)) return ("⚠", "#FBBF24", trimmed.Substring(3).TrimStart());
            if (trimmed.StartsWith("[-]", StringComparison.Ordinal)) return ("✗", "#F87171", trimmed.Substring(3).TrimStart());
            if (trimmed.StartsWith("[TEMP ROOT]", StringComparison.Ordinal)) return ("✗", "#F87171", trimmed);
            if (trimmed.StartsWith("[*]", StringComparison.Ordinal)) return ("ℹ", "#60A5FA", trimmed.Substring(3).TrimStart());
            if (trimmed.StartsWith("===", StringComparison.Ordinal)) return ("ℹ", "#38BDF8", trimmed);
            return (" ", "#CBD5E1", message);
        }

        private static SolidColorBrush UiLogBrush(string hex)
        {
            try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
            catch { return new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1)); }
        }

        private void AppendLogLine(RichTextBox? rtb, string time, string message)
        {
            if (rtb == null) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => AppendLogLine(rtb, time, message)));
                return;
            }
            try
            {
                var (icon, colorHex, text) = ClassifyUiLog(message ?? string.Empty);
                var brush = UiLogBrush(colorHex);
                var doc = rtb.Document;
                var paragraph = new Paragraph { Margin = new Thickness(0) };
                if (!string.IsNullOrEmpty(time))
                {
                    paragraph.Inlines.Add(new Run(time + "  ") { Foreground = UiBrushTime, FontFamily = new FontFamily("Consolas") });
                }
                paragraph.Inlines.Add(new Run(icon + " ") { Foreground = brush, FontWeight = FontWeights.Bold });
                paragraph.Inlines.Add(new Run(text) { Foreground = brush });

                while (doc.Blocks.Count >= UiLogMaxLines)
                {
                    Block? first = doc.Blocks.FirstBlock;
                    if (first == null || !doc.Blocks.Remove(first)) break;
                }
                doc.Blocks.Add(paragraph);
                rtb.ScrollToEnd();
            }
            catch { }
        }

        private static string GetRichLogText(RichTextBox? rtb)
        {
            if (rtb == null) return string.Empty;
            try
            {
                var lines = new List<string>();
                foreach (Block block in rtb.Document.Blocks)
                {
                    lines.Add(new TextRange(block.ContentStart, block.ContentEnd).Text.TrimEnd('\r', '\n'));
                }
                return string.Join(Environment.NewLine, lines);
            }
            catch { return string.Empty; }
        }

        private static void ClearRichLog(RichTextBox? rtb)
        {
            try { rtb?.Document.Blocks.Clear(); } catch { }
        }

        // ---------------------------------------------------------------------
        //  Initialization
        // ---------------------------------------------------------------------
        private void InitializeUiPolish()
        {
            ApplyBrandMatrixVisibility();
            RefreshTopAiStatus();
            _topStatusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            _topStatusTimer.Tick += async (_, _) => await RefreshTopHardwareStatusAsync();
            _topStatusTimer.Start();
            Loaded += (s, e) =>
            {
                OnLoadedUiPolish();
                _ = RefreshTopHardwareStatusAsync();
            };
        }

        private void OnLoadedUiPolish()
        {
            try
            {
                foreach (var btn in LogicalDescendants(this).OfType<Button>().ToList())
                {
                    ApplyButtonTooltip(btn);
                }
                foreach (var btn in LogicalDescendants(this).OfType<Button>().ToList())
                {
                    ApplyButtonHierarchy(btn);
                }
                foreach (var view in GetAllViewRoots())
                {
                    if (view != null) PolishCardsInView(view);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[UI Polish] " + ex.Message);
            }
        }

        // ---------------------------------------------------------------------
        //  Top bar status
        // ---------------------------------------------------------------------
        private void RefreshTopAiStatus()
        {
            if (TxtTopAiStatus == null) return;
            bool ok = _aiAssistant.IsConfigured;
            TxtTopAiStatus.Text = ok ? "AI: READY" : "AI: NOT CONFIGURED";
            TxtTopAiStatus.Foreground = ok ? UiBrushGreen : UiBrushAmber;
        }

        private void SetTopOtaStatus(OtaSyncOutcome outcome)
        {
            if (TxtTopOtaStatus == null) return;
            switch (outcome)
            {
                case OtaSyncOutcome.Updated:
                    TxtTopOtaStatus.Text = "DB: PATCH APPLIED";
                    TxtTopOtaStatus.Foreground = UiBrushAmber;
                    break;
                case OtaSyncOutcome.UpToDate:
                    TxtTopOtaStatus.Text = "DB: UP TO DATE";
                    TxtTopOtaStatus.Foreground = UiBrushGreen;
                    break;
                default:
                    TxtTopOtaStatus.Text = "DB: CHECK FAILED";
                    TxtTopOtaStatus.Foreground = UiBrushRed;
                    break;
            }
        }

        private async Task RefreshTopHardwareStatusAsync()
        {
            if (_topStatusBusy) return;
            _topStatusBusy = true;
            try
            {
                _topStatusTick++;
                string adbOut = await RunTopStatusCliAsync("adb.exe", "devices -l", 4000);
                bool connected = false;
                bool unauthorized = false;
                string serial = "";
                foreach (string raw in adbOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
                    if (line.StartsWith("[!]")) continue;
                    string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 2) continue;
                    if (parts[1].Equals("unauthorized", StringComparison.OrdinalIgnoreCase)) { unauthorized = true; continue; }
                    if (parts[1].Equals("device", StringComparison.OrdinalIgnoreCase))
                    {
                        connected = true;
                        serial = parts[0];
                        break;
                    }
                }

                if (LedTopAdb != null) LedTopAdb.Fill = connected ? UiBrushGreen : unauthorized ? UiBrushAmber : UiBrushRed;
                if (TxtTopAdbStatus != null)
                {
                    TxtTopAdbStatus.Text = connected ? $"ADB: CONNECTED ({serial})" : unauthorized ? "ADB: UNAUTHORIZED" : "ADB: NO DEVICE";
                    TxtTopAdbStatus.Foreground = connected ? UiBrushGreen : unauthorized ? UiBrushAmber : UiBrushRed;
                }

                if (connected && (_topStatusTick % 3 == 1 || (TxtTopBatteryStatus?.Text ?? "").EndsWith("—")))
                {
                    string batt = await RunTopStatusCliAsync("adb.exe", "-s " + serial + " shell dumpsys battery", 4000);
                    Match m = Regex.Match(batt, @"level:\s*(\d+)");
                    if (m.Success && int.TryParse(m.Groups[1].Value, out int level))
                    {
                        if (TxtTopBatteryStatus != null)
                        {
                            TxtTopBatteryStatus.Text = $"BATTERY: {level}%";
                            TxtTopBatteryStatus.Foreground = level >= 30 ? UiBrushGreen : UiBrushRed;
                        }
                    }
                }
                else if (!connected && TxtTopBatteryStatus != null)
                {
                    TxtTopBatteryStatus.Text = "BATTERY: —";
                    TxtTopBatteryStatus.Foreground = UiBrushGray;
                }

                RefreshTopAiStatus();
            }
            catch { }
            finally { _topStatusBusy = false; }
        }

        private async Task<string> RunTopStatusCliAsync(string exeName, string arguments, int timeoutMs)
        {
            return await Task.Run(() =>
            {
                try
                {
                    string tool = GetToolPath(exeName);
                    if (string.IsNullOrWhiteSpace(tool) || !System.IO.File.Exists(tool)) return "";
                    var psi = new ProcessStartInfo
                    {
                        FileName = tool,
                        Arguments = arguments,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var proc = Process.Start(psi);
                    if (proc == null) return "";
                    string output = proc.StandardOutput.ReadToEnd();
                    if (!proc.WaitForExit(timeoutMs))
                    {
                        try { proc.Kill(entireProcessTree: true); } catch { }
                    }
                    return output ?? "";
                }
                catch { return ""; }
            });
        }

        // ---------------------------------------------------------------------
        //  Brand matrix
        // ---------------------------------------------------------------------
        private void OnBrandMatrixToggleClicked(object sender, RoutedEventArgs e)
        {
            _brandMatrixAllShown = !_brandMatrixAllShown;
            ApplyBrandMatrixVisibility();
        }

        private void ApplyBrandMatrixVisibility()
        {
            Visibility v = _brandMatrixAllShown ? Visibility.Visible : Visibility.Collapsed;
            if (CardBrandHuawei != null) CardBrandHuawei.Visibility = v;
            if (CardBrandTranssion != null) CardBrandTranssion.Visibility = v;
            if (CardBrandPixel != null) CardBrandPixel.Visibility = v;
            if (CardBrandMotorola != null) CardBrandMotorola.Visibility = v;
            if (BtnBrandMatrixToggle != null)
            {
                BtnBrandMatrixToggle.Content = _brandMatrixAllShown ? "Show main brands ▴" : "Show all brands ▾";
            }
        }

        // ---------------------------------------------------------------------
        //  Grouped top tabs
        // ---------------------------------------------------------------------
        private void OnTopGroupClicked(object sender, RoutedEventArgs e)
        {
            if (sender is not Button b) return;
            string group = b.Tag as string ?? "AutoHub";
            ShowSubGroup(group);

            Button? current = _currentActiveNavTab;
            if (!IsTabInGroup(current, group))
            {
                Button? target = FirstTabInGroup(group);
                if (target != null) OnNavTabClicked(target, new RoutedEventArgs());
            }
            else
            {
                UpdateTopGroupForTab(current);
            }
        }

        private Button? FirstTabInGroup(string group) => group switch
        {
            "Modules" => TabBtnQualcomm,
            "Tools" => TabUatPartition,
            "Ai" => TabBtnAiAnalyse,
            _ => TabBtnAutoHub
        };

        private bool IsTabInGroup(Button? tab, string group)
        {
            if (tab == null) return false;
            return group switch
            {
                "Modules" => tab == TabBtnQualcomm || tab == TabBtnMtk || tab == TabBtnSamsung || tab == TabBtnUnisoc || tab == TabBtnHuawei || tab == TabBtnFastboot,
                "Tools" => tab == TabUatPartition || tab == TabBtnPartDoctor || tab == TabUatBackup || tab == TabBtnBackup || tab == TabUatDiag || tab == TabUatDump || tab == TabUatFlasher,
                "Ai" => tab == TabBtnAiAnalyse || tab == TabBtnTempRoot,
                _ => tab == TabBtnAutoHub || tab == TabUatServices
            };
        }

        private string? GroupOfTab(Button? tab)
        {
            if (tab == null) return null;
            if (IsTabInGroup(tab, "AutoHub")) return "AutoHub";
            if (IsTabInGroup(tab, "Modules")) return "Modules";
            if (IsTabInGroup(tab, "Tools")) return "Tools";
            if (IsTabInGroup(tab, "Ai")) return "Ai";
            return null;
        }

        private void ShowSubGroup(string group)
        {
            if (SpSubAutoHub != null) SpSubAutoHub.Visibility = group == "AutoHub" ? Visibility.Visible : Visibility.Collapsed;
            if (SpSubModules != null) SpSubModules.Visibility = group == "Modules" ? Visibility.Visible : Visibility.Collapsed;
            if (SpSubTools != null) SpSubTools.Visibility = group == "Tools" ? Visibility.Visible : Visibility.Collapsed;
            if (SpSubAi != null) SpSubAi.Visibility = group == "Ai" ? Visibility.Visible : Visibility.Collapsed;

            Style reg = (Style)FindResource("CyberNavTab");
            Style act = (Style)FindResource("ActiveNavTab");
            void Set(Button? btn, bool active)
            {
                if (btn == null) return;
                btn.ClearValue(Control.BackgroundProperty);
                btn.ClearValue(Control.ForegroundProperty);
                btn.ClearValue(Control.BorderBrushProperty);
                btn.ClearValue(Control.FontWeightProperty);
                btn.Style = active ? act : reg;
            }
            Set(TopTabAutoHub, group == "AutoHub");
            Set(TopTabModules, group == "Modules");
            Set(TopTabTools, group == "Tools");
            Set(TopTabAi, group == "Ai");
        }

        private void SyncActiveTabForView(FrameworkElement view)
        {
            Button? tab = view.Name switch
            {
                "ViewAutoHub" => TabBtnAutoHub,
                "ViewMtk" => TabBtnMtk,
                "ViewFastboot" => TabBtnFastboot,
                "ViewSamsung" => TabBtnSamsung,
                "ViewUnisoc" => TabBtnUnisoc,
                "ViewHuawei" => TabBtnHuawei,
                "ViewUatPartition" => TabUatPartition,
                "ViewUatFlasher" => TabUatFlasher,
                "ViewUatBackup" => TabUatBackup,
                "ViewUatDiag" => TabUatDiag,
                "ViewUatDump" => TabUatDump,
                "ViewAiAnalyse" => TabBtnAiAnalyse,
                "ViewTempRoot" => TabBtnTempRoot,
                "ViewBackup" => TabBtnBackup,
                "ViewSettings" => TabBtnSettings,
                _ => null
            };
            if (tab != null) SetActiveNavTab(tab);
        }

        private void UpdateTopGroupForTab(Button? tab)
        {
            string? group = GroupOfTab(tab);
            if (group != null) ShowSubGroup(group);
        }

        // ---------------------------------------------------------------------
        //  Sidebar navigation + active highlight
        // ---------------------------------------------------------------------
        private void OnSidebarNavClicked(object sender, RoutedEventArgs e)
        {
            if (sender is not Button b) return;
            if (string.Equals(b.Tag as string, "isp", StringComparison.OrdinalIgnoreCase))
            {
                OnOpenIspJtagSuiteClicked(sender, e);
                return;
            }
            Button? tab = (b.Tag as string ?? "").ToLowerInvariant() switch
            {
                "autohub" => TabBtnAutoHub,
                "qualcomm" => TabBtnQualcomm,
                "mtk" => TabBtnMtk,
                "samsung" => TabBtnSamsung,
                "unisoc" => TabBtnUnisoc,
                "huawei" => TabBtnHuawei,
                "partition" => TabUatPartition,
                "backup" => TabUatBackup,
                "diag" => TabUatDiag,
                "dump" => TabUatDump,
                "ai" => TabBtnAiAnalyse,
                "temproot" => TabBtnTempRoot,
                _ => null
            };
            if (tab != null) OnNavTabClicked(tab, new RoutedEventArgs());
        }

        private IEnumerable<Button> SidebarNavButtons()
        {
            yield return BtnSideAutoHub;
            yield return BtnSideQualcomm;
            yield return BtnSideMtk;
            yield return BtnSideSamsung;
            yield return BtnSideUnisoc;
            yield return BtnSideHuawei;
            yield return BtnSidePartition;
            yield return BtnSideBackup;
            yield return BtnSideDiag;
            yield return BtnSideDump;
            yield return BtnSideIsp;
            yield return BtnSideAiAnalyse;
            yield return BtnSideTempRoot;
        }

        private void UpdateSidebarHighlight(Button? tab)
        {
            Button? active = tab switch
            {
                null => null,
                _ when tab == TabBtnAutoHub || tab == TabUatServices => BtnSideAutoHub,
                _ when tab == TabBtnQualcomm => BtnSideQualcomm,
                _ when tab == TabBtnMtk => BtnSideMtk,
                _ when tab == TabBtnSamsung => BtnSideSamsung,
                _ when tab == TabBtnUnisoc => BtnSideUnisoc,
                _ when tab == TabBtnHuawei => BtnSideHuawei,
                _ when tab == TabUatPartition || tab == TabBtnPartDoctor => BtnSidePartition,
                _ when tab == TabUatBackup || tab == TabBtnBackup => BtnSideBackup,
                _ when tab == TabUatDiag => BtnSideDiag,
                _ when tab == TabUatDump => BtnSideDump,
                _ when tab == TabBtnAiAnalyse => BtnSideAiAnalyse,
                _ when tab == TabBtnTempRoot => BtnSideTempRoot,
                _ => null
            };

            Style reg = (Style)FindResource("SidebarBtn");
            Style act = (Style)FindResource("SidebarBtnActive");
            foreach (Button b in SidebarNavButtons())
            {
                if (b == null) continue;
                b.Style = ReferenceEquals(b, active) ? act : reg;
            }
        }

        // ---------------------------------------------------------------------
        //  Tooltips (every button, format "Name: What it does")
        // ---------------------------------------------------------------------
        private static string CleanButtonName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = Regex.Replace(raw, @"[\uD800-\uDFFF\u2600-\u27BF\uFE0F\u200D\u20E3\u2B00-\u2BFF]", " ");
            s = Regex.Replace(s, @"\s+", " ").Trim(' ', ':', '-', '—', '·', '.', '!');
            if (s.Length > 38) s = s.Substring(0, 38).Trim();
            return s;
        }

        private static string SplitCamel(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            string s = Regex.Replace(name, "^(Btn|Tab|Chk|Txt|Cmb)", "");
            s = Regex.Replace(s, "([a-z])([A-Z])", "$1 $2");
            return s.Trim();
        }

        private static readonly (string Key, string Desc)[] TooltipGuesses =
        {
            ("auto-detect", "automatically detect the connected device"),
            ("detect", "detect the connected device"),
            ("read info", "read device information"),
            ("read gpt", "read the live GPT partition table"),
            ("read", "read data from the device"),
            ("flash", "start the flashing operation"),
            ("verify", "verify the current state"),
            ("check", "check the device status"),
            ("refresh", "refresh the list and status"),
            ("install", "install the selected file"),
            ("copy", "copy the log to the clipboard"),
            ("clear", "clear the current output"),
            ("browse", "browse for a file"),
            ("reload", "reload the current data"),
            ("backup", "create a backup"),
            ("restore", "restore from backup"),
            ("erase", "erase the selected data. This cannot be undone"),
            ("factory reset", "factory reset the device. This erases user data"),
            ("format", "format the selected storage. This cannot be undone"),
            ("wipe", "wipe the selected data. This cannot be undone"),
            ("unlock", "unlock the bootloader or lock"),
            ("abort", "stop the current operation immediately"),
            ("dump", "dump the selected data"),
            ("scan", "scan connected hardware"),
            ("connect", "connect to the selected target"),
            ("save", "save the current settings"),
            ("export", "export the current data"),
            ("import", "import data from a file"),
            ("stop", "stop the running task"),
            ("cancel", "cancel the current dialog or task"),
            ("start", "start the selected operation"),
            ("open", "open the selected tool"),
            ("test", "run a test"),
            ("select", "select the item"),
            ("copy log", "copy the log to the clipboard"),
            ("settings", "open tool settings"),
            ("close", "close the window"),
            ("minimize", "minimize the window"),
            ("maximize", "maximize or restore the window"),
            ("snapshot", "take an instant UI snapshot"),
            ("language", "switch the application language"),
            ("power", "exit the application safely")
        };

        private static string GuessButtonAction(string lowerName)
        {
            foreach (var (key, desc) in TooltipGuesses)
            {
                if (lowerName.Contains(key)) return desc;
            }
            if (lowerName.Contains("1-click") || lowerName.Contains("pilot")) return "run the one-click automatic operation";
            return "run the " + lowerName + " action";
        }

        private void ApplyButtonTooltip(Button b)
        {
            try
            {
                string name = ButtonText(b);
                if (string.IsNullOrWhiteSpace(name)) name = SplitCamel(b.Name);
                string existing = b.ToolTip as string ?? "";
                if (string.IsNullOrWhiteSpace(existing) && b.ToolTip != null) return; // complex tooltip, keep

                // Sidebar tooltips already use "Name — description".
                if (existing.Contains(" — ")) return;

                if (string.IsNullOrWhiteSpace(name))
                {
                    if (string.IsNullOrWhiteSpace(existing)) b.ToolTip = "Button: run this action";
                    return;
                }
                string lower = name.ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(existing))
                {
                    b.ToolTip = $"{name}: {GuessButtonAction(lower)}";
                    return;
                }
                if (existing.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)) return;
                if (existing.Contains(": ") && !existing.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                {
                    b.ToolTip = $"{name}: {existing}";
                    return;
                }
                if (existing.Equals(name, StringComparison.OrdinalIgnoreCase) || existing.Equals(lower, StringComparison.OrdinalIgnoreCase))
                {
                    b.ToolTip = $"{name}: {GuessButtonAction(lower)}";
                    return;
                }
                if (existing.Contains(": "))
                {
                    // Existing "Name: desc" with another label, keep it if it has a description.
                    return;
                }
                b.ToolTip = $"{name}: {existing}";
            }
            catch { }
        }

        private static string ButtonText(Button b)
        {
            if (b.Content is not string raw) return "";
            string first = raw.Split('\n')[0];
            return CleanButtonName(first);
        }

        // ---------------------------------------------------------------------
        //  Button hierarchy: primary / secondary / destructive / disabled
        // ---------------------------------------------------------------------
        private static readonly string[] SkippedStyleKeys =
        {
            "WindowCtrlButton", "WindowCloseButton", "SubTabButtonActive", "SubTabButtonInactive",
            "BrandCardQuickBtn", "CyberBulletButton", "CyberNavTab", "ActiveNavTab",
            "SidebarBtn", "SidebarBtnActive"
        };

        private void ApplyButtonHierarchy(Button b)
        {
            try
            {
                if (b.Content is not string) return;
                if (IsInsideView(b, "ViewTempRoot")) return;

                Style? current = b.Style;
                if (current != null)
                {
                    foreach (string key in SkippedStyleKeys)
                    {
                        if (ReferenceEquals(current, TryFindResource(key))) return;
                    }
                    // TempRoot buttons keep their own tuned styles.
                    foreach (string key in new[] { "TempRootBtn", "TempRootBtnPrimary", "TempRootBtnSecondary", "TempRootBtnDanger", "TempRootLinkBtn" })
                    {
                        object? res = TryFindResource(key);
                        if (res != null && ReferenceEquals(current, res)) return;
                    }
                }

                string text = ButtonText(b);
                if (string.IsNullOrWhiteSpace(text)) return;
                string lower = " " + text.ToLowerInvariant() + " ";

                bool destructive =
                    lower.Contains("erase") || lower.Contains("factory reset") || lower.Contains("factory format") ||
                    lower.Contains("format") || lower.Contains("wipe") || lower.Contains("unlock") ||
                    lower.Contains("abort") || lower.Contains("emergency") || lower.Contains("destroy") ||
                    lower.Contains("unbrick") ||
                    lower.Contains("reset frp") || lower.Contains("frp reset") || lower.Contains(" frp erase");

                bool primary =
                    lower.Contains("auto-detect") || lower.Contains("autodetect") || lower.Contains("detect") ||
                    lower.Contains("read info") || lower.Contains("read device") || lower.Contains("flash") ||
                    lower.Contains("verify") || lower.Contains("check") || lower.Contains("auto pilot") ||
                    lower.Contains("1-click") || lower.Contains("deep diagnose") || lower.Contains("connect") ||
                    lower.Contains("scan");

                string chosenKey = destructive ? "GsBtnDestructive"
                    : primary ? "GsBtnPrimary"
                    : "GsBtnNeutral";

                // Secondary explicit keywords take priority over neutral.
                bool secondary =
                    lower.Contains("refresh") || lower.Contains("install") || lower.Contains("copy") ||
                    lower.Contains("clear") || lower.Contains("browse") || lower.Contains("reload") ||
                    lower.Contains("filter") || lower.Contains("export") || lower.Contains("import") ||
                    lower.Contains("save") || lower.Contains("load ") || lower.Contains("back") ||
                    lower.Contains("view") || lower.Contains("open") || lower.Contains("search") ||
                    lower.Contains("cancel") || lower.Contains("exit") || lower.Contains("stop");
                if (!destructive && !primary && secondary) chosenKey = "GsBtnSecondary";

                // Huawei status Scan stays secondary (dark gray), as the hierarchy asks.
                if (b.Name == "BtnHuaweiScanPorts") chosenKey = "GsBtnSecondary";

                // Keep "Read Info" style primary, "Refresh" secondary etc.
                if (TryFindResource(chosenKey) is not Style style) return;

                b.ClearValue(Control.BackgroundProperty);
                b.ClearValue(Control.ForegroundProperty);
                b.ClearValue(Control.BorderBrushProperty);
                b.ClearValue(Control.BorderThicknessProperty);
                b.ClearValue(Control.FontWeightProperty);
                b.Style = style;
            }
            catch { }
        }

        private static bool IsInsideView(DependencyObject d, string viewName)
        {
            DependencyObject? cur = d;
            while (cur != null)
            {
                if (cur is FrameworkElement fe && fe.Name == viewName) return true;
                cur = LogicalTreeHelper.GetParent(cur);
            }
            return false;
        }

        // ---------------------------------------------------------------------
        //  Shared card style: padding 10, margin 5, border 1 #334155, cyan header
        // ---------------------------------------------------------------------
        private IEnumerable<FrameworkElement> GetAllViewRoots()
        {
            var names = new[]
            {
                "ViewAutoHub", "ViewMtk", "ViewFastboot", "ViewSamsung", "ViewUnisoc", "ViewHuawei",
                "ViewXiaomi", "ViewOppo", "ViewVivo", "ViewItAdmin", "ViewAiAnalyse",
                "ViewUatPartition", "ViewUatFlasher", "ViewUatBackup", "ViewUatDiag",
                "ViewUatDump", "ViewBackup", "ViewSettings"
            };
            foreach (string n in names)
            {
                if (FindName(n) is FrameworkElement fe) yield return fe;
            }
        }

        private void PolishCardsInView(FrameworkElement view)
        {
            if (view.Name == "ViewTempRoot") return; // Temp Root uses its own tuned compact layout.
            foreach (Border b in LogicalDescendants(view).OfType<Border>().ToList())
            {
                if (!IsCardBorder(b)) continue;
                b.Padding = new Thickness(10);
                b.BorderThickness = new Thickness(1);
                b.BorderBrush = UiBrushCyan == null ? b.BorderBrush : new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55));
                if (b.Margin == new Thickness(0) && b.Parent is Panel && b.Parent is not ScrollViewer)
                {
                    // keep layout spacing from parent containers, only add a small outer margin when none exists
                    if (!IsInsideView(b, "ViewTempRoot")) b.Margin = new Thickness(5);
                }
                TextBlock? header = FindCardHeader(b);
                if (header != null)
                {
                    header.Foreground = UiBrushCyan;
                    header.FontWeight = FontWeights.Bold;
                }
            }
        }

        private static bool IsCardBorder(Border b)
        {
            try
            {
                if (b.BorderThickness != new Thickness(1)) return false;
                if (b.CornerRadius.TopLeft < 3) return false;
                if (b.Padding == new Thickness(0)) return false;
                if (b.Background is not SolidColorBrush sb) return false;
                if (sb.Color.A == 0) return false;
                int brightness = sb.Color.R + sb.Color.G + sb.Color.B;
                if (brightness > 0x40 * 3) return false;
                if (b.Child is TextBlock || b.Child is Button || b.Child is Border) return false;
                if (b.Child is not Panel && b.Child is not ScrollViewer && b.Child is not Decorator) return false;
                if (!double.IsNaN(b.Height) && b.Height < 44) return false;
                if (!double.IsNaN(b.MaxHeight) && b.MaxHeight < 44) return false;
                if (b.Name.StartsWith("Badge") || b.Name.Contains("Row") || b.Name.Contains("Bar")) return false;
                return true;
            }
            catch { return false; }
        }

        private static TextBlock? FindCardHeader(Border card)
        {
            foreach (TextBlock tb in LogicalDescendants(card).OfType<TextBlock>())
            {
                if (IsInsideButton(tb, card)) continue;
                string t = (tb.Text ?? "").Trim();
                if (t.Length < 3 || t.Length > 60) continue;
                if (tb.FontSize < 9) continue;
                if (tb.FontWeight < FontWeights.SemiBold) continue;
                if (t.StartsWith("●") || t.StartsWith("○") || t.StartsWith("✓") || t.StartsWith("✗") || t.StartsWith("⚠")) continue;
                if (t.Contains("READY") || t.Contains("OFFLINE") || t.Contains("STANDBY")) continue;
                return tb;
            }
            return null;
        }

        private static bool IsInsideButton(DependencyObject d, DependencyObject stopAt)
        {
            DependencyObject? cur = LogicalTreeHelper.GetParent(d);
            while (cur != null && !ReferenceEquals(cur, stopAt))
            {
                if (cur is Button) return true;
                cur = LogicalTreeHelper.GetParent(cur);
            }
            return false;
        }

        private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
        {
            foreach (object child in LogicalTreeHelper.GetChildren(root))
            {
                if (child is DependencyObject d)
                {
                    yield return d;
                    foreach (var sub in LogicalDescendants(d)) yield return sub;
                }
            }
        }
    }
}
