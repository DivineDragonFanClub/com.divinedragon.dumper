using System;
using System.Collections.Generic;
using System.Linq;
using App;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using ImGui = UnityEngine.GUI;

namespace DivineDragon.Characters
{
    /// <summary>Shows the effects of extra flags and reports each edit while the picker stays open.</summary>
    public sealed class AssetConditionPicker : PopupWindowContent
    {
        private static readonly Dictionary<string, string> Labels = new Dictionary<string, string>
        {
            ["闇紋章士"] = "Dark Emblem", ["神将"] = "Emblem form", ["超エンゲージ中"] = "Engage+",
            ["後日談支援Ｓ"] = "S-support ending", ["暴走"] = "Berserk", ["砲台"] = "Artillery",
            ["私服"] = "Casual clothes", ["体アクセサリ無し"] = "No body accessory",
            ["顔アクセサリ無し"] = "No face accessory", ["エンゲージ中"] = "Engaged",
            ["エンゲージ開始"] = "Engage start", ["エンゲージ技"] = "Engage attack",
            ["エンゲージ合体技"] = "Engage link attack", ["協力エンゲージ技"] = "Cooperative Engage attack",
            ["メイン"] = "Main", ["サブ"] = "Partner", ["コンバット"] = "Combat context",
            ["会話"] = "Conversation", ["情報"] = "Info", ["デモ"] = "Cutscene", ["予測"] = "Forecast",
            ["詳細"] = "Details", ["店"] = "Shop", ["素手"] = "Bare hands", ["踊り"] = "Dance",
            ["クラスチェンジ中"] = "Class change", ["闇化"] = "Darkened", ["残像"] = "Afterimage",
            ["赤軍"] = "Enemy colors", ["緑軍"] = "Ally colors", ["青軍"] = "Player army"
        };

        // These are derived from the selection. Keep them out of recommendations, even when
        // adding another weapon type or dress gender would technically match more rules.
        private static readonly HashSet<string> Derived = new HashSet<string>(
            Enum.GetValues(typeof(ItemData.Kinds)).Cast<ItemData.Kinds>().Select(ItemData.GetKindName))
        {
            "男性", "女性", "男装", "女装", "性別", "武器無し", "弾丸", "竜石", "騎乗", "青軍"
        };

        private readonly CharacterRequest m_Request;
        private readonly Action<string[]> m_Changed;
        private readonly SearchField m_Search = new SearchField();
        private readonly List<string> m_Extras = new List<string>();
        private readonly Dictionary<string, string> m_Parents = new Dictionary<string, string>();
        private readonly List<string> m_All = new List<string>();
        private readonly List<string> m_Visible = new List<string>();
        private Dictionary<string, int> m_Changes;
        private HashSet<string> m_Automatic;
        private readonly Dictionary<string, string> m_Effects = new Dictionary<string, string>();
        private string m_Text = "";
        private readonly bool m_English, m_Japanese;
        private readonly float m_Width;
        private int m_Cursor = -1;
        private bool m_Focus = true, m_Reveal;
        private GUIStyle m_SelectedStyle;
        private Vector2 m_Scroll;
        private const int Row = 23;

        public static void Show(Rect anchor, CharacterRequest request, Action<string[]> accept) =>
            Show(anchor, request, accept, true, true);

        public static void Show(Rect anchor, CharacterRequest request, Action<string[]> accept, bool english, bool japanese) =>
            UnityEditor.PopupWindow.Show(anchor, new AssetConditionPicker(request, accept, english, japanese, anchor.width));

        internal AssetConditionPicker(CharacterRequest request, Action<string[]> accept)
            : this(request, accept, true, true, 548) { }

