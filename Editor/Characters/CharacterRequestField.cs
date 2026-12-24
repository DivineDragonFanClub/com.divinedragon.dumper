using System;
using System.Collections.Generic;
using System.Linq;
using App;
using UnityEditor;
using UnityEngine;

namespace DivineDragon.Characters
{
    /// <summary>
    /// The source, person, class, weapon, preset and condition fields of a <see cref="CharacterRequest"/>, with the game's
    /// English names. <see cref="CharacterExtractionWindow"/> draws it; other editor tools can too.
    /// </summary>
    public sealed class CharacterRequestField
    {
        private static readonly AssetTable.Modes[] Modes = { AssetTable.Modes.Combat, AssetTable.Modes.Onmap, AssetTable.Modes.Common, AssetTable.Modes.Gmap };

        private bool m_ConditionsChanged;
        private string m_PersonFilter = "", m_JobFilter = "", m_WeaponFilter = "", m_PresetFilter = "";
        private List<(string value, string display)> m_People, m_Jobs, m_Weapons, m_Presets;

        /// <summary>Draws the fields of <paramref name="request"/> and edits it in place. Needs the game data (<see cref="GameDataEditorLoader"/>).</summary>
        public void Draw(CharacterRequest request, CharacterFields locked = CharacterFields.None)
        {
            bool Locked(CharacterFields field) => (locked & field) != 0;
            using (new EditorGUI.DisabledScope(Locked(CharacterFields.Source)))
            {
                int source = GUILayout.Toolbar(request.UsesPreset ? 1 : 0, new[] { "Person / Class / Weapon", "Preset" });
                if (source == 1 && !request.UsesPreset)
                    request.Preset = m_Presets?.FirstOrDefault().value ?? AssetTable.PresetNames.FirstOrDefault(n => !string.IsNullOrEmpty(n));
                else if (source == 0)
                    request.Preset = null;
            }

            if (request.UsesPreset)
            {
                m_Presets = m_Presets ?? AssetTable.PresetNames.Where(n => !string.IsNullOrEmpty(n)).Distinct()
                    .Select(n => (n, PresetNames.English(n))).ToList();
                using (new EditorGUI.DisabledScope(Locked(CharacterFields.Preset)))
                    request.Preset = Pick("Preset", ref m_PresetFilter, request.Preset, m_Presets, submenus: true);
                EditorGUILayout.LabelField(" ", request.Preset, EditorStyles.miniLabel);
                return;
            }

            using (new EditorGUI.DisabledScope(Locked(CharacterFields.Mode)))
            {
                int mode = Array.IndexOf(Modes, request.Mode);
                mode = EditorGUILayout.Popup("Mode", Mathf.Max(0, mode), Modes.Select(m => m.ToString()).ToArray());
                request.Mode = Modes[mode];
            }

            m_People = m_People ?? StructData<PersonData>.GetList().Select(p => (p.Pid, Display(p.Pid))).ToList();
            m_Jobs = m_Jobs ?? new[] { ("", "(person's class)") }.Concat(StructData<JobData>.GetList().Select(j => (j.Jid, Display(j.Jid)))).ToList();
            m_Weapons = m_Weapons ?? new[] { ("", "(none)") }.Concat(StructData<ItemData>.GetList().Where(i => i.IsWeapon()).Select(i => (i.Iid, Display(i.Iid)))).ToList();

            using (new EditorGUI.DisabledScope(Locked(CharacterFields.Person)))
                request.Pid = Pick("Person", ref m_PersonFilter, request.Pid, m_People);
            using (new EditorGUI.DisabledScope(Locked(CharacterFields.Class)))
                request.Jid = Pick("Class", ref m_JobFilter, request.Jid ?? "", m_Jobs);
            using (new EditorGUI.DisabledScope(Locked(CharacterFields.Weapon)))
                request.Iid = Pick("Weapon", ref m_WeaponFilter, request.Iid ?? "", m_Weapons);
            using (new EditorGUI.DisabledScope(Locked(CharacterFields.Conditions)))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (m_ConditionsChanged)
                {
                    UnityEngine.GUI.changed = true;
                    m_ConditionsChanged = false;
                }
                string conditions = EditorGUILayout.TextField(new GUIContent("Extra conditions", "Comma-separated keys"),
                    string.Join(", ", request.Conditions ?? Array.Empty<string>()));
                request.Conditions = conditions.Split(',').Select(c => c.Trim()).Where(c => c.Length > 0).ToArray();
                var button = GUILayoutUtility.GetRect(76, EditorGUIUtility.singleLineHeight, GUILayout.Width(76));
                if (UnityEngine.GUI.Button(button, "Choose…", EditorStyles.miniButton))
                {
                    var owner = EditorWindow.focusedWindow;
                    GUIUtility.keyboardControl = 0;
                    AssetConditionPicker.Show(button, request, keys =>
                    {
                        request.Conditions = keys;
                        m_ConditionsChanged = true;
                        if (owner != null) owner.Repaint();
                    });
                }
            }
        }

        /// <summary>"Céline (PID_セリーヌ)", with '/' escaped so popups don't make submenus of it.</summary>
        private static string Display(string id)
        {
            string name = PresetNames.NameOf(id);
            return (string.IsNullOrEmpty(name) ? id : name + "  (" + id + ")").Replace('/', '\u2215');
        }

        /// <summary>A filter field and a popup of the matching values.</summary>
        private static string Pick(string label, ref string filter, string current, List<(string value, string display)> options, bool submenus = false)
        {
            EditorGUILayout.BeginHorizontal();
            filter = EditorGUILayout.TextField(label, filter ?? "");
            string f = filter;
            List<(string value, string display)> shown = options
                .Where(o => o.value == "" || f.Length == 0 || o.value.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0 || o.display.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
            int index = shown.FindIndex(o => o.value == (current ?? ""));
            if (index < 0 && !string.IsNullOrEmpty(current))
            {
                (string value, string display) known = options.FirstOrDefault(o => o.value == current);
                shown.Insert(0, known.value != null ? known : (current, current));
                index = 0;
            }
            // Popups merge identical paths and treat '/' as a submenu.
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            string[] labels = shown.Select(o =>
            {
                string text = submenus ? o.display : o.display.Replace('/', '\u2215');
                seen[text] = seen.TryGetValue(text, out int n) ? n + 1 : 1;
                return seen[text] > 1 ? text + " (" + seen[text] + ")" : text;
            }).ToArray();
            int picked = labels.Length == 0 ? -1 : EditorGUILayout.Popup(Mathf.Max(0, index), labels);
            EditorGUILayout.EndHorizontal();
            return picked < 0 ? current : shown[picked].value;
        }
    }
}
