using System;
using System.Collections.Generic;
using System.IO;

namespace DivineDragon.Editor
{
    /// <summary>
    /// Maps CRC32 hashes of transform paths back to the original paths.
    /// Loads the shipped bone_hash_map.txt on first access.
    /// </summary>
    public static class BoneHashMap
    {
        private const string ShippedMapPath = "Packages/com.divinedragon.dumper/Editor/AssetPostprocessor/AnimBoneFixer/bone_hash_map.txt";

        private static Dictionary<uint, string> _map;
        private static readonly object Lock = new object();

        public static int Count => Map.Count;

        public static bool TryGetPath(uint hash, out string path) => Map.TryGetValue(hash, out path);

        // If reading fails, the exception surfaces once and the map stays as far as it got.
        private static Dictionary<uint, string> Map
        {
            get
            {
                lock (Lock)
                {
                    if (_map != null) return _map;
                    _map = new Dictionary<uint, string>();
                    foreach (string line in File.ReadLines(ShippedMapPath))
                    {
                        if (line.Length == 0 || line[0] == '#') continue;
                        int tab = line.IndexOf('\t');
                        _map[Convert.ToUInt32(line.Substring(0, tab), 16)] = line.Substring(tab + 1);
                    }
                    return _map;
                }
            }
        }
    }
}
