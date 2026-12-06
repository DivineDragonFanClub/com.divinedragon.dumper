using UnityEditor;
using UnityEngine;

namespace DivineDragon.GUI.Settings
{
    public class DivineRipperSettingsProvider
    {
        public const string DivineRipperSettingsPath = "Project/Divine Dragon/Divine Ripper Settings";

        /// <summary>Path to AssetRipper's executable</summary>
        public const string AssetRipperPathKey = "DivineRipper_AssetRipperPath";

        /// <summary>Keeps AssetRipper's exports and enables the sync developer tooling</summary>
        public const string SyncDevModeKey = "DivineRipper_SyncDevMode";
        public static bool IsSyncDevModeEnabled => EditorPrefs.GetBool(SyncDevModeKey, false);

        /// <summary>Newly extracted textures import without compression</summary>
        public const string FastTextureImportKey = "DivineRipper_FastTextureImport";
        public static bool IsFastTextureImportEnabled => EditorPrefs.GetBool(FastTextureImportKey, true);

        /// <summary>Scans each merge for references to missing assets (diagnostic only)</summary>
        public const string ScanOrphanReferencesKey = "DivineRipper_ScanOrphanReferences";
        public static bool IsScanOrphanReferencesEnabled => EditorPrefs.GetBool(ScanOrphanReferencesKey, false);

        /// <summary>Newly extracted textures import without mipmaps</summary>
        public const string NoMipmapsKey = "DivineRipper_NoMipmaps";
        public static bool IsNoMipmapsEnabled => EditorPrefs.GetBool(NoMipmapsKey, false);

        [SettingsProvider]
        public static SettingsProvider CreateDivineRipperSettingsProvider() => new SettingsProvider(DivineRipperSettingsPath, SettingsScope.Project)
        {
            label = "Divine Ripper",
            guiHandler = _ =>
            {
                EditorGUI.BeginChangeCheck();
                EditorGUILayout.BeginHorizontal();
                string assetRipperPath = EditorGUILayout.TextField("AssetRipper Path", EditorPrefs.GetString(AssetRipperPathKey, ""));
                if (GUILayout.Button("Browse...", GUILayout.MaxWidth(80)))
                {
                    string selectedPath = EditorUtility.OpenFilePanelWithFilters("Select AssetRipper Executable", assetRipperPath, new string[] { });
                    if (!string.IsNullOrEmpty(selectedPath))
                        assetRipperPath = selectedPath;
                }
                EditorGUILayout.EndHorizontal();

                bool syncDevModeEnabled = EditorGUILayout.Toggle("Sync Dev Mode", IsSyncDevModeEnabled);
                bool fastTextureImport = EditorGUILayout.Toggle(new GUIContent("Uncompressed Textures",
                    "Set newly extracted textures to import without compression (much faster to import, more memory). Extracted game assets are never built into a mod."),
                    IsFastTextureImportEnabled);
                bool scanOrphans = EditorGUILayout.Toggle(new GUIContent("Report Orphan References",
                    "After each merge, look for references to assets that exist in neither project and list them in the sync report. Slower; for diagnosing broken references."),
                    IsScanOrphanReferencesEnabled);
                bool noMipmaps = EditorGUILayout.Toggle(new GUIContent("No Mipmaps",
                    "Import newly extracted textures without mipmaps. Faster to import and less memory, but distant surfaces may shimmer in the viewers."),
                    IsNoMipmapsEnabled);

                if (EditorGUI.EndChangeCheck())
                {
                    EditorPrefs.SetString(AssetRipperPathKey, assetRipperPath);
                    EditorPrefs.SetBool(SyncDevModeKey, syncDevModeEnabled);
                    EditorPrefs.SetBool(FastTextureImportKey, fastTextureImport);
                    EditorPrefs.SetBool(ScanOrphanReferencesKey, scanOrphans);
                    EditorPrefs.SetBool(NoMipmapsKey, noMipmaps);
                }
            },
        };
    }
}
