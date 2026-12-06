using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dragonstone;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace DivineDragon
{
    public static class CBT
    {
        public static bool Initialized { get; private set; }

        // Lowercased address to the address as the catalog spells it.
        private static Dictionary<string, string> InternalIdCache;
        // Lowercased address to the asset type the catalog records for it ("GameObject", "Texture2D", ...).
        private static Dictionary<string, string> TypesByAddress;
        // Project path the game built each asset from (Assets/Share/...) to its address, and back.
        private static Dictionary<string, string> AddressesByAssetPath;
        private static Dictionary<string, string> AssetPathsByAddress;

        /// <summary>Loads Fire Emblem Engage's catalog to fetch file information and dependencies.</summary>
        /// <param name="catalogPath">Path to the game's catalog file, extracted as a JSON</param>
        /// <returns>Returns true if the catalog loaded successfully</returns>
        public static bool LoadCatalogContent(string catalogPath)
        {
            if (Initialized) return true;
            if (string.IsNullOrEmpty(catalogPath))
            {
                Debug.LogError("catalogPath is not set");
                return false;
            }

            Debug.Log("Starting catalog loading");
            var handle = Addressables.LoadContentCatalogAsync(catalogPath, false);
            handle.WaitForCompletion(); // Editor support for async is lacking, so work sync.

            bool succeeded = handle.Status == AsyncOperationStatus.Succeeded;
            IResourceLocator locator = succeeded ? handle.Result : null;
            if (succeeded) Debug.Log("Successfully loaded Engage's catalog.json ");
            if (locator != null)
            {
                InternalIdCache = locator.Keys.OfType<string>()
                    .Where(s => !s.StartsWith("fe_assets_") && !(Guid.TryParseExact(s, "D", out _) && !Path.HasExtension(s)))
                    .ToDictionary(x => x.ToLower(), x => x);
                BuildTypesByAddress(locator);
            }
            Addressables.Release(handle);

            if (locator == null)
            {
                Debug.LogError(succeeded
                    ? "LoadContentCatalogAsync succeeded but returned a null locator"
                    : "Could not load catalog.json file from Fire Emblem Engage");
                return false;
            }
            Initialized = true;
            return true;
        }

        // Physical path of a bundle in the dump to its (not lowercased) address.
        private static string BundleKey(string path)
        {
            string build = EngageAddressableSettings.GameBuildPath;
            return Path.ChangeExtension(path.Replace("\\", "/").Replace(build + "/fe_assets_", "").Replace(build + "/fe_scenes_", ""), null);
        }

        /// <summary>Transforms a physical path in the dump into an InternalId as best as possible.</summary>
        /// <returns>Returns the path as an InternalId or an empty string if it failed</returns>
        public static string PathToInternalId(string path)
        {
            if (InternalIdCache == null)
            {
                Debug.LogError("CBT.PathToInternalId called before catalog was loaded. Call CBT.LoadCatalogContent first.");
                return string.Empty;
            }

            string processed = BundleKey(path);
            Debug.Log(processed);
            if (InternalIdCache.TryGetValue(processed, out string internalId))
            {
                Debug.Log($"Found matching InternalId: {internalId}");
                return internalId;
            }
            Debug.LogError($"Could not find matching InternalId: {processed}");
            return string.Empty;
        }

        // Each FE Engage bundle holds one addressable asset, so a bundle can be tagged with the type
        // the catalog records for its address (the same address PathToInternalId resolves).
        private static void BuildTypesByAddress(IResourceLocator locator)
        {
            TypesByAddress = new Dictionary<string, string>();
            AddressesByAssetPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            AssetPathsByAddress = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!(locator is ResourceLocationMap map)) return;

            foreach (var entry in map.Locations)
            {
                if (!(entry.Key is string key)) continue;
                // Skip the bundle wrapper entries, we only want the real asset type.
                IResourceLocation location = entry.Value.FirstOrDefault(l => l.ResourceType != null && l.ResourceType != typeof(IAssetBundleResource));
                if (location == null) continue;

                TypesByAddress[key.ToLower()] = location.ResourceType.Name;
                if (location.InternalId.StartsWith("Assets/", StringComparison.Ordinal))
                {
                    if (!AddressesByAssetPath.ContainsKey(location.InternalId))
                        AddressesByAssetPath[location.InternalId] = key;
                    if (!key.StartsWith("fe_assets_", StringComparison.Ordinal))
                        AssetPathsByAddress[key] = location.InternalId;
                }
            }

            WriteLocatorCache();
        }

        /// <summary>Saves the address to project path map that <see cref="GameCatalogLocator"/> reads in Play mode.</summary>
        internal static void WriteLocatorCache()
        {
            if (AssetPathsByAddress != null) GameCatalogLocator.WriteCache(AssetPathsByAddress);
        }

        private static string Lookup(Dictionary<string, string> map, string key) =>
            map != null && !string.IsNullOrEmpty(key) && map.TryGetValue(key, out string value) ? value : null;

        /// <summary>The asset type (e.g. "GameObject") the game catalog records for a bundle on disk, or null if unknown or not loaded.</summary>
        public static string GetTypeForBundlePath(string path) =>
            string.IsNullOrEmpty(path) ? null : Lookup(TypesByAddress, BundleKey(path).ToLower());

        /// <summary>Every address in the game's catalog (empty until the catalog is loaded).</summary>
        public static IEnumerable<string> Addresses => InternalIdCache?.Values ?? Enumerable.Empty<string>();

        /// <summary>
        /// Looks up an address in the game's catalog ignoring case; returns it as the catalog spells it, or null.
        /// </summary>
        public static string ResolveAddress(string address) => Lookup(InternalIdCache, address?.ToLower());

        /// <summary>
        /// Project path the game built an address from (case ignored), or null if not listed.
        /// </summary>
        public static string GetAssetPathForAddress(string address) =>
            string.IsNullOrEmpty(address) ? null : Lookup(AssetPathsByAddress, ResolveAddress(address) ?? address);

        /// <summary>
        /// Address the game gives to the asset built from a project path, or null if not listed.
        /// </summary>
        public static string GetAddressForAssetPath(string assetPath) => Lookup(AddressesByAssetPath, assetPath);

        /// <summary>Every (project path, address) pair the game's catalog lists (empty until the catalog is loaded).</summary>
        public static IEnumerable<KeyValuePair<string, string>> AssetPaths =>
            AddressesByAssetPath ?? Enumerable.Empty<KeyValuePair<string, string>>();

        /// <summary>Absolute paths to the bundles an address depends on, per the game's catalog.</summary>
        public static IEnumerable<string> GetDependenciesForAsset(string key)
        {
            if (!Initialized)
            {
                Debug.LogError("CBT library is not initialized");
                return new List<string>();
            }

            var handle = Addressables.LoadResourceLocationsAsync(key);
            handle.WaitForCompletion();
            if (handle.Status != AsyncOperationStatus.Succeeded)
            {
                Debug.Log("Fail");
                return new List<string>();
            }

            // A key can have several locations, each with part of the bundle deps; union them.
            return handle.Result.Where(loc => loc.Dependencies != null)
                .SelectMany(loc => loc.Dependencies)
                .Select(dep => RemapToGameBuildPath(dep.InternalId))
                .Distinct()
                .ToList();
        }

        // The editor rewrites the catalog's {RuntimePath}/Switch to its own build path and platform; point it back at the dump.
        private static string RemapToGameBuildPath(string internalId)
        {
            string prefix = Addressables.BuildPath + "/" + Path.GetFileName(Addressables.BuildPath);
            if (internalId.StartsWith(prefix))
                return EngageAddressableSettings.GameBuildPath + internalId.Substring(prefix.Length);
            return internalId.Replace(Addressables.BuildPath, EngageAddressableSettings.GameRuntimePath);
        }
    }
}
