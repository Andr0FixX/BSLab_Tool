using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BSLabTool.UI.Services
{
    /// <summary>Structured diagnostic answer returned by the LLM engine.</summary>
    public sealed class AiAssistantReply
    {
        public string Title { get; set; } = "";
        public string Diagnosis { get; set; } = "";
        public string RootCause { get; set; } = "";
        public string Risk { get; set; } = "";
        public string Confidence { get; set; } = "";
        public string SuggestedAction { get; set; } = "";
        public List<string> Steps { get; set; } = new();
        public List<string> Commands { get; set; } = new();
        public List<string> SafetyGuards { get; set; } = new();
        public string Model { get; set; } = "";
    }

    public sealed class AiAssistantNotConfiguredException : Exception
    {
        public AiAssistantNotConfiguredException(string message) : base(message) { }
    }

    public sealed class AiAssistantException : Exception
    {
        public AiAssistantException(string message) : base(message) { }
    }

    /// <summary>
    /// Thin client for an OpenAI-compatible Chat Completions endpoint (Freebuff API by default).
    /// The assistant is diagnosis-only: it returns advisory steps and never touches the device.
    /// </summary>
    public sealed class AiAssistantClient
    {
        private const int MaxPromptChars = 6000;
        private const int MaxContextChars = 8000;

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };

        private const string SystemPrompt = @"You are the embedded AI repair co-pilot inside BS Lab Tool PRO, a Windows GSM/firmware servicing suite for professional mobile repair technicians.

The tool talks to devices through: ADB and Fastboot (including fastbootd dynamic partitions), MediaTek BROM/preloader with DA/DA2 and SLA-DAA handling, Qualcomm Sahara + Firehose (EDL 9008, UFS LUNs, rawprogram/patch XML), Samsung Odin/Loke with PIT parsing, Unisoc/Spreadtrum BSL + FDL1/FDL2 with PAC packages, Huawei Kirin USB COM/manufacture mode, GPT/LBA partition read-write, eMMC/UFS health inspection and payload.bin / super.img unpacking.

Operating rules:
1. You produce DIAGNOSIS AND ADVISORY STEPS ONLY. A human technician reviews every step and authorizes execution in the tool; never claim an action was performed.
2. Prefer the least destructive path. Always start with read-only telemetry (adb getprop, fastboot getvar all, partition dumps) before any write, erase, format, FRP/Knox or IMEI operation.
3. Never invent firmware versions, bootloader binary levels, partition names, test-point locations or file paths. If information is missing, state what must be read from the device first.
4. Flag hardware-level faults (PMIC rails, DRAM calibration, eMMC/UFS link, cold solder) separately from firmware/software faults.
5. Answer in the technician's language: Roman Urdu when the technician writes Roman Urdu, otherwise English.
6. Output ONE JSON object only. No markdown fences, no commentary outside the JSON.
7. Ground every answer in the DEVICE / TOOL CONTEXT block. When it gives an exact model, build id, kernel release, security patch level, page size, ABI or SELinux state, quote those values in the diagnosis instead of describing the device generically. Never restate a value that is absent — say it must be read first.
8. Kernel release, security patch level and page size decide exploit applicability. If a matched loader is listed in the context, name it. If none matched, say so plainly and explain which of those three values disqualifies the device.
9. If the context shows an ADB root shell (uid=0) already, state that the device is already rooted and do not recommend an exploit.

JSON schema:
{
  ""title"": ""short workflow title"",
  ""diagnosis"": ""what is wrong, 2-5 sentences"",
  ""root_cause"": ""most likely root cause"",
  ""risk"": ""MINIMAL | LOW | MEDIUM | HIGH with a couple of words of justification"",
  ""confidence"": ""high | medium | low"",
  ""steps"": [""ordered, concrete repair steps""],
  ""commands"": [""read-only diagnostic commands the technician can run (adb/fastboot/shell)""],
  ""safety"": [""safety guards and backups required before any write step""],
  ""action"": ""adb_read_info | adb_fastboot_master | soc_architecture | partition_doctor | manual_review""
}

Use ""action"": ""manual_review"" whenever the repair needs destructive, security or calibration operations (flash, erase, format, FRP, Knox, EFS/NV, IMEI, bootloader unlock).";

        public bool IsConfigured => AiAssistantSettingsStore.NormalizeProvider(AiAssistantSettingsStore.PreferredProviderValue()) != "internal"
                                    && !string.IsNullOrWhiteSpace(AiAssistantSettingsStore.ResolveApiKey());

        public string ModelName => AiAssistantSettingsStore.ResolveModel();

        public string Endpoint => AiAssistantSettingsStore.ResolveBaseUrl();

        public string StatusText
        {
            get
            {
                string provider = AiAssistantSettingsStore.PreferredProviderValue();

                if (provider == "internal")
                    return "● LLM OFF (internal co-pilot)";

                if (!IsConfigured)
                    return "● LLM NOT CONFIGURED";

                string suffix = AiAssistantSettingsStore.ApiKeyFromEnvironment() ? " (env key)" : "";
                string label = provider == "free" ? "FREE/GEMINI" : "PAID";
                return $"● LLM READY [{label}]{suffix}";
            }
        }

        public async Task<AiAssistantReply> AskAsync(string technicianPrompt, string deviceContext, CancellationToken cancellationToken)
        {
            string apiKey = AiAssistantSettingsStore.ResolveApiKey();

            if (string.IsNullOrWhiteSpace(apiKey))
                throw new AiAssistantNotConfiguredException(
                    "No AI API key configured. Add an OPENAI_API_KEY environment variable or save a key in the AI Analyse tab.");

            string baseUrl = AiAssistantSettingsStore.ResolveBaseUrl();
            string model = AiAssistantSettingsStore.ResolveModel();
            string url = baseUrl.TrimEnd('/') + "/chat/completions";

            string userContent =
                "DEVICE / TOOL CONTEXT:\n" + Trim(deviceContext, MaxContextChars) +
                "\n\nTECHNICIAN REQUEST:\n" + Trim(technicianPrompt, MaxPromptChars);

            var payload = new
            {
                model = model,
                temperature = 0.2,
                max_tokens = 1400,
                messages = new object[]
                {
                    new { role = "system", content = SystemPrompt },
                    new { role = "user", content = userContent }
                }
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            HttpResponseMessage response;
            string body;

            try
            {
                response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new AiAssistantException("AI request timed out after 90 seconds. Check the network connection and try again.");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new AiAssistantException($"AI request failed: {ex.Message}");
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    int status = (int)response.StatusCode;
                    string hint = status switch
                    {
                        401 => "API key rejected (401). Verify the key and that it belongs to this endpoint.",
                        403 => "Access denied (403). The key may not be allowed to use this model.",
                        404 => "Endpoint or model not found (404). Check the base URL and model name.",
                        429 => "Rate limit reached (429). Wait a moment and retry.",
                        _ => "Server returned an error."
                    };

                    throw new AiAssistantException($"AI API error {status}: {hint} {Trim(body, 300)}");
                }

                return ParseReply(body, model);
            }
        }

        private static AiAssistantReply ParseReply(string responseBody, string model)
        {
            string content;

            try
            {
                using var doc = JsonDocument.Parse(responseBody);
                var root = doc.RootElement;

                if (!root.TryGetProperty("choices", out var choices)
                    || choices.ValueKind != JsonValueKind.Array
                    || choices.GetArrayLength() == 0)
                {
                    throw new AiAssistantException("AI response contained no choices.");
                }

                var message = choices[0].TryGetProperty("message", out var msg) ? msg : default;
                if (message.ValueKind != JsonValueKind.Object
                    || !message.TryGetProperty("content", out var contentElement))
                {
                    throw new AiAssistantException("AI response contained no message content.");
                }

                content = contentElement.GetString() ?? "";
            }
            catch (AiAssistantException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new AiAssistantException($"Unreadable AI response: {ex.Message}");
            }

            if (string.IsNullOrWhiteSpace(content))
                throw new AiAssistantException("AI returned an empty answer.");

            var reply = ParseStructuredContent(content);
            reply.Model = model;
            return reply;
        }

        internal static AiAssistantReply ParseStructuredContent(string content)
        {
            var reply = new AiAssistantReply();

            int start = content.IndexOf('{');
            int end = content.LastIndexOf('}');

            if (start >= 0 && end > start)
            {
                string json = content.Substring(start, end - start + 1);

                try
                {
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;

                    reply.Title = Read(root, "title");
                    reply.Diagnosis = Read(root, "diagnosis");
                    reply.RootCause = Read(root, "root_cause");
                    reply.Risk = Read(root, "risk");
                    reply.Confidence = Read(root, "confidence");
                    reply.SuggestedAction = Read(root, "action");
                    reply.Steps = ReadList(root, "steps");
                    reply.Commands = ReadList(root, "commands");
                    reply.SafetyGuards = ReadList(root, "safety");
                }
                catch (JsonException)
                {
                    // Fall through to the plain-text mapping below.
                }
            }

            if (string.IsNullOrWhiteSpace(reply.Diagnosis) && string.IsNullOrWhiteSpace(reply.Title))
            {
                // Model answered with prose instead of the requested JSON: keep it as the diagnosis.
                reply.Title = "🤖 AI DIAGNOSIS (FREE-FORM ANSWER)";
                reply.Diagnosis = content.Trim();
            }

            if (string.IsNullOrWhiteSpace(reply.Title))
                reply.Title = "🤖 AI DIAGNOSIS";

            return reply;
        }

        private static string Read(JsonElement root, string name)
        {
            foreach (var property in root.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return property.Value.ValueKind switch
                    {
                        JsonValueKind.String => property.Value.GetString() ?? "",
                        JsonValueKind.Array => string.Join(" | ", ReadStringArray(property.Value)),
                        JsonValueKind.Undefined or JsonValueKind.Null => "",
                        _ => property.Value.ToString()
                    };
                }
            }

            return "";
        }

        private static List<string> ReadList(JsonElement root, string name)
        {
            foreach (var property in root.EnumerateObject())
            {
                if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (property.Value.ValueKind == JsonValueKind.Array)
                    return ReadStringArray(property.Value);

                if (property.Value.ValueKind == JsonValueKind.String)
                {
                    string text = property.Value.GetString() ?? "";
                    if (!string.IsNullOrWhiteSpace(text))
                        return new List<string> { text };
                }
            }

            return new List<string>();
        }

        private static List<string> ReadStringArray(JsonElement array)
        {
            var list = new List<string>();

            foreach (var item in array.EnumerateArray())
            {
                string value = item.ValueKind == JsonValueKind.String
                    ? item.GetString() ?? ""
                    : item.ToString();

                value = value.Trim();

                if (!string.IsNullOrEmpty(value))
                    list.Add(value);
            }

            return list;
        }

        internal static string MapSuggestedAction(string action)
        {
            switch ((action ?? "").Trim().ToLowerInvariant())
            {
                case "adb_read_info":
                    return "AdbReadInfo";
                case "adb_fastboot_master":
                    return "AdbFastbootMaster";
                case "soc_architecture":
                    return "SocArchitecture";
                case "partition_doctor":
                    return "PartitionDoctor";
                default:
                    return "ManualReview";
            }
        }

        private static string Trim(string? text, int maxChars)
        {
            if (string.IsNullOrEmpty(text))
                return "";

            return text.Length <= maxChars ? text : text.Substring(0, maxChars) + "\n[...truncated...]";
        }
    }
}