        private AssetConditionPicker(CharacterRequest request, Action<string[]> accept, bool english, bool japanese, float width)
        {
            m_Width = Mathf.Clamp(width, 548, 800);
            m_English = english;
            m_Japanese = japanese;
            m_Request = request.Clone();
            m_Changed = accept;
            // Replay only the saved path, without notifying the owner. An option can be
            // revealed by different choices on different builds.
            Refresh();
            var saved = m_Request.Conditions.Distinct().ToList();
            while (saved.Count > 0)
            {
                // A child can precede its parent in the saved list after a re-check.
                string key = saved.FirstOrDefault(m_All.Contains);
                if (key == null)
                {
                    m_Extras.AddRange(saved);
                    Refresh();
                    break;
                }
                saved.Remove(key);
                m_Extras.Add(key);
                Refresh(key);
            }
            // Preserve the owner's key order when reporting the next change.
            m_Extras.Clear();
            m_Extras.AddRange(m_Request.Conditions.Distinct());
            // Start with checked roots first, then keep the order stable during edits.
            var roots = m_Extras.Where(k => !m_Parents.ContainsKey(k)).ToList();
            m_All.RemoveAll(roots.Contains);
            m_All.InsertRange(0, roots);
            UpdateRows();
        }

        // The owner restores its slot on Undo. Dismiss our snapshot before another click can overwrite it.
        public override void OnOpen() => Undo.undoRedoPerformed += CloseOnUndo;
        public override void OnClose() => Undo.undoRedoPerformed -= CloseOnUndo;
        private void CloseOnUndo()
        {
            if (editorWindow != null) editorWindow.Close();
        }

        public override Vector2 GetWindowSize() => new Vector2(m_Width, 50 + 13 * Row + 38);

        public static string Label(string key)
        {
            if (Labels.TryGetValue(key, out var label)) return label;
            if (key.StartsWith("敵", StringComparison.Ordinal) && key.Length > 1)
                return "Enemy " + PresetNames.English(key.Substring(1));
            return key.Contains("_") ? PresetNames.NameOf(key) ?? key : PresetNames.English(key);
        }

        public static string Summary(string[] keys)
        {
            if (keys == null || keys.Length == 0) return "Add conditions…";
            string first = string.Join(", ", keys.Take(2).Select(Label));
            return keys.Length <= 2 ? first : first + "  +" + (keys.Length - 2);
        }

        // A change in matching rows can be overwritten by a later rule. Compare the final
        // appearance in the same way as the viewer. Never build all the ID combinations.
        private static string ChangedParts(Combat.CharacterAppearance a, Combat.CharacterAppearance b)
        {
            if (a == null || b == null) return null;
            var parts = new List<string>();
            bool Diff(int slot) => (a[slot]?.Name ?? "") != (b[slot]?.Name ?? "");
            if (Diff(1)) parts.Add("Outfit");
            if (Diff(3) || a.HairColor != b.HairColor || a.GradColor != b.GradColor) parts.Add("Hair");
            if (Diff(2)) parts.Add("Head");
            if (Diff(6) || Diff(7)) parts.Add("Weapon");
            if (Diff(10) || Diff(11) || !(a.AnimsetNames ?? new List<string>()).SequenceEqual(b.AnimsetNames ?? new List<string>()))
                parts.Add("Animation");
            if (Diff(4) || Diff(5)) parts.Add("Mount");
            if (Diff(8) || Diff(9)) parts.Add("Effects");
            if (Enumerable.Range(12, 8).Any(Diff) || !a.AccTargets.SequenceEqual(b.AccTargets)) parts.Add("Accessories");
            if (Diff(0)) parts.Add("Rig");
            if (a.MaskColor100 != b.MaskColor100 || a.MaskColor075 != b.MaskColor075 || a.MaskColor050 != b.MaskColor050 ||
                a.MaskColor025 != b.MaskColor025 || a.SkinColor != b.SkinColor || a.ToonShadowColor != b.ToonShadowColor)
                parts.Add("Colors");
            if (parts.Count == 0) return null;
            return string.Join(" · ", parts.Take(2)) + (parts.Count > 2 ? " +" + (parts.Count - 2) : "");
        }

        private static bool Optional(string key) => !key.Contains("_") && !Derived.Contains(key) &&
            !key.EndsWith("スタイル", StringComparison.Ordinal);

