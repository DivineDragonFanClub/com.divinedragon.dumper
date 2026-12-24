using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using UnityEditor;
using UnityEngine;

namespace DivineDragon.Characters
{
    /// <summary>
    /// English for the game's AssetTable preset names ("個人/リュール女" becomes "Characters/Alear Female").
    /// Each '/' part is split into the longest known words: PresetWords.txt first, then the names of people, classes
    /// and items from the game's English messages (a PID_リュール row named MPID_Lueur gives リュール = "Alear").
    /// "【Emblem】attack" parts use the emblem's engage attack skill name. Unknown text stays in Japanese.
    /// </summary>
    public static class PresetNames
    {
        public const string MessageDirectory = "Message/US/USen/";
        public static readonly string[] MessageFiles = { "Person", "Job", "Item", "Skill" };
        private static readonly (string file, string attribute)[] NameTables = { ("Person", "Pid"), ("Job", "Jid"), ("Item", "Iid") };
        internal static IEnumerable<string> EnglishAddresses => MessageFiles.Select(file => MessageDirectory + file + ".bytes");
        internal static IEnumerable<string> JapaneseAddresses => NameTables.Select(t => "Message/JP/JPja/" + t.file + ".bytes");

        private const string WordsPath = "Packages/com.divinedragon.dumper/Editor/Characters/PresetWords.txt";
        private static readonly Regex EngageAttack = new Regex(@"^【(.+?)】(.+?)((?:\(.*\)|☆\d)*)$");

        private static Dictionary<string, string> s_Words;
        private static Dictionary<string, string> s_Dictionary;
        private static Dictionary<string, string> s_EngageAttacks;
        private static Dictionary<string, string> s_IdNames;
        private static Dictionary<string, string> s_JapaneseIdNames;
        private static int s_MaxLength;
        private static readonly Dictionary<string, string> s_Cache = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Forgets what was read, after the game data or the word list changed.</summary>
        public static void Reset()
        {
            s_Words = s_Dictionary = s_EngageAttacks = s_IdNames = s_JapaneseIdNames = null;
            s_Cache.Clear();
        }

        /// <summary>The English of a preset name, keeping its '/' categories.</summary>
        public static string English(string preset)
        {
            if (string.IsNullOrEmpty(preset))
                return preset;
            if (s_Cache.TryGetValue(preset, out string cached))
                return cached;
            Load();
            string english = string.Join("/", preset.Split('/').Select(TranslatePart));
            s_Cache[preset] = english;
            return english;
        }

        /// <summary>English name of a PID_, JID_ or IID_ from the game's messages, or null.</summary>
        public static string NameOf(string id)
        {
            if (string.IsNullOrEmpty(id))
                return null;
            Load();
            return s_IdNames.TryGetValue(id, out string name) ? name : null;
        }

        /// <summary>Japanese display name of a PID_, JID_ or IID_, or null if unavailable.</summary>
        public static string JapaneseNameOf(string id)
        {
            if (string.IsNullOrEmpty(id))
                return null;
            if (s_JapaneseIdNames == null)
                s_JapaneseIdNames = ReadIdNames(ReadMessages(JapaneseAddresses));
            return s_JapaneseIdNames.TryGetValue(id, out string name) ? name : null;
        }

        private static string TranslatePart(string part)
        {
            if (s_Words.TryGetValue(part, out string word))
                return word;
            Match match = EngageAttack.Match(part);
            if (match.Success)
            {
                string emblem = match.Groups[1].Value, attack = match.Groups[2].Value, suffix = match.Groups[3].Value;
                string english = s_Words.TryGetValue(attack, out string w) ? w
                    : s_EngageAttacks.TryGetValue(emblem, out string skill) ? skill
                    : Tokenize(attack);
                return Tokenize(emblem) + ": " + english + (suffix.Length > 0 ? " " + Tokenize(suffix) : "");
            }
            return Tokenize(part);
        }

