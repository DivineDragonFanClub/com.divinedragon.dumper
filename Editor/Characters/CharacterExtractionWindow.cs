using System;
using System.Collections.Generic;
using System.Linq;
using App;
using UnityEditor;
using UnityEngine;

namespace DivineDragon.Characters
{
    /// <summary>Fields of <see cref="CharacterExtractionWindow"/> a caller can lock.</summary>
    [Flags]
    public enum CharacterFields
    {
        None = 0,
        Mode = 1 << 0,
        /// <summary>Person/class/weapon or preset.</summary>
        Source = 1 << 1,
        Person = 1 << 2,
        Class = 1 << 3,
        Weapon = 1 << 4,
        Preset = 1 << 5,
        Conditions = 1 << 6,
        /// <summary>Which parts get extracted.</summary>
        Slots = 1 << 7,
        All = (1 << 8) - 1,
    }

    /// <summary>Lets the user build a character from the game's AssetTable and pick the parts to extract.</summary>
    public class CharacterExtractionWindow : EditorWindow
    {
        private static readonly AssetTable.Modes[] Modes = { AssetTable.Modes.Combat, AssetTable.Modes.Onmap, AssetTable.Modes.Common, AssetTable.Modes.Gmap };

        [SerializeField] private CharacterRequest m_Request = new CharacterRequest();
        [SerializeField] private CharacterFields m_Locked;
        [SerializeField] private bool m_KeepOnlyReferenced;
        private string m_PersonFilter = "", m_JobFilter = "", m_WeaponFilter = "", m_PresetFilter = "";
        private CharacterManifest m_Manifest;
        private string m_Error;
        private CharacterExtractionHandle m_Handle;
        private ExtractionRequest m_GameDataRequest;
        private Action<CharacterExtractionHandle> m_OnExtracted;
        private Vector2 m_Scroll;

        private List<(string value, string display)> m_People, m_Jobs, m_Weapons, m_Presets;

        [UnityEditor.MenuItem("Divine Dragon/Dumper/Extract character...", false, 1401)]
        private static void OpenFromMenu() => Open();

        /// <summary>Opens the window, optionally filled in from a request with some fields locked.</summary>
        /// <param name="onExtracted">Called when an extraction started from the window finishes</param>
        public static CharacterExtractionWindow Open(CharacterRequest request = null, CharacterFields locked = CharacterFields.None,
            Action<CharacterExtractionHandle> onExtracted = null)
        {
            var window = GetWindow<CharacterExtractionWindow>("Extract Character");
            if (request != null)
                window.m_Request = request.Clone();
            window.m_Locked = locked;
            window.m_OnExtracted = onExtracted;
            window.m_Manifest = null;
            window.m_Error = null;
            window.Show();
            return window;
        }

        private bool Locked(CharacterFields field) => (m_Locked & field) != 0;

        private void OnGUI()
        {
            m_Scroll = EditorGUILayout.BeginScrollView(m_Scroll);
            if (!DrawGameData())
            {
                EditorGUILayout.EndScrollView();
                return;
            }

            EditorGUI.BeginChangeCheck();
            DrawRequest();
            if (EditorGUI.EndChangeCheck())
                m_Manifest = null;

            EditorGUILayout.Space();
            if (GUILayout.Button("Resolve"))
                Resolve();
            if (m_Error != null)
                EditorGUILayout.HelpBox(m_Error, MessageType.Warning);
            DrawManifest();
            EditorGUILayout.EndScrollView();
        }

        private bool DrawGameData()
        {
            if (GameDataEditorLoader.IsLoaded)
                return true;
            EditorGUILayout.HelpBox("Characters are built from the game's data tables. " + (GameDataEditorLoader.LastError ?? ""), MessageType.Info);
            bool busy = m_GameDataRequest != null && !m_GameDataRequest.IsDone;
            using (new EditorGUI.DisabledScope(busy))
            {
                if (GUILayout.Button(busy ? "Extracting game data..." : "Extract game data"))
                    m_GameDataRequest = GameDataEditorLoader.ExtractInBackground();
                if (GUILayout.Button("Load game data"))
                    GameDataEditorLoader.EnsureLoaded(true);
            }
            if (busy)
                Repaint();
            return false;
        }