        private void CompareChoices()
        {
            var request = m_Request.Clone();
            request.Conditions = m_Extras.ToArray();
            using (var current = CharacterExtraction.BuildAppearance(request, out _, out _))
            {
                if (current == null) return;
                // Army colors also affect filename substitution outside the rule list.
                var candidates = m_Changes.Where(pair => pair.Value > 0 && Optional(pair.Key)).Select(pair => pair.Key);
                foreach (string key in candidates.Concat(m_Extras).Concat(new[] { "赤軍", "緑軍" }).Distinct())
                {
                    if (m_Automatic.Contains(key)) continue;
                    var alternate = new List<string>(m_Extras);
                    ToggleIn(alternate, key);
                    request.Conditions = alternate.ToArray();
                    using (var other = CharacterExtraction.BuildAppearance(request, out _, out _))
                        m_Effects[key] = ChangedParts(current, other);
                }
            }
        }

        private static bool Army(string key) => key == "赤軍" || key == "緑軍";

        private void Refresh(string revealedBy = null)
        {
            string[] automatic;
            bool canCompare;
            if (m_Request.UsesEmblem)
            {
                var god = StructData<GodData>.TryGet(m_Request.Gid);
                m_Changes = AssetTable.InspectGodConditions(m_Request.Mode, god, m_Extras.ToArray(), out automatic,
                    m_Request.GodDarkness, m_Request.GodVariant);
                canCompare = god != null;
            }
            else
            {
                var person = StructData<PersonData>.TryGet(m_Request.Pid);
                string jid = string.IsNullOrEmpty(m_Request.Jid) ? person?.Jid : m_Request.Jid;
                var job = string.IsNullOrEmpty(jid) ? null : StructData<JobData>.TryGet(jid);
                var weapon = string.IsNullOrEmpty(m_Request.Iid) ? null : StructData<ItemData>.TryGet(m_Request.Iid);
                m_Changes = AssetTable.InspectConditions(m_Request.Mode, person, job, weapon, m_Extras.ToArray(), out automatic);
                canCompare = person != null && (person.Gender == Gender.Female || job?.Flag?.Test(JobData.Flags.FemaleOnly) != true);
            }
            m_Automatic = new HashSet<string>(automatic);
            m_Effects.Clear();
            if (canCompare) CompareChoices();
            m_All.RemoveAll(k => !Available(k));
            var known = new HashSet<string>(m_All);
            foreach (string child in m_Parents.Keys.ToArray())
            {
                string parent = m_Parents[child];
                // Remember the position of a checked but inactive child across a re-check.
                if (!known.Contains(child) || !known.Contains(parent) || (!m_Extras.Contains(parent) && Direct(child)))
                    m_Parents.Remove(child);
            }

            // Only newly available rows become children. Never duplicate a shared option
            // or move an existing sibling just because its impact or rank changed.
            bool group = revealedBy != null && known.Contains(revealedBy);
            foreach (string key in m_Extras.Concat(Ranked()))
            {
                if (!known.Add(key)) continue;
                m_All.Add(key);
                if (group) m_Parents[key] = revealedBy;
            }
            UpdateRows();
        }

        private bool Direct(string key) => m_Effects.TryGetValue(key, out var effect) && effect != null;
        private bool Available(string key) => m_Extras.Contains(key) || (Optional(key) && Direct(key));

        // Count only rules whose match would change on this build. Later rules may
        // overwrite a match, so rank only keys that also changed the final appearance.
        private IEnumerable<string> Ranked() => m_Effects.Keys.Where(k => Optional(k) && Direct(k))
            .OrderByDescending(k => m_Changes.TryGetValue(k, out int n) ? n : 0)
            .ThenBy(k => k, StringComparer.Ordinal);

        private void UpdateRows()
        {
            string text = m_Text.Trim();
            m_Visible.Clear();
            if (text.Length != 0)
            {
                // Search is flat so a matching child can stand alone.
                m_Visible.AddRange(m_All.Where(key => key.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    Label(key).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0));
                return;
            }
            var branches = m_All.Where(m_Parents.ContainsKey).ToLookup(k => m_Parents[k]);
            void Append(string key)
            {
                m_Visible.Add(key);
                foreach (string child in branches[key]) Append(child);
            }
            foreach (string key in m_All)
                if (!m_Parents.ContainsKey(key)) Append(key);
        }

