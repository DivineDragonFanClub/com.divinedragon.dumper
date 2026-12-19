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