        /// <summary>Longest known word at each position, joined with spaces; unknown runs stay as they are.</summary>
        private static string Tokenize(string text)
        {
            var tokens = new List<string>();
            var unknown = new StringBuilder();
            void Flush()
            {
                if (unknown.Length == 0) return;
                tokens.Add(unknown.ToString());
                unknown.Clear();
            }

            int i = 0;
            while (i < text.Length)
            {
                int length = Math.Min(s_MaxLength, text.Length - i);
                for (; length > 0; length--)
                {
                    if (s_Dictionary.TryGetValue(text.Substring(i, length), out string english))
                    {
                        Flush();
                        tokens.Add(english);
                        break;
                    }
                }
                if (length > 0)
                {
                    i += length;
                    continue;
                }

                char c = text[i++];
                if (c == '(' || c == '（') { Flush(); tokens.Add("("); }
                else if (c == ')' || c == '）') { Flush(); tokens.Add(")"); }
                else if (c == ' ' || c == '　' || c == '_') Flush();
                else unknown.Append(c);
            }
            Flush();
            return string.Join(" ", tokens).Replace("( ", "(").Replace(" )", ")");
        }

        private static Dictionary<string, string> ReadMessages(IEnumerable<string> addresses)
        {
            var messages = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string address in addresses)
            {
                string path = FindMessageFile(address);
                if (path == null)
                    continue;
                try
                {
                    foreach (var pair in Msbt.Read(File.ReadAllBytes(path)))
                        messages[pair.Key] = pair.Value;
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[Characters] Could not read " + path + ": " + e.Message);
                }
            }
            return messages;
        }

