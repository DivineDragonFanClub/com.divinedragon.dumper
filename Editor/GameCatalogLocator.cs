using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.AddressableAssets.ResourceLocators;

namespace DivineDragon
{
    /// <summary>Lets Play mode load extracted game assets by address, straight from the AssetDatabase.</summary>
    public class GameCatalogLocator : IResourceLocator
    {
        public const string CachePath = "Library/DivineDragon/GameCatalogAssetPaths.txt";

        private static Dictionary<string, string> s_PathsByAddress;
        private readonly HashSet<string> m_ProjectAddresses;
        private readonly Dictionary<(string, Type), IList<IResourceLocation>> m_Cache = new Dictionary<(string, Type), IList<IResourceLocation>>();

        public GameCatalogLocator(HashSet<string> projectAddresses = null) => m_ProjectAddresses = projectAddresses ?? new HashSet<string>();

        public string LocatorId => "DivineDragon.GameCatalog";

        public IEnumerable<object> Keys => PathsByAddress.Keys;

        private static Dictionary<string, string> PathsByAddress => s_PathsByAddress ?? (s_PathsByAddress = ReadCache());

        /// <summary>Saves the catalog's address to project path map for Play mode (called by CBT).</summary>
        internal static void WriteCache(Dictionary<string, string> pathsByAddress)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath));
            using (var writer = new StreamWriter(CachePath))
                foreach (KeyValuePair<string, string> pair in pathsByAddress)
                    writer.Write(pair.Key + "\t" + pair.Value + "\n");
            s_PathsByAddress = null;
        }

        private static Dictionary<string, string> ReadCache()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(CachePath)) return map;
            foreach (string line in File.ReadLines(CachePath))
            {
                int tab = line.IndexOf('\t');
                if (tab > 0) map[line.Substring(0, tab)] = line.Substring(tab + 1);
            }
            return map;
        }

        /// <summary>Project path of the extracted asset for an address (case ignored), or null.</summary>
        public static string GetProjectPath(string address)
        {
            if (string.IsNullOrEmpty(address) || !PathsByAddress.TryGetValue(address, out string path)) return null;
            if (File.Exists(path) && !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path))) return path;
            // AssetRipper can change the extension (.fbx to .anim) and case, so match the name loosely.
            string directory = Path.GetDirectoryName(path);
            if (!Directory.Exists(directory)) return null;
            string stem = Path.GetFileNameWithoutExtension(path);
            return Directory.GetFiles(directory, stem + ".*")
                .Where(file => !file.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)
                               && string.Equals(Path.GetFileNameWithoutExtension(file), stem, StringComparison.OrdinalIgnoreCase))
                .Select(file => file.Replace('\\', '/'))
                .FirstOrDefault(candidate => !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(candidate)));
        }

        /// <summary>Addresses the project's own groups define; those are left to the project's locator.</summary>
        private static HashSet<string> ProjectAddresses()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            return settings == null
                ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(settings.groups.Where(g => g != null).SelectMany(g => g.entries).Select(e => e.address), StringComparer.Ordinal);
        }

        public bool Locate(object key, Type type, out IList<IResourceLocation> locations)
        {
            locations = null;
            if (!(key is string address) || m_ProjectAddresses.Contains(address)) return false;
            if (m_Cache.TryGetValue((address, type), out locations)) return true;

            string subObject = null;
            int bracket = address.IndexOf('[');
            if (bracket > 0 && address.EndsWith("]"))
            {
                subObject = address.Substring(bracket);
                address = address.Substring(0, bracket);
            }

            string path = GetProjectPath(address);
            if (path == null) return false;

            var found = new List<IResourceLocation>();
            if (path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
            {
                if (type == null || type == typeof(object) || type == typeof(SceneInstance))
                    found.Add(new ResourceLocationBase(address, path, typeof(SceneProvider).FullName, typeof(SceneInstance)));
            }
            else
            {
                string id = path + subObject;
                Type main = AssetDatabase.GetMainAssetTypeAtPath(path);
                if (main != null && (type == null || type.IsAssignableFrom(main)))
                    found.Add(new ResourceLocationBase(address, id, typeof(AssetDatabaseProvider).FullName, main));
                else if (type != null)
                    found.AddRange(AssetDatabase.LoadAllAssetRepresentationsAtPath(path)
                        .Where(sub => sub != null && type.IsAssignableFrom(sub.GetType()))
                        .Select(sub => sub.GetType())
                        .Distinct()
                        .Select(subType => new ResourceLocationBase(address, id, typeof(AssetDatabaseProvider).FullName, subType)));
            }

            if (found.Count == 0) return false;
            locations = found;
            m_Cache[((string)key, type)] = found;
            return true;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Install()
        {
            if (!File.Exists(CachePath))
            {
                Debug.LogWarning("[DivineDragon] No game catalog cache at " + CachePath + ", extracted game assets can't be loaded by address. It is written whenever the dumper loads the game catalog.");
                return;
            }
            // Added now: Addressables' init callbacks run a frame late, after Start may already ask for an address.
            IList<IResourceProvider> providers = Addressables.ResourceManager.ResourceProviders;
            if (!providers.OfType<AssetDatabaseProvider>().Any()) providers.Add(new AssetDatabaseProvider());
            Addressables.AddResourceLocator(new GameCatalogLocator(ProjectAddresses()));
        }

        /// <summary>Writes the cache before Play if it is missing and the catalog was already extracted.</summary>
        [InitializeOnLoadMethod]
        private static void WatchPlayMode()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state != PlayModeStateChange.ExitingEditMode || File.Exists(CachePath)) return;
                if (CBT.Initialized) CBT.WriteLocatorCache();
                else if (File.Exists(Dumper.CatalogPath)) Dumper.Initialize();
            };
        }
    }
}
