using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;

namespace DivineDragon
{
    /// <summary>
    /// AssetRipper writes a tag it can't resolve as "unknown_&lt;id&gt;" when the game's tag table is not among the files it
    /// reads. Custom tag ids start at 20000 in TagManager order, and the project's TagManager is the game's, so the
    /// names can be put back (CombatWorld.Instance, for one, finds its object by tag).
    /// </summary>
    internal static class UnknownTags
    {
        private const int FirstCustomTagId = 20000;
        private static readonly Regex Pattern = new Regex(@"(m_TagString: )unknown_(\d+)");

        /// <summary>Restores tag names in the prefabs and scenes under a folder. Returns the number of files changed.</summary>
        internal static int Fix(string folder)
        {
            string[] tags = CustomTags();
            if (tags.Length == 0 || !Directory.Exists(folder))
                return 0;
            int changed = 0;
            foreach (string pattern in new[] { "*.prefab", "*.unity" })
                foreach (string file in Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories))
                {
                    string text = File.ReadAllText(file);
                    if (!text.Contains("m_TagString: unknown_"))
                        continue;
                    string result = Pattern.Replace(text, m =>
                    {
                        int index = int.Parse(m.Groups[2].Value) - FirstCustomTagId;
                        return index >= 0 && index < tags.Length ? m.Groups[1].Value + tags[index] : m.Value;
                    });
                    if (result == text)
                        continue;
                    File.WriteAllText(file, result);
                    changed++;
                }
            return changed;
        }

        private static string[] CustomTags()
        {
            UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset");
            if (assets.Length == 0)
                return new string[0];
            SerializedProperty list = new SerializedObject(assets[0]).FindProperty("tags");
            var tags = new string[list.arraySize];
            for (int i = 0; i < tags.Length; i++)
                tags[i] = list.GetArrayElementAtIndex(i).stringValue;
            return tags;
        }
    }
}
