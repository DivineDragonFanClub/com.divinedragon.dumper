using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace DivineDragon.Characters
{
    /// <summary>
    /// Loads the game's data tables in edit mode by feeding the extracted XML to StructData&lt;T&gt;.Import,
    /// since StructData&lt;T&gt;.Load needs the runtime ResourceManager.
    /// </summary>
    public static class GameDataEditorLoader
    {
        private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>Table type, GameData file (without .xml) and sheet name, as each table's Load() passes them.</summary>
        private static readonly (Type type, string file, string sheet)[] Tables =
        {
            (typeof(App.GameParam), "Params", "パラメータ"),
            (typeof(App.PersonData), "Person", "個人"),
            (typeof(App.JobData), "Job", "兵種"),
            (typeof(App.ItemData), "Item", "アイテム"),
            (typeof(App.GodData), "God", "神将"),
            (typeof(App.AssetTable), "AssetTable", "アセット"),
            (typeof(Combat.AnimSetDB), "AnimSet", "内容"),
        };

        /// <summary>Japanese name tables, also available separately for existing extractions.</summary>
        public static IEnumerable<string> JapaneseAddresses => PresetNames.JapaneseAddresses;

        /// <summary>Game data, English preset messages and Japanese names.</summary>
        public static IEnumerable<string> Addresses =>
            Tables.Select(t => "GameData/" + t.file + ".xml")
                .Concat(new[] { "GameData/Skill.xml" })
                .Concat(PresetNames.EnglishAddresses)
                .Concat(JapaneseAddresses);

        /// <summary>Extracts the GameData tables and messages in the background.</summary>
        public static ExtractionRequest ExtractInBackground()
        {
            ExtractionRequest request = Dumper.ExtractAddressesInBackground(Addresses, "gamedata");
            if (request != null)
                request.Completed += r =>
                {
                    if (r.Succeeded)
                    {
                        PresetNames.Reset();
                        EnsureLoaded(true);
                    }
                };
            return request;
        }

        public static bool IsLoaded { get; private set; }
        public static string LastError { get; private set; }

        /// <summary>Project path of an extracted GameData table, or null.</summary>
        public static string FindTable(string file)
        {
            return AssetDatabase.FindAssets(file + " t:TextAsset").Select(AssetDatabase.GUIDToAssetPath)
                .FirstOrDefault(path => path.EndsWith("/GameData/" + file + ".xml", StringComparison.OrdinalIgnoreCase));
        }

        public static bool EnsureLoaded(bool force = false)
        {
            if (IsLoaded && !force)
                return true;
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                // The game's runtime loads them itself.
                IsLoaded = true;
                return true;
            }

            LastError = null;
            List<string> missing = Tables.Where(t => FindTable(t.file) == null).Select(t => t.file + ".xml").ToList();
            if (missing.Count > 0)
            {
                LastError = "Not extracted yet: " + string.Join(", ", missing) + ". Extract the game data first (Divine Dragon/Dumper/Extract character...).";
                return false;
            }

            var loaded = new List<Type>();
            foreach (var table in Tables)
            {
                Type structData = table.type;
                while (structData != null && !(structData.IsGenericType && structData.GetGenericTypeDefinition().Name.StartsWith("StructData", StringComparison.Ordinal)))
                    structData = structData.BaseType;
                if (structData == null)
                {
                    LastError = table.type.Name + " does not derive from StructData<T>.";
                    return false;
                }

                structData.GetMethod("Unload", AnyStatic)?.Invoke(null, null);
                TextAsset text = AssetDatabase.LoadAssetAtPath<TextAsset>(FindTable(table.file));
                try
                {
                    structData.GetMethod("Import", AnyStatic).Invoke(null, new object[] { text.bytes, table.file, table.sheet });
                    loaded.Add(structData);
                }
                catch (Exception e)
                {
                    LastError = table.file + ".xml failed to import: " + (e.InnerException ?? e).Message;
                    Debug.LogError("[Characters] " + LastError + "\n" + (e.InnerException ?? e));
                    return false;
                }
            }

            foreach (Type structData in loaded)
            {
                try
                {
                    structData.GetMethod("Completed", AnyStatic)?.Invoke(null, null);
                }
                catch (Exception e)
                {
                    // Completed hooks can reach for tables the editor does not load; the rows themselves are usable.
                    Debug.LogWarning("[Characters] " + structData.GetGenericArguments()[0].Name + ".Completed: " + (e.InnerException ?? e).Message);
                }
            }

            IsLoaded = true;
            return true;
        }
    }
}
