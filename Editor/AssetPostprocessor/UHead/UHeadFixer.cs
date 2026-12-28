using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace DivineDragon.Editor
{
    /// <summary>
    /// Automatically fixes uHead prefabs on import (lip sync clips, masks, etc.).
    /// Follows the process described at: https://github.com/DivineDragonFanClub/Lythos/wiki/Fixing-Lip-Sync-Animations-for-uHeads
    /// </summary>
    public class UHeadFixer : AssetPostprocessor
    {
        private static readonly string[] LipVowels = { "A", "E", "I", "O", "U" };

        private const string MouthMaskPackagePath = "Packages/com.divinedragon.dumper/Editor/AssetPostprocessor/UHead/Masks/MouthMask.mask";
        private const string EyeMaskPackagePath = "Packages/com.divinedragon.dumper/Editor/AssetPostprocessor/UHead/Masks/EyeMask.mask";

        private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            foreach (string assetPath in importedAssets.Where(IsUHeadPrefab))
                ProcessUHeadPrefab(assetPath);
        }

        internal static bool IsUHeadPrefab(string assetPath) =>
            assetPath.EndsWith(".prefab") && assetPath.Contains("uHead/c") && assetPath.Contains("/Prefabs/");

        public static void ProcessUHeadPrefab(string prefabPath)
        {
            Debug.Log($"[UHeadFixer] Processing: {prefabPath}");

            // e.g. c153, c400c, c801s
            string characterId = ExtractCharacterId(prefabPath);
            if (string.IsNullOrEmpty(characterId))
            {
                Debug.LogWarning($"[UHeadFixer] Could not extract character ID from: {prefabPath}");
                return;
            }
            Debug.Log($"[UHeadFixer] Character ID: {characterId}");

            string resourcesDir = Path.Combine(Path.GetDirectoryName(prefabPath), Path.GetFileNameWithoutExtension(prefabPath) + "_Resources");
            if (!AssetDatabase.IsValidFolder(resourcesDir))
            {
                Debug.LogWarning($"[UHeadFixer] Resources folder not found: {resourcesDir}");
                return;
            }

            bool animationsFixed = FixLipAnimations(resourcesDir, characterId);
            bool controllerFixed = FixAnimatorController(resourcesDir, prefabPath);
            if (animationsFixed && controllerFixed)
            {
                Debug.Log($"[UHeadFixer] Successfully processed: {characterId}");
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }
        }

        /// <summary>Sets the Normal clip as the additive reference pose of the lip clips.</summary>
        private static bool FixLipAnimations(string resourcesDir, string characterId)
        {
            string overrideDir = Path.Combine(resourcesDir, "AnimatorOverrideController");
            AnimatorOverrideController overrideController = null;
            if (AssetDatabase.IsValidFolder(overrideDir))
            {
                string path = AssetDatabase.FindAssets("t:AnimatorOverrideController", new[] { overrideDir })
                    .Select(guid => AssetDatabase.GUIDToAssetPath(guid))
                    .FirstOrDefault(p => Path.GetFileName(p).StartsWith("AOC_Facial_"));
                if (path != null)
                {
                    overrideController = AssetDatabase.LoadAssetAtPath<AnimatorOverrideController>(path);
                    Debug.Log($"[UHeadFixer] Found override controller: {path}");
                }
            }
            if (overrideController == null)
            {
                Debug.LogError($"[UHeadFixer] No AnimatorOverrideController found for {characterId}. Cannot fix lip sync.");
                return false;
            }

            var overrides = new List<KeyValuePair<AnimationClip, AnimationClip>>();
            overrideController.GetOverrides(overrides);
            AnimationClip normalClip = null;
            var lipClips = new Dictionary<string, AnimationClip>();
            foreach (var pair in overrides)
            {
                if (pair.Key == null || pair.Value == null)
                    continue;
                string clipName = pair.Key.name;
                if (clipName.Contains("Normal"))
                {
                    normalClip = pair.Value;
                    Debug.Log($"[UHeadFixer] Found Normal animation from override: {pair.Value.name}");
                    continue;
                }
                string vowel = LipVowels.FirstOrDefault(v => clipName.Contains($"Lip{v}"));
                if (vowel != null)
                {
                    lipClips[vowel] = pair.Value;
                    Debug.Log($"[UHeadFixer] Found Lip{vowel} animation from override: {pair.Value.name}");
                }
            }
            if (normalClip == null)
            {
                Debug.LogWarning($"[UHeadFixer] Normal animation not found for {characterId}");
                return false;
            }

            foreach (var kvp in lipClips)
            {
                AnimationUtility.SetAdditiveReferencePose(kvp.Value, normalClip, 0f);
                EditorUtility.SetDirty(kvp.Value);
                Debug.Log($"[UHeadFixer] Fixed lip animation: Lip{kvp.Key} ({kvp.Value.name})");
            }
            if (lipClips.Count > 0)
                Debug.Log($"[UHeadFixer] Fixed {lipClips.Count} lip animations for {characterId}");
            return lipClips.Count > 0;
        }

        /// <summary>Applies the mouth mask to the Lip layers and the eye mask to the Eye Layer of the face controller.</summary>
        private static bool FixAnimatorController(string resourcesDir, string prefabPath)
        {
            // Duplicated filenames can become AC_Face_0.controller. Follow the prefab's
            // reference and keep the original path as a fallback for an unassigned Animator.
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            var animator = prefab != null ? prefab.GetComponentInChildren<Animator>(true) : null;
            var runtime = animator != null ? animator.runtimeAnimatorController : null;
            if (runtime is AnimatorOverrideController facial)
                runtime = facial.runtimeAnimatorController;

            string directory = resourcesDir.Replace('\\', '/') + "/AnimatorController/";
            string controllerPath = runtime != null ? AssetDatabase.GetAssetPath(runtime) : directory + "AC_Face.controller";
            if (!controllerPath.StartsWith(directory, StringComparison.Ordinal))
            {
                Debug.LogWarning($"[UHeadFixer] Skipping controller outside this head: {controllerPath}");
                return false;
            }

            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
            if (controller == null)
            {
                Debug.LogWarning($"[UHeadFixer] Face controller not found: {controllerPath}");
                return false;
            }
            Debug.Log($"[UHeadFixer] Found face controller: {controllerPath}");

            var mouthMask = AssetDatabase.LoadAssetAtPath<AvatarMask>(MouthMaskPackagePath);
            var eyeMask = AssetDatabase.LoadAssetAtPath<AvatarMask>(EyeMaskPackagePath);
            if (mouthMask == null || eyeMask == null)
                return false;

            // A copy: it has to be assigned back to the controller.
            AnimatorControllerLayer[] layers = controller.layers;
            int fixedLayers = LipVowels.Sum(vowel => ApplyMask(layers, $"Lip{vowel}", mouthMask, "mouth")) + ApplyMask(layers, "Eye Layer", eyeMask, "eye");
            if (fixedLayers == 0)
            {
                Debug.LogWarning("[UHeadFixer] No facial layers found in controller");
                return false;
            }
            controller.layers = layers;
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            Debug.Log($"[UHeadFixer] Updated {fixedLayers} facial layers in controller");
            return true;
        }

        private static int ApplyMask(AnimatorControllerLayer[] layers, string layerName, AvatarMask mask, string maskName)
        {
            AnimatorControllerLayer layer = Array.Find(layers, l => l.name == layerName);
            if (layer == null)
                return 0;
            layer.avatarMask = mask;
            Debug.Log($"[UHeadFixer] Applied {maskName} mask to layer: {layerName}");
            return 1;
        }

        /// <summary>The cXXX folder after uHead (e.g. c153, c400c, c801s).</summary>
        private static string ExtractCharacterId(string assetPath)
        {
            string[] parts = assetPath.Split('/');
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (parts[i] == "uHead" && parts[i + 1].StartsWith("c"))
                    return parts[i + 1];
            }
            return null;
        }
    }
}
