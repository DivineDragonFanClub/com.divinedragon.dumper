using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace DivineDragon.Editor
{
    /// <summary>
    /// Menu commands that allow manually running the uHead fixer on demand.
    /// </summary>
    public static class UHeadFixerMenu
    {
        [MenuItem("Divine Dragon/Dumper/Utilities/uHead/Fix All Prefabs", false, 1601)]
        public static void FixAllUHeadPrefabs()
        {
            if (!EditorUtility.DisplayDialog(
                    "Fix All uHead Prefabs",
                    "The Dumper automatically fixes uHead prefabs on import.\n\n" +
                    "If you are running this, it likely means you have existing uHead prefabs in your project that were imported before the fixer was added.\n\n" +
                    "This will process every uHead prefab in the project and refresh their facial animation setup.\n\n" +
                    "Continue?",
                    "Yes", "Cancel"))
                return;

            Debug.Log("[UHeadFixer] Starting batch refresh for all uHead prefabs...");
            List<string> uHeadPrefabs = AssetDatabase.FindAssets("t:Prefab")
                .Select(guid => AssetDatabase.GUIDToAssetPath(guid))
                .Where(UHeadFixer.IsUHeadPrefab)
                .ToList();
            if (uHeadPrefabs.Count == 0)
            {
                EditorUtility.DisplayDialog("No uHead Prefabs Found", "No uHead prefabs were found in the project.", "OK");
                return;
            }

            Debug.Log($"[UHeadFixer] Found {uHeadPrefabs.Count} uHead prefabs to process");
            Process(uHeadPrefabs, "Batch Fix Complete", true);
        }

        [MenuItem("Divine Dragon/Dumper/Utilities/uHead/Fix Selected Prefabs", false, 1602)]
        public static void FixSelectedUHeadPrefabs()
        {
            if (Selection.gameObjects.Length == 0)
            {
                EditorUtility.DisplayDialog("No Selection", "Please select one or more uHead prefabs in the Project window.", "OK");
                return;
            }
            List<string> prefabPaths = SelectedPrefabPaths().ToList();
            if (prefabPaths.Count == 0)
            {
                EditorUtility.DisplayDialog("No uHead Prefabs Selected", "Please select uHead prefab files (not instances in the scene).", "OK");
                return;
            }

            Debug.Log($"[UHeadFixer] Processing {prefabPaths.Count} selected prefab(s)...");
            Process(prefabPaths, "Selected Fix Complete", false);
        }

        [MenuItem("Divine Dragon/Dumper/Utilities/uHead/Fix Selected Prefabs", true)]
        private static bool ValidateFixSelected() => SelectedPrefabPaths().Any();

        private static IEnumerable<string> SelectedPrefabPaths() =>
            Selection.gameObjects.Select(obj => AssetDatabase.GetAssetPath(obj)).Where(UHeadFixer.IsUHeadPrefab);

        private static void Process(List<string> prefabPaths, string doneTitle, bool batch)
        {
            int successCount = 0;
            int failCount = 0;
            for (int i = 0; i < prefabPaths.Count; i++)
            {
                string prefabPath = prefabPaths[i];
                if (batch && EditorUtility.DisplayCancelableProgressBar("Processing uHead Prefabs",
                        $"Processing: {Path.GetFileName(prefabPath)} ({i + 1}/{prefabPaths.Count})", (float)(i + 1) / prefabPaths.Count))
                {
                    Debug.Log("[UHeadFixer] Batch refresh cancelled by user");
                    break;
                }
                try
                {
                    UHeadFixer.ProcessUHeadPrefab(prefabPath);
                    successCount++;
                }
                catch (Exception e)
                {
                    Debug.LogError($"[UHeadFixer] Failed to process {prefabPath}: {e.Message}");
                    failCount++;
                }
            }
            if (batch)
                EditorUtility.ClearProgressBar();

            EditorUtility.DisplayDialog(doneTitle, $"Processing complete!\n\nSuccessful: {successCount}\nFailed: {failCount}\nTotal: {prefabPaths.Count}", "OK");
            if (batch)
                Debug.Log($"[UHeadFixer] Batch refresh complete. Success: {successCount}, Failed: {failCount}");
        }
    }
}
