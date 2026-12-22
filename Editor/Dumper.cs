using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dragonstone;
using UnityEditor;
using UnityEngine;

namespace DivineDragon
{
    public static class Dumper
    {
        public static bool Initialized { get; private set; }

        /// <summary>Where the game's catalog is extracted to, as JSON.</summary>
        public const string CatalogPath = "Assets/Share/AddressableAssetsData/TempCatalogFolder/catalog.json";

        /// <summary>Extracts the game's catalog as JSON if it is missing, then loads it.</summary>
        public static bool Initialize()
        {
            if (!File.Exists(CatalogPath))
            {
                Initialized = false;
                if (!ExtractAssetAtPath(EngageAddressableSettings.GameCatalogLocation))
                {
                    Debug.LogError("Couldn't extract catalog.json");
                    return false;
                }
            }

            if (!Initialized && !CBT.LoadCatalogContent(CatalogPath)) return false;
            Initialized = true;
            return true;
        }

        /// <summary>
        /// Extracts bundles and their catalog dependencies without blocking the editor.
        /// </summary>
        /// <param name="paths">Paths to the bundles relative to the game's BuildPath directory</param>
        /// <returns>The request, or null if the extraction could not be queued</returns>
        public static ExtractionRequest ExtractAssetsInBackground(string[] paths)
        {
            if (paths.Length <= 0)
            {
                Debug.LogWarning("ExtractAssets: no bundle found in directory and subdirectories");
                return null;
            }

            if (!Initialize())
            {
                Debug.LogError("ExtractAssets: Dumper failed to initialize. See earlier errors.");
                return null;
            }

            TmpEssentials.Ensure();
            var builder = new AssetRipperRequestBuilder();
            foreach (string dependency in paths
                .SelectMany(bundle => CBT.GetDependenciesForAsset(CBT.PathToInternalId(bundle.Replace("\\", "/"))))
                .Distinct())
                builder.AddFile(dependency);
            return builder.ExportInBackground("dumper");
        }

        /// <summary>
        /// Extracts the bundles holding these catalog addresses, with their dependencies, without blocking the editor.
        /// </summary>
        /// <param name="addresses">Addresses in the game's catalog, like "Unit/Model/uBody/..."</param>
        /// <param name="label">Short name for the progress bar and the export folder</param>
        /// <param name="keepOnlyReferenced">Copy only what the addresses reference, not everything in their bundles</param>
        /// <returns>The request, or null if there was nothing to extract</returns>
        public static ExtractionRequest ExtractAddressesInBackground(IEnumerable<string> addresses, string label, bool keepOnlyReferenced = false)
        {
            List<string> list = addresses?.Where(a => !string.IsNullOrEmpty(a)).Distinct(StringComparer.Ordinal).ToList() ?? new List<string>();
            TmpEssentials.Ensure();
            if (list.Count == 0)
            {
                Debug.LogWarning("[Dumper] Nothing to extract for " + label + ".");
                return null;
            }
            if (!Initialize())
            {
                Debug.LogError("[Dumper] Failed to initialize. See earlier errors.");
                return null;
            }

            List<string> bundles;
            try
            {
                EditorUtility.DisplayProgressBar("Divine Dumper", "Resolving bundles for " + label, 0f);
                bundles = list.SelectMany(CBT.GetDependenciesForAsset).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            if (bundles.Count == 0)
            {
                Debug.LogError("[Dumper] No bundle found for " + label + ".");
                return null;
            }

            Debug.Log($"[Dumper] Extracting {label}: {list.Count} addresses from {bundles.Count} bundles.");
            var request = new AssetRipperRequestBuilder();
            foreach (string bundle in bundles)
                request.AddFile(bundle);
            // Dependency bundles hold much more than these addresses use.
            List<string> roots = keepOnlyReferenced ? list.Select(CBT.GetAssetPathForAddress).ToList() : null;
            if (roots != null && roots.All(r => r != null))
                request.KeepOnlyReferencedFrom(roots);
            return request.ExportInBackground(label);
        }

        /// <summary>Catalog addresses whose not-yet-extracted assets are missing from the project.</summary>
        public static List<string> NotExtracted(IEnumerable<string> addresses) =>
            addresses.Where(a => GameCatalogLocator.GetProjectPath(a) == null).ToList();

        internal static string[] ReplacementPaths(IEnumerable<string> addresses, bool includePrefabFolders)
        {
            var paths = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string path in addresses.Select(GameCatalogLocator.GetProjectPath).Where(p => p != null))
            {
                int prefabs = includePrefabFolders ? path.IndexOf("/Prefabs/", StringComparison.Ordinal) : -1;
                paths.Add(prefabs > 0 ? path.Substring(0, prefabs) : path);
            }
            return paths.ToArray();
        }