        private static Dictionary<string, string> ReadIdNames(Dictionary<string, string> messages)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (messages.Count == 0)
                return result;
            foreach (var (file, attribute) in NameTables)
            {
                foreach (var (id, nameLabel) in ReadIds(file, attribute))
                {
                    if (messages.TryGetValue(nameLabel, out string name) && !string.IsNullOrEmpty(name) && !result.ContainsKey(id))
                        result[id] = name;
                }
            }
            return result;
        }

        private static void Load()
        {
            if (s_Dictionary != null)
                return;

            s_Words = ReadWords();
            var messages = ReadMessages(EnglishAddresses);
            s_IdNames = ReadIdNames(messages);
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in s_IdNames)
            {
                // PID_リュール: the Japanese after the prefix is what presets use.
                int underscore = pair.Key.IndexOf('_');
                string japanese = underscore < 0 ? null : pair.Key.Substring(underscore + 1);
                if (!string.IsNullOrEmpty(japanese) && !japanese.Any(ch => ch == '_' || ch < 0x80) && !names.ContainsKey(japanese))
                    names[japanese] = pair.Value;
            }

            s_EngageAttacks = new Dictionary<string, string>(StringComparer.Ordinal);
            const string prefix = "SID_", suffix = "エンゲージ技";
            foreach (var (sid, nameLabel) in ReadIds("Skill", "Sid"))
            {
                if (sid.StartsWith(prefix, StringComparison.Ordinal) && sid.EndsWith(suffix, StringComparison.Ordinal)
                    && messages.TryGetValue(nameLabel, out string english) && !string.IsNullOrEmpty(english))
                    s_EngageAttacks[sid.Substring(prefix.Length, sid.Length - prefix.Length - suffix.Length)] = english;
            }

            s_Dictionary = new Dictionary<string, string>(names, StringComparer.Ordinal);
            foreach (var pair in s_Words)
                s_Dictionary[pair.Key] = pair.Value;
            s_MaxLength = s_Dictionary.Keys.Select(k => k.Length).DefaultIfEmpty(1).Max();
        }

        private static Dictionary<string, string> ReadWords()
        {
            var words = new Dictionary<string, string>(StringComparer.Ordinal);
            TextAsset asset = AssetDatabase.LoadAssetAtPath<TextAsset>(WordsPath);
            if (asset == null)
            {
                Debug.LogWarning("[Characters] " + WordsPath + " is missing; preset names stay in Japanese.");
                return words;
            }
            foreach (string line in asset.text.Split('\n'))
            {
                string trimmed = line.TrimEnd('\r');
                int tab = trimmed.IndexOf('\t');
                if (trimmed.StartsWith("#", StringComparison.Ordinal) || tab <= 0)
                    continue;
                words[trimmed.Substring(0, tab)] = trimmed.Substring(tab + 1).Trim();
            }
            return words;
        }

        private static string FindMessageFile(string address)
        {
            string file = Path.GetFileNameWithoutExtension(address);
            string suffix = "/" + address;
            return AssetDatabase.FindAssets(file + " t:TextAsset").Select(AssetDatabase.GUIDToAssetPath)
                .FirstOrDefault(path => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>(ID, Name) of each row of a GameData table.</summary>
        private static IEnumerable<(string id, string name)> ReadIds(string file, string idAttribute)
        {
            string path = GameDataEditorLoader.FindTable(file);
            if (path == null)
                yield break;
            using (XmlReader reader = XmlReader.Create(path))
            {
                while (reader.Read())
                {
                    if (reader.NodeType != XmlNodeType.Element || reader.Name != "Param")
                        continue;
                    string id = reader.GetAttribute(idAttribute), name = reader.GetAttribute("Name");
                    if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name))
                        yield return (id, name);
                }
            }
        }

        /// <summary>Reads the labels and texts of a little-endian UTF-16 MSBT (MsgStdBn) file, without its tags.</summary>
        internal static class Msbt
        {
            public static Dictionary<string, string> Read(byte[] data)
            {
                var result = new Dictionary<string, string>(StringComparer.Ordinal);
                if (data.Length < 0x20 || Encoding.ASCII.GetString(data, 0, 8) != "MsgStdBn" || data[8] != 0xFF || data[9] != 0xFE || data[0x0C] != 1)
                    throw new InvalidDataException("not a little-endian UTF-16 MSBT file");

                var labels = new Dictionary<string, int>(StringComparer.Ordinal);
                var texts = new List<string>();
                int sections = BitConverter.ToUInt16(data, 0x0E);
                int offset = 0x20;
                for (int s = 0; s < sections && offset + 16 <= data.Length; s++)
                {
                    string magic = Encoding.ASCII.GetString(data, offset, 4);
                    int size = BitConverter.ToInt32(data, offset + 4);
                    int start = offset + 16;
                    if (magic == "LBL1")
                    {
                        int slots = BitConverter.ToInt32(data, start);
                        for (int i = 0; i < slots; i++)
                        {
                            int count = BitConverter.ToInt32(data, start + 4 + i * 8);
                            int p = start + BitConverter.ToInt32(data, start + 8 + i * 8);
                            for (int j = 0; j < count; j++)
                            {
                                int length = data[p];
                                string label = Encoding.ASCII.GetString(data, p + 1, length);
                                labels[label] = BitConverter.ToInt32(data, p + 1 + length);
                                p += 5 + length;
                            }
                        }
                    }
                    else if (magic == "TXT2")
                    {
                        int count = BitConverter.ToInt32(data, start);
                        for (int i = 0; i < count; i++)
                        {
                            int from = start + BitConverter.ToInt32(data, start + 4 + i * 4);
                            int to = i + 1 < count ? start + BitConverter.ToInt32(data, start + 8 + i * 4) : start + size;
                            texts.Add(ReadText(data, from, to));
                        }
                    }
                    offset = (start + size + 15) & ~15;
                }

                foreach (var pair in labels)
                {
                    if (pair.Value >= 0 && pair.Value < texts.Count)
                        result[pair.Key] = texts[pair.Value];
                }
                return result;
            }

            private static string ReadText(byte[] data, int from, int to)
            {
                var text = new StringBuilder();
                int p = from;
                while (p + 1 < to)
                {
                    char c = (char)BitConverter.ToUInt16(data, p);
                    if (c == 0)
                        break;
                    if (c == 0x0E)
                    {
                        // Tag: group, type, parameter size, parameters.
                        p += 8 + BitConverter.ToUInt16(data, p + 6);
                        continue;
                    }
                    if (c == 0x0F)
                    {
                        // End tag: group, type.
                        p += 6;
                        continue;
                    }
                    text.Append(c);
                    p += 2;
                }
                return text.ToString();
            }
        }
    }
}
