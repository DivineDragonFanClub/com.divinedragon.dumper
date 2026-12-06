using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace DivineDragon.Editor
{
    /// <summary>
    /// Menu entry points for running the AnimBoneFixer manually.
    /// </summary>
    public static class AnimBoneFixerMenu
    {
        [MenuItem("Divine Dragon/Dumper/Utilities/Anim Bone Fixer/Fix All Animations", false, 1701)]
        public static void FixAllAnimations()
        {
            const string title = "Fix All Animations";
            if (!EditorUtility.DisplayDialog(
                    title,
                    "The Dumper already automatically fixes animation bone paths on import.\n\n" +
                    "However, if you have existing .anim files that were imported before this feature was added, they will still contain the old unresolved paths (e.g. path_0x12345678).\n\n" +
                    "This will scan every .anim file in the project and rewrite any path_0x… placeholder paths.\n\n" +
                    "Continue?",
                    "Yes", "Cancel"))
                return;

            var paths = AssetDatabase.FindAssets("t:AnimationClip")
                .Select(guid => AssetDatabase.GUIDToAssetPath(guid))
                .Where(path => path.EndsWith(".anim"))
                .ToList();
            if (paths.Count == 0)
            {
                EditorUtility.DisplayDialog("No Animations Found", "No .anim files were found in the project.", "OK");
                return;
            }

            int filesFixed = 0;
            int totalReplaced = 0;
            for (int i = 0; i < paths.Count; i++)
            {
                if (EditorUtility.DisplayCancelableProgressBar(title, $"Processing: {Path.GetFileName(paths[i])} ({i + 1}/{paths.Count})", (float)(i + 1) / paths.Count))
                    break;
                if (AnimBoneFixer.FixAnimationClip(paths[i], out int fixedCount))
                {
                    filesFixed++;
                    totalReplaced += fixedCount;
                }
            }
            EditorUtility.ClearProgressBar();
            if (filesFixed > 0)
                AssetDatabase.SaveAssets();

            string summary = $"Files modified: {filesFixed}/{paths.Count}\nTotal paths replaced: {totalReplaced}\nBone hash map: {BoneHashMap.Count} entries";
            EditorUtility.DisplayDialog(title + " complete", summary, "OK");
            Debug.Log($"[AnimBoneFixer] {title}: {summary.Replace('\n', ' ')}");
        }
    }
}