        /// <summary>Moves the existing assets to the Recycle Bin before extracting them again.</summary>
        /// <param name="includePrefabFolders">Replace a prefab's whole asset family. Disable for shared folders.</param>
        public static ExtractionRequest Reextract(IEnumerable<string> addresses, string label, bool confirm = false,
            bool keepOnlyReferenced = false, bool includePrefabFolders = true)
        {
            List<string> list = addresses.ToList();
            var paths = ReplacementPaths(list, includePrefabFolders);
            if (paths.Length == 0)
            {
                Debug.Log("[Dumper] Nothing extracted to replace for " + label + ".");
                return null;
            }
            if (confirm)
            {
                string message = includePrefabFolders
                    ? "These assets or folders go to the Recycle Bin and are extracted again:\n\n" + string.Join("\n", paths)
                    : $"Move {paths.Length} extracted files to the Recycle Bin and extract them again? Local edits to those files will be lost.";
                if (!EditorUtility.DisplayDialog("Re-extract " + label, message, "Re-extract", "Cancel")) return null;
            }
            if (!includePrefabFolders && (!Initialize() || list.Any(address =>
                {
                    var sources = CBT.GetDependenciesForAsset(address).ToList();
                    return sources.Count == 0 || sources.Any(path => !File.Exists(path));
                })))
            {
                Debug.LogError("[Dumper] Check the game data path. Source bundles are missing. No files were moved.");
                return null;
            }

            var failed = new List<string>();
            AssetDatabase.MoveAssetsToTrash(paths, failed);
            foreach (string path in failed)
                Debug.LogWarning("[Dumper] Could not move " + path + " to the Recycle Bin.");
            Debug.Log("[Dumper] Re-extracting " + paths.Length + " paths for " + label + ": " + string.Join(", ", paths));
            return ExtractAddressesInBackground(list, label, keepOnlyReferenced);
        }

        /// <summary>Scene addresses in the game catalog under a project folder, like "Assets/Share/Scenes/Map/", sorted.</summary>
        public static List<string> CatalogScenes(string folder) => CBT.AssetPaths
            .Where(p => p.Key.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && p.Key.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Value).Distinct().OrderBy(a => a, StringComparer.Ordinal).ToList();

        /// <summary>Whether a scene address is extracted to the project.</summary>
        public static bool IsSceneExtracted(string address)
        {
            string path = CBT.GetAssetPathForAddress(address);
            return path != null && File.Exists(path);
        }

        /// <summary>Extracts a scene with only what it references. Its request only succeeds if the scene file was exported.</summary>
        /// <returns>The request, or null if the catalog has no such scene or nothing could be queued</returns>
        public static ExtractionRequest ExtractSceneInBackground(string address)
        {
            if (!Initialize() || CBT.ResolveAddress(address) == null)
            {
                Debug.LogError("[Dumper] The game catalog has no scene " + address);
                return null;
            }
            ExtractionRequest request = ExtractAddressesInBackground(new[] { address }, "scene_" + address, keepOnlyReferenced: true);
            if (request != null)
                request.Completed += r =>
                {
                    if (r.Succeeded && !IsSceneExtracted(address))
                        Debug.LogError("[Dumper] AssetRipper ran but " + CBT.GetAssetPathForAddress(address) + " was not exported.");
                };
            return request;
        }

        /// <summary>
        /// Extracts an arbitrary bundle file without resolving its dependencies (e.g. bundles from mods).
        /// </summary>
        /// <param name="path">Absolute path to the bundle to extract</param>
        /// <returns>Returns true if the operation succeeded</returns>
        public static bool ExtractAssetAtPath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                Debug.LogError("ExtractAssetAtPath: path is null or empty");
                return false;
            }

            if (Path.GetExtension(path) == ".bundle" && File.Exists(path)) return Rip.ExtractAssets(path, InputMode.File);

            Debug.LogError($"Asset path does not exist or has invalid extension: {path}");
            return false;
        }
    }
}
