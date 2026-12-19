using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BSLabTool.UI.Services;

namespace BSLabTool.UI
{
    /// <summary>
    /// LLM-backed AI assistant for the AI ANALYSE tab.
    /// Diagnosis only: the model produces a plan, the technician authorizes execution.
    /// </summary>
    public partial class MainWindow
    {
        private readonly AiAssistantClient _aiAssistant = new();
        private CancellationTokenSource? _aiAssistantCts;
        private bool _aiWorkflowFromLlm;

        private static readonly SolidColorBrush AiStatusGreen = new(Color.FromRgb(0x34, 0xD3, 0x99));
        private static readonly SolidColorBrush AiStatusRed = new(Color.FromRgb(0xF8, 0x71, 0x71));
        private static readonly SolidColorBrush AiStatusAmber = new(Color.FromRgb(0xF5, 0x9E, 0x0B));
        private static readonly SolidColorBrush AiStatusBlue = new(Color.FromRgb(0x38, 0xBD, 0xF8));

        private void RefreshAiAssistantStatus()
        {
            if (TxtAiLlmStatus == null)
                return;

            TxtAiLlmStatus.Text = _aiAssistant.StatusText;
            TxtAiLlmStatus.Foreground = _aiAssistant.IsConfigured ? AiStatusGreen : AiStatusRed;

            if (TxtAiLlmModel != null)
            {
                TxtAiLlmModel.Text = $"Model: {_aiAssistant.ModelName}  |  Endpoint: {_aiAssistant.Endpoint}";
            }
        }

        private void OnAiLlmSettingsClicked(object sender, RoutedEventArgs e)
        {
            if (PanelAiLlmSettings == null)
                return;

            bool show = PanelAiLlmSettings.Visibility != Visibility.Visible;
            PanelAiLlmSettings.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

            if (show)
            {
                string provider = AiAssistantSettingsStore.PreferredProviderValue();
                if (CmbAiProvider != null)
                    CmbAiProvider.SelectedIndex = ProviderIndex(provider);

                PopulateSettingsFields(provider);
            }
        }

        private void OnAiLlmProviderChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbAiProvider == null)
                return;

            string provider = ProviderName(CmbAiProvider.SelectedIndex);
            PopulateSettingsFields(provider);

