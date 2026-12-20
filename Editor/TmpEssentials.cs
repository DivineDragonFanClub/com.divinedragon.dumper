using TMPro;
using UnityEditor;

namespace DivineDragon
{
    /// <summary>
    /// The game's TextMesh Pro texts need TMP Settings, which a new project only has once the TMP Essential Resources
    /// are imported; without them every extracted text throws each frame. Imported when the dumper loads and before extracting.
    /// </summary>
    [InitializeOnLoad]
    internal static class TmpEssentials
    {
        static TmpEssentials()
        {
            EditorApplication.delayCall += Ensure;
            // Packages can't be imported in Play mode.
            EditorApplication.playModeStateChanged += state => { if (state == PlayModeStateChange.ExitingEditMode) Ensure(); };
        }

        public static void Ensure()
        {
            if (EditorApplication.isPlaying || AssetDatabase.FindAssets("t:" + nameof(TMP_Settings)).Length > 0)
                return;
            UnityEngine.Debug.Log("[Dumper] Importing the TextMesh Pro Essential Resources, which the game's texts need.");
            TMP_PackageResourceImporter.ImportResources(true, false, false);
            AssetDatabase.Refresh();
        }
    }
}