        private int Depth(string key)
        {
            int depth = 0;
            if (string.IsNullOrWhiteSpace(m_Text))
                while (m_Parents.TryGetValue(key, out key) && m_Extras.Contains(key)) ++depth;
            return depth;
        }

        private void Filter()
        {
            UpdateRows();
            m_Scroll = Vector2.zero;
            m_Cursor = -1;
        }

        private void ToggleIn(List<string> keys, string key)
        {
            if (keys.Remove(key) || m_Automatic.Contains(key)) return;
            if (Army(key)) keys.RemoveAll(Army);
            keys.Add(key);
        }

        private void Toggle(string key)
        {
            int previous = m_Visible.IndexOf(key);
            if (!m_Extras.Contains(key) && m_Automatic.Contains(key)) return;
            ToggleIn(m_Extras, key);
            Refresh(m_Extras.Contains(key) ? key : null);
            int current = m_Visible.IndexOf(key);
            m_Cursor = current >= 0 ? current : Mathf.Min(previous, m_Visible.Count - 1);
            if (current >= 0 && previous >= 0)
                m_Scroll.y = Mathf.Max(0, m_Scroll.y + (current - previous) * Row);
            m_Changed(m_Extras.ToArray());
        }

        private void Clear()
        {
            if (m_Extras.Count == 0) return;
            m_Extras.Clear();
            m_All.Clear();
            Refresh();
            m_Cursor = -1;
            m_Scroll = Vector2.zero;
            m_Changed(Array.Empty<string>());
        }

        private string Effect(string key) => Direct(key) ? m_Effects[key] : "No current change";

        public override void OnGUI(Rect area)
        {
            var e = Event.current;
            if (e.type == EventType.KeyDown && string.IsNullOrEmpty(Input.compositionString))
            {
                if (e.keyCode == KeyCode.Escape)
                {
                    e.Use();
                    editorWindow.Close();
                    GUIUtility.ExitGUI();
                }
                if ((e.keyCode == KeyCode.DownArrow || e.keyCode == KeyCode.UpArrow) && m_Visible.Count > 0)
                {
                    m_Cursor = Mathf.Clamp(m_Cursor + (e.keyCode == KeyCode.UpArrow ? -1 : 1), 0, m_Visible.Count - 1);
                    m_Reveal = true;
                    e.Use();
                    editorWindow.Repaint();
                }
                else if ((e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) && m_Visible.Count > 0)
                {
                    e.Use();
                    Toggle(m_Visible[Mathf.Max(0, m_Cursor)]);
                    m_Reveal = true;
                    editorWindow.Repaint();
                }
            }

            if (m_Focus) { m_Search.SetFocus(); m_Focus = false; }
            ImGui.Label(new Rect(7, 6, 82, 20), "Conditions", EditorStyles.boldLabel);
            var field = new Rect(89, 7, area.width - 177, 19);
            string text = m_Search.OnGUI(field, m_Text);
            if (m_Text != text)
            {
                m_Text = text;
                Filter();
            }
            if (m_Text.Length == 0)
                ImGui.Label(new Rect(field.x + 16, field.y, field.width - 32, 18), "Search", EditorStyles.centeredGreyMiniLabel);
            ImGui.Label(new Rect(field.xMax + 2, 6, 84, 19), $"{m_Visible.Count:N0} / {m_All.Count:N0}", EditorStyles.centeredGreyMiniLabel);

            var header = new Rect(0, 30, area.width - 16, 20);
            EditorGUI.DrawRect(header, new Color(0, 0, 0, .12f));
            DrawCells(header, "English", m_Japanese ? "日本語" : "Key", "What changes", EditorStyles.miniBoldLabel);
            DrawRows(new Rect(0, 50, area.width, area.height - 88));

            float y = area.yMax - 31;
            using (new EditorGUI.DisabledScope(m_Extras.Count == 0))
                if (ImGui.Button(new Rect(8, y, 76, 23), "Clear")) Clear();
            ImGui.Label(new Rect(94, y + 1, 200, 20), m_Extras.Count + " selected", EditorStyles.miniLabel);
            if (ImGui.Button(new Rect(area.xMax - 94, y, 86, 23), "Close"))
            {
                editorWindow.Close();
                GUIUtility.ExitGUI();
            }
        }

