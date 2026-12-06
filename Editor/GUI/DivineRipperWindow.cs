using UnityEditor;

namespace DivineDragon
{
    public class DivineRipperWindow
    {
        internal const string LastExportPathKey = "DivineDragon.DivineRipper.LastExportPath";
        internal const string PreviousExportPathKey = "DivineDragon.DivineRipper.PreviousExportPath";

        public static string GetLastExportPath() => EditorPrefs.GetString(LastExportPathKey, string.Empty);

        public static string GetPreviousExportPath() => EditorPrefs.GetString(PreviousExportPathKey, string.Empty);

        [MenuItem("Divine Dragon/Dumper/Settings", false, 1402)]
        public static void ShowDivineRipperSettings() => SettingsService.OpenProjectSettings("Project/Divine Dragon/Divine Ripper Settings");
    }
}
