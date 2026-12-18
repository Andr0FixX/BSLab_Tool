using System;

namespace BSLabTool.UI.Services
{
    public static class LoaderSelectionMode
    {
        public const string Auto = "Auto";
        public const string Manual = "Manual";

        private static string _current = Auto;

        public static string Current
        {
            get => _current;
            set => _current = Normalize(value);
        }

        public static bool IsManual => string.Equals(_current, Manual, StringComparison.OrdinalIgnoreCase);

        public static string Normalize(string? mode)
        {
            return string.Equals(mode, Manual, StringComparison.OrdinalIgnoreCase) ? Manual : Auto;
        }
    }

    public static class LoaderSelectionModeStore
    {
        public static string Load() => LoaderSelectionMode.Current;

        public static void Save(string? mode)
        {
            LoaderSelectionMode.Current = LoaderSelectionMode.Normalize(mode);
        }

        public static string Current
        {
            get => LoaderSelectionMode.Current;
            set => LoaderSelectionMode.Current = value;
        }
    }

    public static class Settings
    {
        public static string LoaderSelectionMode
        {
            get => LoaderSelectionModeStore.Current;
            set => LoaderSelectionModeStore.Current = value;
        }
    }
}