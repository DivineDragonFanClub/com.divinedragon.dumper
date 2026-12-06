using System.IO;
using System.Linq;
using Dragonstone;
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
