using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using Combat;
using UnityEditor;

namespace DivineDragon.Characters
{
    /// <summary>Edit-time port of CharacterAnimset's clip-name resolution, reading GameData/AnimSet.xml directly.</summary>
    public static class AnimsetResolver
    {
        public const string AnimSetXmlAddress = "GameData/AnimSet.xml";

        public static readonly string[] ClipColumns =
        {
            "Attack1", "Attack2", "Attack3", "Attack4", "Attack5", "AttackC", "AttackT", "DamageHigh", "DamageMidB",
            "DamageMidDU", "DamageMidUD", "DieB", "DieL", "DieR", "Dive", "Engage1", "Engage2", "Engage3", "EvasionB",
            "EvasionL", "EvasionR", "Guard", "HoveringLoop", "IdleDying", "IdleNormal", "ParryL", "ParryR", "Ready",
            "RelaxLoop", "Repelled", "RunLoop", "RunStart", "Special1", "Start", "Win", "WinLoop",
        };

        private static Dictionary<string, Dictionary<string, string>> s_Rows;
        private static DateTime s_LoadedStamp;

        /// <summary>Project path of the extracted AnimSet.xml, or null.</summary>
        public static string FindAnimSetXml()
        {
            return AssetDatabase.FindAssets("AnimSet t:TextAsset", new[] { "Assets/Share/Addressables", "Assets/Project/Addressables" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .FirstOrDefault(path => CBT.GetAddressForAssetPath(path) == AnimSetXmlAddress || path.EndsWith("/GameData/AnimSet.xml", StringComparison.OrdinalIgnoreCase));
        }

        public static bool Load()
        {
            string path = FindAnimSetXml();
            if (path == null)
                return false;
            DateTime stamp = File.GetLastWriteTimeUtc(path);
            if (s_Rows != null && stamp == s_LoadedStamp)
                return true;

            var rows = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            var doc = new XmlDocument();
            doc.Load(path);
            foreach (XmlElement param in doc.SelectNodes("/Book/Sheet/Data/Param"))
            {
                var row = param.Attributes.Cast<XmlAttribute>().ToDictionary(a => a.Name, a => a.Value, StringComparer.Ordinal);
                if (row.TryGetValue("Name", out string name) && !string.IsNullOrEmpty(name))
                    rows[name] = row;
            }
            s_Rows = rows;
            s_LoadedStamp = stamp;
            return true;
        }

        public static bool IsInDB(string animsetName) => Load() && s_Rows.ContainsKey(animsetName);

        /// <summary>Clip names for an appearance's animset names, for every weapon distance (N/M/L).</summary>
        public static SortedSet<string> ResolveClipNames(IList<string> animsetNames)
        {
            var clips = new SortedSet<string>(StringComparer.Ordinal);
            if (animsetNames == null || animsetNames.Count == 0 || !Load())
                return clips;

            foreach (char nml in new[] { 'N', 'M', 'L' })
            {
                foreach (string animsetName in InsertNML(animsetNames.Where(n => !string.IsNullOrEmpty(n)).ToList(), nml) ?? new List<string>())
                {
                    if (!s_Rows.TryGetValue(animsetName, out var row))
                        continue;
                    string setTitle = animsetName.Substring(0, animsetName.Length - 1);
                    foreach (string column in ClipColumns)
                    {
                        if (!row.TryGetValue(column, out string cell) || string.IsNullOrEmpty(cell) || cell == "null")
                            continue;
                        string clip = Complement(setTitle, column, cell);
                        if (string.IsNullOrEmpty(clip))
                            continue;
                        clips.Add(clip);
                        if (AnimName.IsRide(clip) && clip.Length > 21)
                        {
                            // Rider variant, then the generic one (CharacterAnimset.LoadAsync).
                            string ride = clip.Substring(0, 11) + "R" + clip.Substring(12);
                            clips.Add(ride);
                            clips.Add(ride.Substring(0, 18) + "_00" + ride.Substring(21));
                        }
                    }
                }
            }
            return clips;
        }

        /// <summary>Port of CharacterAnimset.InsertNML, checked against AnimSet.xml instead of the game database.</summary>
        public static List<string> InsertNML(List<string> aset, char myNML)
        {
            if (aset == null || aset.Count == 0)
                return null;

            var ret = new List<string>();
            void Add(string s)
            {
                if (s != null && !ret.Contains(s))
                    ret.Add(s);
            }

            for (int i = 0; i < aset.Count; i++)
            {
                string name = aset[i];
                if (aset.Take(i).Contains(name))
                    continue;
                string nameN = ChangeNML(name, 'N');
                if (myNML == 'L' || myNML == 'M')
                {
                    if (IsInDB(nameN))
                        Add(nameN);
                    if (IsInDB(ChangeNML(name, myNML)))
                        Add(ChangeNML(name, myNML));
                }
                else if (myNML == 'N')
                {
                    Add(new[] { nameN, name, ChangeNML(name, 'M'), ChangeNML(name, 'L') }.FirstOrDefault(IsInDB));
                }
            }
            return ret;
        }

        /// <summary>Same as Combat.AnimsetName.ChangeNML: replaces the last character.</summary>
        private static string ChangeNML(string name, char c) => name.Substring(0, name.Length - 1) + c;

        /// <summary>Port of the local function complement() in CharacterAnimset.Override.</summary>
        public static string Complement(string setTitle, string clipName, string cellValue)
        {
            if (string.IsNullOrEmpty(cellValue))
                return "";
            int length = cellValue.IndexOf('=');
            if (length < 0)
                return "uAnim_" + cellValue;
            if (cellValue.Length == 1)
                return "uAnim_" + setTitle + clipName;
            if (length == 0)
                return "uAnim_" + setTitle + cellValue.Substring(1);
            return length == cellValue.Length - 1 ? "uAnim_" + cellValue.Substring(0, length) + "_" + clipName : "";
        }
    }
}