        private void DrawRows(Rect area)
        {
            if (m_Visible.Count == 0)
            {
                string message = string.IsNullOrWhiteSpace(m_Text)
                    ? "No conditions found that change this build." : "No matching conditions for this build.";
                ImGui.Label(area, message, EditorStyles.centeredGreyMiniLabel);
                return;
            }
            if (m_SelectedStyle == null)
            {
                m_SelectedStyle = new GUIStyle(EditorStyles.label);
                m_SelectedStyle.normal.textColor = Color.white;
            }
            var e = Event.current;
            if (m_Reveal && e.type == EventType.Repaint && m_Cursor >= 0)
            {
                m_Scroll.y = Mathf.Clamp(m_Scroll.y, (m_Cursor + 1) * Row - area.height, m_Cursor * Row);
                m_Reveal = false;
            }
            string clicked = null;
            bool inList = area.Contains(e.mousePosition);
            float width = area.width - 16;
            m_Scroll = ImGui.BeginScrollView(area, m_Scroll, new Rect(0, 0, width, m_Visible.Count * Row), false, true);
            int first = Mathf.Max(0, (int)(m_Scroll.y / Row));
            int end = Mathf.Min(m_Visible.Count, first + Mathf.CeilToInt(area.height / Row) + 1);
            for (int i = first; i < end; ++i)
            {
                string key = m_Visible[i];
                bool selected = m_Extras.Contains(key);
                var row = new Rect(0, i * Row, width, Row);
                if (inList && e.type == EventType.MouseDown && e.button == 0 && row.Contains(e.mousePosition))
                {
                    e.Use();
                    clicked = key;
                }
                if (selected) EditorGUI.DrawRect(row, new Color(.16f, .37f, .61f));
                else if ((i & 1) != 0) EditorGUI.DrawRect(row, new Color(0, 0, 0, .05f));
                if (i == m_Cursor)
                    EditorGUI.DrawRect(new Rect(0, row.y, 3, Row), new Color(.33f, .65f, 1f));
                float indent = Mathf.Min(Depth(key), 4) * 16;
                if (e.type == EventType.Repaint)
                {
                    if (indent > 0)
                    {
                        var guide = new Color(.55f, .55f, .55f, .75f);
                        bool continues = i + 1 < m_Visible.Count && Depth(m_Visible[i + 1]) * 16 >= indent;
                        EditorGUI.DrawRect(new Rect(indent - 4, row.y, 1, continues ? Row : 12), guide);
                        EditorGUI.DrawRect(new Rect(indent - 4, row.y + 11, 8, 1), guide);
                    }
                    EditorStyles.toggle.Draw(new Rect(6 + indent, row.y + 2, 18, 19), GUIContent.none, false, false, selected, false);
                }
                DrawCells(row, Label(key), key, Effect(key), selected ? m_SelectedStyle : EditorStyles.label, indent);
            }
            ImGui.EndScrollView();
            if (clicked != null)
            {
                Toggle(clicked);
                editorWindow.Repaint();
            }
        }

        private void DrawCells(Rect row, string english, string key, string effect, GUIStyle style, float indent = 0)
        {
            float x = row.x + 24 + indent;
            float names = row.width - 24 - Mathf.Floor(row.width * .37f);
            void Cell(float width, string value)
            {
                ImGui.Label(new Rect(x + 3, row.y, width - 6, row.height), value, style);
                x += width;
            }
            if (m_English) Cell((m_Japanese ? Mathf.Floor(names * .54f) : names) - indent, m_Japanese && english == key ? "—" : english);
            if (m_Japanese || !m_English) Cell(row.x + 24 + names - x, key);
            Cell(row.xMax - x, effect);
        }
    }
}
