using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BSLabTool.UI.Services
{
    /// <summary>
    /// Configuration for the LLM-backed AI assistant.
    /// Two online providers are supported alongside the always-available internal rule-based co-pilot:
    ///   - "paid": any OpenAI-compatible endpoint (Freebuff by default), key from env or DPAPI store.
    ///   - "free": Google AI Studio (Gemini) via its OpenAI-compatible endpoint, key from env or DPAPI store.
    /// The API key is never stored in plain text: it is protected with Windows DPAPI for the
    /// current user, and can also be supplied through environment variables (those take precedence).
    /// </summary>
    public sealed class AiAssistantSettings
    {
        // Paid (OpenAI-compatible, Freebuff by default)
        public const string DefaultPaidBaseUrl = "https://freebuff.com/api/v1/paid";
        public const string DefaultPaidModel = "deepseek-v4-flash";

        // Free (Google AI Studio / Gemini, OpenAI-compatible endpoint)
        public const string DefaultFreeBaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai/";
        public const string DefaultFreeModel = "gemini-2.0-flash";

        /// <summary>Active provider: "internal", "free" or "paid".</summary>
        public string PreferredProvider { get; set; } = "internal";

        // Paid provider fields
        public string BaseUrl { get; set; } = DefaultPaidBaseUrl;
        public string Model { get; set; } = DefaultPaidModel;
        /// <summary>DPAPI (CurrentUser) protected base64 blob. Empty when no key is stored.</summary>
        public string EncryptedApiKey { get; set; } = "";

        // Free (Google) provider fields
        public string FreeBaseUrl { get; set; } = DefaultFreeBaseUrl;
        public string FreeModel { get; set; } = DefaultFreeModel;
        public string FreeEncryptedApiKey { get; set; } = "";
    }

    /// <summary>Loads, saves and resolves AI assistant settings.</summary>
    public static class AiAssistantSettingsStore
    {
        private static readonly object Sync = new();
        private static AiAssistantSettings? _cached;

        public static string SettingsDirectory =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "BSLabTool");

        public static string SettingsFile => Path.Combine(SettingsDirectory, "ai_assistant_settings.json");

        public static string NormalizeProvider(string? provider)
        {
            string p = (provider ?? "").Trim().ToLowerInvariant();
            return p switch
            {
                "free" => "free",
                "paid" => "paid",
                _ => "internal"
            };
        }

        public static AiAssistantSettings Load()
        {
            lock (Sync)
            {
                if (_cached != null)
                    return _cached;

                var settings = new AiAssistantSettings();

                try
                {
                    if (File.Exists(SettingsFile))
                    {
                        var loaded = JsonSerializer.Deserialize<AiAssistantSettings>(File.ReadAllText(SettingsFile));
                        if (loaded != null)
                        {
                            if (!string.IsNullOrWhiteSpace(loaded.PreferredProvider))
                                settings.PreferredProvider = loaded.PreferredProvider;
                            if (!string.IsNullOrWhiteSpace(loaded.BaseUrl))
                                settings.BaseUrl = loaded.BaseUrl.Trim();
                            if (!string.IsNullOrWhiteSpace(loaded.Model))
                                settings.Model = loaded.Model.Trim();
                            settings.EncryptedApiKey = loaded.EncryptedApiKey ?? "";
                            if (!string.IsNullOrWhiteSpace(loaded.FreeBaseUrl))
                                settings.FreeBaseUrl = loaded.FreeBaseUrl.Trim();
                            if (!string.IsNullOrWhiteSpace(loaded.FreeModel))
                                settings.FreeModel = loaded.FreeModel.Trim();
                            settings.FreeEncryptedApiKey = loaded.FreeEncryptedApiKey ?? "";
                        }
                    }
                }
                catch
                {
                    // Corrupt or unreadable settings fall back to defaults.
                }

                // Infer provider for legacy files that have no PreferredProvider.
                if (string.IsNullOrWhiteSpace(settings.PreferredProvider))
                {
                    settings.PreferredProvider = string.IsNullOrWhiteSpace(settings.EncryptedApiKey)
                        ? "internal"
                        : "paid";
                }
                settings.PreferredProvider = NormalizeProvider(settings.PreferredProvider);

                // If a preferred online provider has no key but the other does, keep preferred as-is (user choice).

                _cached = settings;
                return settings;
            }
        }

        /// <summary>Pure resolver: given settings + env keys, returns the active (baseUrl, model, apiKey).</summary>
        public static (string BaseUrl, string Model, string ApiKey) ResolveActive(
            AiAssistantSettings settings, string envPaidKey, string envFreeKey)
        {
            string provider = NormalizeProvider(settings.PreferredProvider);

            if (provider == "free")
            {
                string baseUrl = string.IsNullOrWhiteSpace(settings.FreeBaseUrl)
                    ? AiAssistantSettings.DefaultFreeBaseUrl
                    : settings.FreeBaseUrl.Trim();
                string model = string.IsNullOrWhiteSpace(settings.FreeModel)
                    ? AiAssistantSettings.DefaultFreeModel
                    : settings.FreeModel.Trim();
                string key = !string.IsNullOrWhiteSpace(envFreeKey)
                    ? envFreeKey.Trim()
                    : UnprotectSafe(settings.FreeEncryptedApiKey);
                return (baseUrl, model, key);
            }

            if (provider == "paid")
            {
                string baseUrl = string.IsNullOrWhiteSpace(settings.BaseUrl)
                    ? AiAssistantSettings.DefaultPaidBaseUrl
                    : settings.BaseUrl.Trim();
                string model = string.IsNullOrWhiteSpace(settings.Model)
                    ? AiAssistantSettings.DefaultPaidModel
                    : settings.Model.Trim();
                string key = !string.IsNullOrWhiteSpace(envPaidKey)
                    ? envPaidKey.Trim()
                    : UnprotectSafe(settings.EncryptedApiKey);
                return (baseUrl, model, key);
            }

            return ("", "", "");
        }

        public static string EnvPaidKey() =>
            (Environment.GetEnvironmentVariable("BSLAB_AI_API_KEY")
             ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY")
             ?? "").Trim();

        public static string EnvFreeKey() =>
            (Environment.GetEnvironmentVariable("BSLAB_FREE_AI_API_KEY")
             ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY")
             ?? Environment.GetEnvironmentVariable("GOOGLE_AI_API_KEY")
             ?? "").Trim();

        public static string ResolveBaseUrl() =>
            ResolveActive(Load(), EnvPaidKey(), EnvFreeKey()).BaseUrl;

        public static string ResolveModel() =>
            ResolveActive(Load(), EnvPaidKey(), EnvFreeKey()).Model;

        /// <summary>
        /// Returns the effective API key for the active provider: environment variable first, then DPAPI.
        /// </summary>
        public static string ResolveApiKey() =>
            ResolveActive(Load(), EnvPaidKey(), EnvFreeKey()).ApiKey;

        public static bool ApiKeyFromEnvironment()
        {
            string provider = NormalizeProvider(Load().PreferredProvider);
            if (provider == "free")
                return !string.IsNullOrWhiteSpace(EnvFreeKey());
            if (provider == "paid")
                return !string.IsNullOrWhiteSpace(EnvPaidKey());
            return false;
        }

        public static string PreferredProviderValue() => NormalizeProvider(Load().PreferredProvider);

        public static void SetPreferredProvider(string provider)
        {
            lock (Sync)
            {
                var settings = Load();
                settings.PreferredProvider = NormalizeProvider(provider);
                Persist(settings);
                _cached = settings;
            }
        }

        public static void SavePaid(string baseUrl, string model, string? apiKey)
        {
            SaveProvider("paid", baseUrl, model, apiKey, free: false);
        }

        public static void SaveFree(string baseUrl, string model, string? apiKey)
        {
            SaveProvider("free", baseUrl, model, apiKey, free: true);
        }

        /// <summary>Backwards-compatible paid save.</summary>
        public static void Save(string baseUrl, string model, string? apiKey)
        {
            SavePaid(baseUrl, model, apiKey);
        }

        private static void SaveProvider(string provider, string baseUrl, string model, string? apiKey, bool free)
        {
            lock (Sync)
            {
                var settings = Load();
                settings.PreferredProvider = provider;

                if (free)
                {
                    settings.FreeBaseUrl = string.IsNullOrWhiteSpace(baseUrl)
                        ? AiAssistantSettings.DefaultFreeBaseUrl
                        : baseUrl.Trim();
                    settings.FreeModel = string.IsNullOrWhiteSpace(model)
                        ? AiAssistantSettings.DefaultFreeModel
                        : model.Trim();

                    if (apiKey != null)
                    {
                        settings.FreeEncryptedApiKey = "";
                        if (!string.IsNullOrWhiteSpace(apiKey))
                            settings.FreeEncryptedApiKey = Protect(apiKey.Trim());
                    }
                }
                else
                {
                    settings.BaseUrl = string.IsNullOrWhiteSpace(baseUrl)
                        ? AiAssistantSettings.DefaultPaidBaseUrl
                        : baseUrl.Trim();
                    settings.Model = string.IsNullOrWhiteSpace(model)
                        ? AiAssistantSettings.DefaultPaidModel
                        : model.Trim();

                    if (apiKey != null)
                    {
                        settings.EncryptedApiKey = "";
                        if (!string.IsNullOrWhiteSpace(apiKey))
                            settings.EncryptedApiKey = Protect(apiKey.Trim());
                    }
                }

                Persist(settings);
                _cached = settings;
            }
        }

        public static void ClearPaidKey()
        {
            lock (Sync)
            {
                var settings = Load();
                settings.EncryptedApiKey = "";
                Persist(settings);
                _cached = settings;
            }
        }

        public static void ClearFreeKey()
        {
            lock (Sync)
            {
                var settings = Load();
                settings.FreeEncryptedApiKey = "";
                Persist(settings);
                _cached = settings;
            }
        }

        public static void ClearApiKey()
        {
            if (NormalizeProvider(Load().PreferredProvider) == "free")
                ClearFreeKey();
            else
                ClearPaidKey();
        }

        private static void Persist(AiAssistantSettings settings)
        {
            Directory.CreateDirectory(SettingsDirectory);
            File.WriteAllText(
                SettingsFile,
                JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        }

        private static string UnprotectSafe(string base64Blob)
        {
            if (string.IsNullOrWhiteSpace(base64Blob))
                return "";

            try
            {
                byte[] plainBytes = ProtectedData.Unprotect(
                    Convert.FromBase64String(base64Blob),
                    null,
                    DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plainBytes);
            }
            catch
            {
                return "";
            }
        }

        private static string Protect(string plainText)
        {
            byte[] protectedBytes = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(plainText),
                null,
                DataProtectionScope.CurrentUser);

            return Convert.ToBase64String(protectedBytes);
        }
    }
}