        private void DrawRequest()
        {
            using (new EditorGUI.DisabledScope(Locked(CharacterFields.Source)))
            {
                int source = GUILayout.Toolbar(m_Request.UsesPreset ? 1 : 0, new[] { "Person / Class / Weapon", "Preset" });
                if (source == 1 && !m_Request.UsesPreset)
                    m_Request.Preset = m_Presets?.FirstOrDefault().value ?? AssetTable.PresetNames.FirstOrDefault(n => !string.IsNullOrEmpty(n));
                else if (source == 0)
                    m_Request.Preset = null;
            }

            if (m_Request.UsesPreset)
            {
                m_Presets = m_Presets ?? AssetTable.PresetNames.Where(n => !string.IsNullOrEmpty(n)).Distinct()
                    .Select(n => (n, PresetNames.English(n))).ToList();
                using (new EditorGUI.DisabledScope(Locked(CharacterFields.Preset)))
                    m_Request.Preset = Pick("Preset", ref m_PresetFilter, m_Request.Preset, m_Presets, submenus: true);
                EditorGUILayout.LabelField(" ", m_Request.Preset, EditorStyles.miniLabel);
                return;
            }

            using (new EditorGUI.DisabledScope(Locked(CharacterFields.Mode)))
            {
                int mode = Array.IndexOf(Modes, m_Request.Mode);
                mode = EditorGUILayout.Popup("Mode", Mathf.Max(0, mode), Modes.Select(m => m.ToString()).ToArray());
                m_Request.Mode = Modes[mode];
            }

            m_People = m_People ?? StructData<PersonData>.GetList().Select(p => (p.Pid, Display(p.Pid))).ToList();
            m_Jobs = m_Jobs ?? new[] { ("", "(person's class)") }.Concat(StructData<JobData>.GetList().Select(j => (j.Jid, Display(j.Jid)))).ToList();
            m_Weapons = m_Weapons ?? new[] { ("", "(none)") }.Concat(StructData<ItemData>.GetList().Where(i => i.IsWeapon()).Select(i => (i.Iid, Display(i.Iid)))).ToList();

            using (new EditorGUI.DisabledScope(Locked(CharacterFields.Person)))
                m_Request.Pid = Pick("Person", ref m_PersonFilter, m_Request.Pid, m_People);
            using (new EditorGUI.DisabledScope(Locked(CharacterFields.Class)))
                m_Request.Jid = Pick("Class", ref m_JobFilter, m_Request.Jid ?? "", m_Jobs);
            using (new EditorGUI.DisabledScope(Locked(CharacterFields.Weapon)))
                m_Request.Iid = Pick("Weapon", ref m_WeaponFilter, m_Request.Iid ?? "", m_Weapons);
            using (new EditorGUI.DisabledScope(Locked(CharacterFields.Conditions)))
            {
                string conditions = EditorGUILayout.TextField(new GUIContent("Extra conditions", "Comma separated AssetTable conditions"),
                    string.Join(", ", m_Request.Conditions ?? Array.Empty<string>()));
                m_Request.Conditions = conditions.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(c => c.Trim()).Where(c => c.Length > 0).ToArray();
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

        private void Resolve()
        {
            m_Error = null;
            try
            {
                m_Manifest = CharacterExtraction.Resolve(m_Request, out m_Error);
            }
            catch (Exception e)
            {
                m_Manifest = null;
                m_Error = "Resolving failed: " + e.Message;
                Debug.LogException(e);
            }
        }

        private void DrawManifest()
        {
            if (m_Manifest == null)
                return;

            EditorGUILayout.Space();
            EditorGUILayout.LabelField(m_Manifest.Label, EditorStyles.boldLabel);
            foreach (string warning in m_Manifest.Warnings)
                EditorGUILayout.HelpBox(warning, MessageType.Warning);

            using (new EditorGUI.DisabledScope(Locked(CharacterFields.Slots)))
            {
                EditorGUI.BeginChangeCheck();
                m_Request.Slots = (CharacterSlots)EditorGUILayout.EnumFlagsField("Parts", m_Request.Slots);
                if (EditorGUI.EndChangeCheck())
                    m_Manifest.Keep(m_Request.Slots);

                foreach (CharacterManifest.Entry entry in m_Manifest.Entries.Where(e => e.Slot != CharacterSlot.Animation))
                    entry.Included = EditorGUILayout.ToggleLeft(entry.Slot + "   " + entry.Name, entry.Included);
                List<CharacterManifest.Entry> clips = m_Manifest.Entries.Where(e => e.Slot == CharacterSlot.Animation).ToList();
                if (clips.Count > 0)
                {
                    bool all = clips.All(c => c.Included);
                    EditorGUI.showMixedValue = !all && clips.Any(c => c.Included);
                    bool included = EditorGUILayout.ToggleLeft("Animations   " + clips.Count + " clips", all);
                    EditorGUI.showMixedValue = false;
                    if (included != all)
                        clips.ForEach(c => c.Included = included);
                }
            }

            m_KeepOnlyReferenced = EditorGUILayout.ToggleLeft(new GUIContent("Keep only what the parts reference",
                "Copy only the assets these parts use instead of everything in their bundles."), m_KeepOnlyReferenced);

            bool busy = m_Handle != null && !m_Handle.IsDone;
            using (new EditorGUI.DisabledScope(busy || !m_Manifest.Included.Any()))
            {
                if (GUILayout.Button(busy ? "Extracting..." : "Extract " + m_Manifest.Included.Count() + " parts"))
                {
                    m_Handle = CharacterExtraction.Extract(m_Manifest, "character", m_KeepOnlyReferenced);
                    Action<CharacterExtractionHandle> onExtracted = m_OnExtracted;
                    m_Handle.Completed += handle =>
                    {
                        Repaint();
                        onExtracted?.Invoke(handle);
                    };
                }
            }
            if (m_Handle != null && m_Handle.IsDone)
                EditorGUILayout.HelpBox(m_Handle.Succeeded ? "Extracted." : m_Handle.Error ?? "The extraction failed. See the console.",
                    m_Handle.Succeeded ? MessageType.Info : MessageType.Error);
        }
    }
}