            if (PanelAiManualEntry != null)
                PanelAiManualEntry.Visibility = Visibility.Collapsed;
            if (BtnAiManualEntry != null)
            {
                BtnAiManualEntry.IsChecked = false;
                BtnAiManualEntry.Content = "▸ Manual entry (optional)";
            }
        }

        private void OnAiManualEntryToggled(object sender, RoutedEventArgs e)
        {
            if (PanelAiManualEntry == null || BtnAiManualEntry == null)
                return;

            bool show = BtnAiManualEntry.IsChecked == true;
            PanelAiManualEntry.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            BtnAiManualEntry.Content = show ? "▾ Manual entry (optional)" : "▸ Manual entry (optional)";
        }

        private void PopulateSettingsFields(string provider)
        {
            provider = AiAssistantSettingsStore.NormalizeProvider(provider);
            bool isInternal = provider == "internal";

            if (isInternal)
            {
                if (PwdAiLlmApiKey != null) { PwdAiLlmApiKey.Password = ""; PwdAiLlmApiKey.IsEnabled = false; }
                if (TxtAiLlmModelInput != null) { TxtAiLlmModelInput.Text = ""; TxtAiLlmModelInput.IsEnabled = false; }
                if (TxtAiLlmBaseUrlInput != null) { TxtAiLlmBaseUrlInput.Text = ""; TxtAiLlmBaseUrlInput.IsEnabled = false; }
                return;
            }

            if (PwdAiLlmApiKey != null) { PwdAiLlmApiKey.Password = ""; PwdAiLlmApiKey.IsEnabled = true; }
            if (TxtAiLlmModelInput != null) TxtAiLlmModelInput.IsEnabled = true;
            if (TxtAiLlmBaseUrlInput != null) TxtAiLlmBaseUrlInput.IsEnabled = true;

            var settings = AiAssistantSettingsStore.Load();
            if (provider == "free")
            {
                if (TxtAiLlmModelInput != null) TxtAiLlmModelInput.Text = settings.FreeModel;
                if (TxtAiLlmBaseUrlInput != null) TxtAiLlmBaseUrlInput.Text = settings.FreeBaseUrl;
            }
            else
            {
                if (TxtAiLlmModelInput != null) TxtAiLlmModelInput.Text = settings.Model;
                if (TxtAiLlmBaseUrlInput != null) TxtAiLlmBaseUrlInput.Text = settings.BaseUrl;
            }
        }

        private void OnAiLlmSaveSettingsClicked(object sender, RoutedEventArgs e)
        {
            try
            {
                string provider = CmbAiProvider != null ? ProviderName(CmbAiProvider.SelectedIndex) : AiAssistantSettingsStore.PreferredProviderValue();
                provider = AiAssistantSettingsStore.NormalizeProvider(provider);

                if (provider == "internal")
                {
                    AiAssistantSettingsStore.SetPreferredProvider("internal");
                    RefreshAiAssistantStatus();
                    AppendAiAnalyseLog("[+] Switched to internal rule-based co-pilot (no LLM).");
                    if (PanelAiLlmSettings != null) PanelAiLlmSettings.Visibility = Visibility.Collapsed;
                    return;
                }

                string baseUrl = TxtAiLlmBaseUrlInput?.Text?.Trim() ?? "";
                string model = TxtAiLlmModelInput?.Text?.Trim() ?? "";
                string typedKey = PwdAiLlmApiKey?.Password?.Trim() ?? "";

                if (string.IsNullOrEmpty(baseUrl) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out _))
                {
                    MessageBox.Show(
                        "Enter a valid API base URL.",
                        "AI Assistant Settings",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                if (string.IsNullOrEmpty(model))
                {
                    MessageBox.Show("Enter the model name to use with this endpoint.",
                        "AI Assistant Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (provider == "free")
                    AiAssistantSettingsStore.SaveFree(baseUrl, model, string.IsNullOrEmpty(typedKey) ? null : typedKey);
                else
                    AiAssistantSettingsStore.SavePaid(baseUrl, model, string.IsNullOrEmpty(typedKey) ? null : typedKey);

                AiAssistantSettingsStore.SetPreferredProvider(provider);

                if (PwdAiLlmApiKey != null)
                    PwdAiLlmApiKey.Password = "";

                RefreshAiAssistantStatus();
                AppendAiAnalyseLog($"[+] LLM settings saved ({provider}). API key stored encrypted with Windows DPAPI (current user).");

                if (!string.IsNullOrEmpty(typedKey) && AiAssistantSettingsStore.ApiKeyFromEnvironment())
                {
                    AppendAiAnalyseLog("[*] Note: an environment variable is set and takes precedence over the saved key.");
                }

                if (PanelAiLlmSettings != null) PanelAiLlmSettings.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not save AI settings: {ex.Message}",
                    "AI Assistant Settings", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OnAiLlmClearKeyClicked(object sender, RoutedEventArgs e)
        {
            try
            {
                string provider = CmbAiProvider != null ? ProviderName(CmbAiProvider.SelectedIndex) : AiAssistantSettingsStore.PreferredProviderValue();
                provider = AiAssistantSettingsStore.NormalizeProvider(provider);

                if (provider == "free")
                    AiAssistantSettingsStore.ClearFreeKey();
                else if (provider == "paid")
                    AiAssistantSettingsStore.ClearPaidKey();

                if (PwdAiLlmApiKey != null)
                    PwdAiLlmApiKey.Password = "";

                RefreshAiAssistantStatus();
                AppendAiAnalyseLog("[*] Stored AI API key removed.");
            }
            catch (Exception ex)
            {
                AppendAiAnalyseLog($"[!] Could not clear AI key: {ex.Message}");
            }
        }

        private static int ProviderIndex(string provider) =>
            AiAssistantSettingsStore.NormalizeProvider(provider) switch
            {
                "free" => 1,
                "paid" => 2,
                _ => 0
            };

        private static string ProviderName(int index) =>
            index switch
            {
                1 => "free",
                2 => "paid",
                _ => "internal"
            };

        /// <summary>
        /// Runs the LLM diagnosis for the given technician prompt and renders the returned plan.
        /// Returns true when a model answer was applied to the UI.
        /// </summary>
        private async Task<bool> TryRunAiAssistantAsync(string prompt, bool logWhenUnconfigured)
        {
            if (string.IsNullOrWhiteSpace(prompt))
                return false;

            if (!_aiAssistant.IsConfigured)
            {
                if (logWhenUnconfigured)
                {
                    AppendAiAnalyseLog("[*] LLM engine not configured — using the built-in rule-based co-pilot.");
                    AppendAiAnalyseLog("[*] Open '⚙ Configure Key / Model' in the AI panel (or set OPENAI_API_KEY) to enable live AI diagnosis.");
                }

                return false;
            }

            if (ChkAiLlmAutoDiagnose != null && ChkAiLlmAutoDiagnose.IsChecked != true)
                return false;

            if (_aiAssistantCts != null)
                return false;

            _aiAssistantCts = new CancellationTokenSource();
            var token = _aiAssistantCts.Token;

            SetAiAssistantBusy(true);

            try
            {
                AppendAiAnalyseLog($"[*] 🤖 LLM ENGINE: sending diagnosis request to {_aiAssistant.ModelName}...");

                var reply = await _aiAssistant.AskAsync(prompt, BuildAiDeviceContext(), token);

                if (token.IsCancellationRequested)
                    return false;

                ApplyAiReplyToUi(reply, prompt);
                AppendAiAnalyseLog($"[+] LLM diagnosis received ({_aiAssistant.ModelName}, confidence: {Fallback(reply.Confidence, "n/a")}). Review the plan, then authorize execution.");
                return true;
            }
            catch (OperationCanceledException)
            {
                AppendAiAnalyseLog("[*] LLM request cancelled.");
                return false;
            }
            catch (AiAssistantNotConfiguredException ex)
            {
                AppendAiAnalyseLog($"[*] {ex.Message}");
                return false;
            }
            catch (AiAssistantException ex)
            {
                AppendAiAnalyseLog($"[!] LLM diagnosis unavailable: {ex.Message}");
                AppendAiAnalyseLog("[*] Rule-based co-pilot result above remains valid.");
                return false;
            }
            catch (Exception ex)
            {
                AppendAiAnalyseLog($"[!] LLM diagnosis failed: {ex.Message}");
                return false;
            }
            finally
            {
                _aiAssistantCts?.Dispose();
                _aiAssistantCts = null;
                SetAiAssistantBusy(false);
            }
        }

        private void SetAiAssistantBusy(bool busy)
        {
            if (TxtAiLlmStatus != null)
            {
                if (busy)
                {
                    TxtAiLlmStatus.Text = "● LLM THINKING...";
                    TxtAiLlmStatus.Foreground = AiStatusAmber;
                }
                else
                {
                    RefreshAiAssistantStatus();
                }
            }

            if (BtnAiAskAndPlan != null)
                BtnAiAskAndPlan.IsEnabled = !busy;

            if (BtnAiDeepDiagnose != null)
                BtnAiDeepDiagnose.IsEnabled = !busy;
        }

        private string BuildAiDeviceContext()
        {
            var report = _currentAiReport;
            var sb = new StringBuilder();

            sb.AppendLine($"Detected mode: {report.DeviceMode}");
            sb.AppendLine($"Brand / model: {report.Brand} {report.Model}");
            sb.AppendLine($"Android: {report.AndroidVersion} | Build: {report.BuildId} | ABI: {report.CpuAbi}");
            sb.AppendLine($"ROM: {report.RomType} ({report.RomDetails})");
            sb.AppendLine($"Bootloader: {report.BlDetails}");
            sb.AppendLine($"Knox: {report.KnoxDetails}");
            sb.AppendLine($"Baseband: {report.BasebandVersion}");
            sb.AppendLine($"Root: {report.RootDetails}");
            sb.AppendLine($"FRP: {report.FrpStatus}");
            sb.AppendLine($"KG state: {report.KgState}");

            // Kernel release, security patch and page size decide which exploits and loaders are
            // even applicable, so they are sent explicitly rather than left for the model to guess.
            AppendTempRootProbeContext(sb);

            if (!string.IsNullOrWhiteSpace(report.RawTelemetry))
            {
                sb.AppendLine();
                sb.AppendLine("Raw telemetry captured by the tool:");
                sb.AppendLine(report.RawTelemetry);
            }

            return sb.ToString();
        }

        /// <summary>
        /// Adds the ADB-probed identity (kernel, patch level, page size, SELinux, root shell state)
        /// when the Temp Root workspace has read the device. Silently adds nothing when it has not.
        /// </summary>
        private void AppendTempRootProbeContext(StringBuilder sb)
        {
            var device = _tempRootDevice;
            if (device == null || !device.HasIdentity) return;

            sb.AppendLine();
            sb.AppendLine("ADB-probed identity (read live from the connected device):");

            void Row(string label, string? value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                sb.AppendLine($"  {label}: {value!.Trim()}");
            }

            Row("Serial", device.Serial);
            Row("Manufacturer", device.Manufacturer);
            Row("Device codename", device.DeviceCodename);
            Row("Build display id", device.BuildDisplayId);
            Row("Android release", device.AndroidRelease);
            Row("Security patch level", device.SecurityPatch);
            Row("Kernel release (uname -r)", device.KernelRelease);
            Row("Kernel base version", device.KernelBase);
            Row("Page size", device.PageSize);
            Row("Primary ABI", device.Abi);
            Row("SELinux", device.Selinux);
            Row("ADB shell uid=0", device.RootShell ? "yes — device is already rooted or eng build" : "no");

            // Matched loaders turn "how do I root this" into a concrete answer instead of a guess.
            if (_tempRootMatches.Count > 0)
            {
                var supported = _tempRootMatches.Where(m => m.IsSupported).ToList();
                if (supported.Count > 0)
                {
                    sb.AppendLine("  Loaders matched in the local manifest for this exact model + kernel:");
                    foreach (var match in supported.Take(6))
                        sb.AppendLine($"    - {match.Describe()} [verification: {match.VerificationLabel}; kernel range: {match.Loader.KernelRange}]");
                }
                else
                {
                    sb.AppendLine("  Loaders matched in the local manifest: none for this exact model + kernel.");
                }
            }

            // Compatibility table rows (model + firmware + kernel -> loader) with honest labels.
            var table = LoadTempRootCompatibility(false);
            var compatRows = TempRootCompatibilityCatalog.Lookup(table, device.Model, device.KernelRelease, 8);
            if (compatRows.Count > 0)
            {
                sb.AppendLine("  Compatibility table rows for this model (verification label as recorded upstream):");
                foreach (var row in compatRows)
                {
                    sb.AppendLine($"    - {row.Loader} [{row.Verification}] — {row.Model} · kernel {(string.IsNullOrWhiteSpace(row.Kernel) ? "not published" : row.Kernel)} · method {row.Method} · source {row.Source}");
                }
            }
            else if (table != null)
            {
                sb.AppendLine("  Compatibility table: no row lists this model. Treat it as unsupported unless upstream says otherwise.");
            }
        }

        private void ApplyAiReplyToUi(AiAssistantReply reply, string prompt)
        {
            var plan = new AiWorkflowPlan
            {
                Title = string.IsNullOrWhiteSpace(reply.Title) ? "🤖 AI DIAGNOSIS" : reply.Title,
                IssueDetected = Fallback(
                    string.IsNullOrWhiteSpace(reply.RootCause) ? reply.Diagnosis : $"{reply.Diagnosis}  [Root cause: {reply.RootCause}]",
                    "Model returned no diagnosis text."),
                RiskLevel = Fallback(reply.Risk, "UNSPECIFIED (review required)").ToUpperInvariant(),
                ActionType = AiAssistantClient.MapSuggestedAction(reply.SuggestedAction),
                SafetyGuard = reply.SafetyGuards.Count > 0
                    ? string.Join(" | ", reply.SafetyGuards)
                    : "Pre-flight telemetry read and manual verification before any write step."
            };

            var steps = new List<string>();

            for (int i = 0; i < reply.Steps.Count; i++)
                steps.Add($"{i + 1}. {reply.Steps[i]}");

            if (reply.Commands.Count > 0)
            {
                steps.Add("");
                steps.Add("READ-ONLY COMMANDS:");
                foreach (string command in reply.Commands)
                    steps.Add($"   • {command}");
            }

            if (steps.Count == 0)
                steps.Add("1. Model returned no steps — read live device telemetry and re-ask with the specific fault.");

            plan.Steps = steps;

            _currentAiWorkflow = plan;
            _aiWorkflowFromLlm = true;

            if (TxtAiWorkflowTitle != null) TxtAiWorkflowTitle.Text = plan.Title;
            if (TxtAiWorkflowRisk != null) TxtAiWorkflowRisk.Text = $"🛡️ RISK: {plan.RiskLevel}";
            if (TxtAiWorkflowIssue != null) TxtAiWorkflowIssue.Text = $"Diagnosed Fault: {plan.IssueDetected}";
            if (TxtAiWorkflowSteps != null) TxtAiWorkflowSteps.Text = string.Join("\n", plan.Steps);
            if (TxtAiWorkflowSafety != null) TxtAiWorkflowSafety.Text = $"🛡️ Safety: {plan.SafetyGuard}";
            if (BorderAiWorkflowCard != null) BorderAiWorkflowCard.Visibility = Visibility.Visible;
            if (PanelAiWorkflowProgress != null) PanelAiWorkflowProgress.Visibility = Visibility.Collapsed;

            if (BtnAiExecuteWorkflow != null)
            {
                bool advisoryOnly = plan.ActionType == "ManualReview";
                BtnAiExecuteWorkflow.IsEnabled = true;
                BtnAiExecuteWorkflow.Content = advisoryOnly
                    ? "🧭 GET ADVISORY STEPS (NO AUTO EXECUTION)"
                    : "⚡ AUTHORIZE & EXECUTE WORKFLOW";
                BtnAiExecuteWorkflow.Background = advisoryOnly
                    ? new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69))
                    : new SolidColorBrush(Color.FromRgb(0x05, 0x96, 0x69));
            }

            if (TxtAiAssistantResponse != null)
            {
                TxtAiAssistantResponse.Text = FormatAiReplyText(reply, prompt);
                TxtAiAssistantResponse.Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x0E, 0x1A));
                TxtAiAssistantResponse.Foreground = AiStatusBlue;
            }

            if (TxtAiResponseHeader != null)
                TxtAiResponseHeader.Text = $"🤖 AI RESPONSE: {plan.Title}  ·  {_aiAssistant.ModelName}";

            OnAiSubTabResponseClicked(null, null);
        }

        private string FormatAiReplyText(AiAssistantReply reply, string prompt)
        {
            var sb = new StringBuilder();
            var report = _currentAiReport;
            string device = string.IsNullOrWhiteSpace(report.Brand) || report.Brand == "Unknown"
                ? $"Standalone bench mode ({report.DeviceMode})"
                : $"{report.Brand} {report.Model} — Android {report.AndroidVersion}, {report.DeviceMode}";

            sb.AppendLine("═══════════════════════════════════════════════════════════════════════════════");
            sb.AppendLine("🤖 BS LAB AI EXPERT ASSISTANT — LIVE LLM DIAGNOSIS");
            sb.AppendLine($"Model        : {_aiAssistant.ModelName}");
            sb.AppendLine($"Timestamp    : {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"Target       : {device}");
            sb.AppendLine($"Risk         : {Fallback(reply.Risk, "unspecified")}   |   Confidence: {Fallback(reply.Confidence, "n/a")}");
            sb.AppendLine("═══════════════════════════════════════════════════════════════════════════════");
            sb.AppendLine();
            sb.AppendLine($"TECHNICIAN REQUEST: {prompt}");
            sb.AppendLine();
            sb.AppendLine("📌 DIAGNOSIS:");
            sb.AppendLine(Wrap(Fallback(reply.Diagnosis, "No diagnosis text returned.")));
            sb.AppendLine();

            if (!string.IsNullOrWhiteSpace(reply.RootCause))
            {
                sb.AppendLine("📌 ROOT CAUSE:");
                sb.AppendLine(Wrap(reply.RootCause));
                sb.AppendLine();
            }

            if (reply.Steps.Count > 0)
            {
                sb.AppendLine("📌 RECOMMENDED STEPS:");
                for (int i = 0; i < reply.Steps.Count; i++)
                    sb.AppendLine($"  {i + 1}. {reply.Steps[i]}");
                sb.AppendLine();
            }

            if (reply.Commands.Count > 0)
            {
                sb.AppendLine("📌 READ-ONLY DIAGNOSTIC COMMANDS:");
                foreach (string command in reply.Commands)
                    sb.AppendLine($"   • {command}");
                sb.AppendLine();
            }

            if (reply.SafetyGuards.Count > 0)
            {
                sb.AppendLine("📌 SAFETY GUARDS (REQUIRED BEFORE ANY WRITE):");
                foreach (string guard in reply.SafetyGuards)
                    sb.AppendLine($"   • {guard}");
                sb.AppendLine();
            }

            sb.AppendLine("───────────────────────────────────────────────────────────────────────────────");
            sb.AppendLine(_aiWorkflowFromLlm && _currentAiWorkflow?.ActionType == "ManualReview"
                ? "🛡️ DIAGNOSIS ONLY: this repair needs write / security operations. Execute them manually from the dedicated module after verifying the device."
                : "🛡️ DIAGNOSIS ONLY: the plan above is advisory. Press [AUTHORIZE & EXECUTE WORKFLOW] to run the tool-side operations.");
            sb.AppendLine("Model output can be wrong — verify firmware versions and partition names on the device first.");
            sb.AppendLine("───────────────────────────────────────────────────────────────────────────────");

            return sb.ToString();
        }

        private static string Fallback(string? value, string fallback) =>
            string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

        private static string Wrap(string text)
        {
            const int width = 92;
            var sb = new StringBuilder();
            int lineLength = 0;

            foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (lineLength == 0)
                {
                    sb.Append(word);
                    lineLength = word.Length;
                    continue;
                }

                if (lineLength + 1 + word.Length > width)
                {
                    sb.AppendLine();
                    sb.Append(word);
                    lineLength = word.Length;
                }
                else
                {
                    sb.Append(' ').Append(word);
                    lineLength += 1 + word.Length;
                }
            }

            return sb.ToString().TrimEnd();
        }
    }
}
