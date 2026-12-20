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
        [SerializeField] private CharacterRequest m_Request = new CharacterRequest();
        [SerializeField] private CharacterFields m_Locked;
        [SerializeField] private bool m_KeepOnlyReferenced;
        private readonly CharacterRequestField m_Fields = new CharacterRequestField();
        private CharacterManifest m_Manifest;
        private string m_Error;
        private CharacterExtractionHandle m_Handle;
        private ExtractionRequest m_GameDataRequest;
        private Action<CharacterExtractionHandle> m_OnExtracted;
        private Vector2 m_Scroll;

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
            m_Fields.Draw(m_Request, m_Locked);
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
