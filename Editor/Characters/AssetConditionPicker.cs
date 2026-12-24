using System;
using System.Collections.Generic;
using System.Linq;
using App;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using ImGui = UnityEngine.GUI;
using Combination = DivineDragon.Characters.ConditionCombinations.Option;

namespace DivineDragon.Characters
{
    /// <summary>Shows the effects of extra flags and reports each edit while the picker stays open.</summary>
    public sealed class AssetConditionPicker : PopupWindowContent
    {
        private static readonly Dictionary<string, string> Labels = new Dictionary<string, string>
        {
            ["女性"] = "Female", ["男性"] = "Male",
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

        private CharacterRequest m_Request;
        private readonly CharacterRequest m_OwnerRequest;
        private readonly Action<string[]> m_Changed;
        private readonly string m_DefaultCondition;
        private readonly Action m_Dismiss, m_Repaint;
        private string m_GenderKey;
        private bool m_EditableGender, m_FitUnchanged;
        private GUIContent m_GenderTooltip;
        private static readonly GUIContent CloseButton = new GUIContent("×", "Close");
        private readonly SearchField m_Search = new SearchField();
        private readonly List<string> m_Extras = new List<string>();
        private readonly Dictionary<string, string> m_Parents = new Dictionary<string, string>();
        private readonly List<string> m_All = new List<string>();
        private readonly List<string> m_Visible = new List<string>();
        private readonly List<string> m_Unchanged = new List<string>();
        // Keep a checked row in place while browsing the lower section.
        private readonly HashSet<string> m_KeepBelow = new HashSet<string>();
        private bool m_ShowUnchanged;
        private int m_Heading = -1;
        private Dictionary<string, int> m_Changes;
        private HashSet<string> m_Automatic;
        private readonly Dictionary<string, string> m_Effects = new Dictionary<string, string>();
        private ConditionCombinations m_Combinations;
        private GUIStyle m_CombinationStyle;
        private readonly Dictionary<string, List<(Rect rect, GUIContent label, Combination option)>> m_Actions =
            new Dictionary<string, List<(Rect, GUIContent, Combination)>>();
        private string m_Text = "";
        private bool m_English, m_Japanese;
        private readonly float m_Width;
        private int m_Cursor = -1;
        private bool m_Focus = true, m_Reveal;
        private GUIStyle m_SelectedStyle, m_Wrapped, m_SelectedWrapped;
        private readonly List<float> m_RowTops = new List<float>();
        private float m_TableWidth, m_HintHeight;
        private float? m_AnchorY;
        private Vector2 m_Scroll;
        private const int Row = 23;
        private static readonly GUIContent UnchangedHint = new GUIContent(
            "These have no effect alone. Try a condition above, or click “With…” to select a combination.");

        public static void Show(Rect anchor, CharacterRequest request, Action<string[]> accept) =>
            Show(anchor, request, accept, true, true);

        public static void Show(Rect anchor, CharacterRequest request, Action<string[]> accept, bool english, bool japanese) =>
            UnityEditor.PopupWindow.Show(anchor, new AssetConditionPicker(request, accept, english, japanese, anchor.width, null));

        /// <summary>Host the list inside an editor window. Pass null for dismiss to keep it visible.</summary>
        public AssetConditionPicker(CharacterRequest request, Action<string[]> accept, bool english, bool japanese,
            float width, string defaultCondition, Action dismiss, Action repaint)
            : this(request, accept, english, japanese, width, defaultCondition)
        {
            m_Dismiss = dismiss;
            m_Repaint = repaint;
            m_FitUnchanged = dismiss == null;
        }

        internal AssetConditionPicker(CharacterRequest request, Action<string[]> accept)
            : this(request, accept, true, true, 548, null) { }

        private AssetConditionPicker(CharacterRequest request, Action<string[]> accept, bool english, bool japanese, float width,
            string defaultCondition)
        {
            m_DefaultCondition = defaultCondition;
            m_Width = Mathf.Clamp(width, 548, 800);
            SetLanguages(english, japanese);
            m_OwnerRequest = request;
            m_Changed = accept;
            Restore(request);
        }

        public void SetLanguages(bool english, bool japanese)
        {
            if (m_English != english || m_Japanese != japanese) m_RowTops.Clear();
            bool reorder = m_English != english && m_Visible.Count != 0;
            m_English = english;
            m_Japanese = japanese;
            if (reorder)
            {
                string cursor = m_Cursor >= 0 ? m_Visible[m_Cursor] : null;
                UpdateRows();
                if (m_Cursor >= 0) m_Cursor = m_Visible.IndexOf(cursor);
            }
        }

        /// <summary>Follow a restored build without sending another edit or resetting the search.</summary>
        public void Restore(CharacterRequest request)
        {
            string gender = request.GetGenderKey();
            m_EditableGender = gender == null && !request.UsesEmblem && !request.UsesPreset &&
                !string.IsNullOrEmpty(request.Pid) && StructData<PersonData>.TryGet(request.Pid)?.Gender == Gender.None;
            var extras = request.Conditions.Where(k => !CharacterRequest.IsGenderKey(k) || m_EditableGender).Distinct().ToArray();
            bool sameBuild = m_Request != null && m_Request.Mode == request.Mode &&
                m_Request.Pid == request.Pid && m_Request.HeroGender == request.HeroGender &&
                m_Request.Jid == request.Jid && m_Request.Iid == request.Iid &&
                m_Request.Gid == request.Gid && m_Request.GodDarkness == request.GodDarkness &&
                m_Request.GodVariant == request.GodVariant;
            if (sameBuild && m_Extras.SequenceEqual(extras)) return;

            string cursor = m_Cursor >= 0 && m_Cursor < m_Visible.Count ? m_Visible[m_Cursor] : null;
            if (!sameBuild) m_KeepBelow.Clear();
            m_Request = request.Clone();
            var added = extras.Except(m_Extras).Take(2).ToArray();
            m_Extras.Clear();
            if (sameBuild && added.Length <= 1)
            {
                // Follow a single checkbox edit in place, retaining its branch and row order.
                m_Extras.AddRange(extras);
                Refresh(added.FirstOrDefault());
            }
            else
            {
                m_All.Clear();
                m_Parents.Clear();
                Replay(extras);
            }
            m_Cursor = cursor == null ? -1 : m_Visible.IndexOf(cursor);
            m_Reveal = false;
        }

        private void Replay(string[] extras)
        {
            // Replay only the saved path, without notifying the owner. An option can be
            // revealed by different choices on different builds.
            Refresh();
            var saved = extras.ToList();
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
            m_Extras.AddRange(extras);
            // Start with checked roots first, then keep the order stable during edits.
            var roots = m_Extras.Where(k => !CharacterRequest.IsGenderKey(k) && !m_Parents.ContainsKey(k)).ToList();
            m_All.RemoveAll(roots.Contains);
            m_All.InsertRange(0, roots);
            UpdateRows();
        }

        // Keep the automatic row out of the editable list, keyboard cursor and saved extras.
        private void UpdateGender()
        {
            m_GenderKey = m_EditableGender ? null : m_Automatic.Contains("女性") ? "女性" : m_Automatic.Contains("男性") ? "男性" : null;
            string dress = m_Automatic.Contains("女装") ? "女装" : m_Automatic.Contains("男装") ? "男装" : null;
            m_GenderTooltip = new GUIContent("", dress == null ? m_GenderKey : m_GenderKey + " · " + dress);
        }

        private void DrawGender(Rect row)
        {
            EditorGUI.DrawRect(row, new Color(.16f, .37f, .61f, .26f));
            using (new EditorGUI.DisabledScope(true))
                ImGui.Toggle(new Rect(row.x + 6, row.y + 2, 18, 19), true, GUIContent.none);
            DrawCells(row, Label(m_GenderKey), m_GenderKey, m_Request.UsesEmblem ? "From Emblem" : "From Person", EditorStyles.label);
            ImGui.Label(row, m_GenderTooltip, GUIStyle.none);
        }

        // Only a standalone popup receives OnOpen. The inline viewer supplies the
        // current request via Restore after reading the slot from Unity.
        public override void OnOpen() => Undo.undoRedoPerformed += RestoreOwner;
        public override void OnClose() => Undo.undoRedoPerformed -= RestoreOwner;
        private void RestoreOwner()
        {
            Restore(m_OwnerRequest);
            RefreshView();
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
            return string.Join(", ", keys.Select(Label));
        }

        // A change in matching rows can be overwritten by a later rule. Compare the final
        // appearance in the same way as the viewer. Never build all the ID combinations.
        internal static string ChangedParts(Combat.CharacterAppearance a, Combat.CharacterAppearance b)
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
            return parts.Count == 0 ? null : string.Join(", ", parts);
        }

        private static bool Optional(string key) => !key.Contains("_") && !Derived.Contains(key) &&
            !key.EndsWith("スタイル", StringComparison.Ordinal);

        private void CompareChoices()
        {
            var request = m_Request.Clone();
            using (var current = CharacterExtraction.BuildAppearance(request, out _, out _))
            {
                if (current == null) return;
                // Army colors also affect filename substitution outside the rule list.
                var candidates = m_Changes.Keys.Where(Optional);
                if (m_EditableGender) candidates = candidates.Concat(new[] { "男性", "女性" });
                foreach (string key in candidates.Concat(m_Extras).Concat(new[] { "赤軍", "緑軍" }).Distinct())
                {
                    if (m_Automatic.Contains(key) && !CharacterRequest.IsGenderKey(key)) continue;
                    // Adding a key that flips no rule cannot affect the result. Removing
                    // a checked key and changing army colors still require a real query.
                    if (!Army(key) && !CharacterRequest.IsGenderKey(key) && !m_Extras.Contains(key) && m_Changes[key] == 0)
                    {
                        m_Effects[key] = null;
                        continue;
                    }
                    var alternate = new List<string>(m_Extras);
                    ToggleIn(alternate, key);
                    request.Conditions = alternate.ToArray();
                    using (var other = CharacterExtraction.BuildAppearance(request, out _, out _))
                        if (other != null) m_Effects[key] = ChangedParts(current, other);
                }
            }
        }

        private static bool Army(string key) => key == "赤軍" || key == "緑軍";

        private void Refresh(string revealedBy = null)
        {
            m_Request.Conditions = m_Extras.ToArray();
            string[] automatic;
            bool canCompare;
            if (m_Request.UsesEmblem)
            {
                var god = StructData<GodData>.TryGet(m_Request.Gid);
                m_Changes = AssetTable.InspectGodConditions(m_Request.Mode, god, m_Request.Conditions, out automatic,
                    m_Request.GodDarkness, m_Request.GodVariant);
                canCompare = god != null;
            }
            else
            {
                var person = StructData<PersonData>.TryGet(m_Request.Pid);
                string jid = string.IsNullOrEmpty(m_Request.Jid) ? person?.Jid : m_Request.Jid;
                var job = string.IsNullOrEmpty(jid) ? null : StructData<JobData>.TryGet(jid);
                var weapon = string.IsNullOrEmpty(m_Request.Iid) ? null : StructData<ItemData>.TryGet(m_Request.Iid);
                m_Changes = AssetTable.InspectConditions(m_Request.Mode, person, job, weapon, m_Request.Conditions,
                    out automatic, m_Request.CreateEdit(person));
                canCompare = person != null && (m_Request.GenderFor(person) == Gender.Female || job?.Flag?.Test(JobData.Flags.FemaleOnly) != true);
            }
            m_Automatic = new HashSet<string>(automatic);
            UpdateGender();
            m_Combinations = null;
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
                if (CharacterRequest.IsGenderKey(key) || !known.Add(key)) continue;
                m_All.Add(key);
                if (group) m_Parents[key] = revealedBy;
            }

            // Only the effective choices participate in the reveal tree. A hidden
            // key can become a child on the very next edit (e.g. Engage attack).
            m_Unchanged.Clear();
            m_Unchanged.AddRange(m_Effects.Keys.Where(k => !known.Contains(k) && Optional(k) && !Direct(k)));
            m_KeepBelow.RemoveWhere(k => !m_Extras.Contains(k) || Direct(k) ||
                m_Parents.ContainsKey(k) || m_Parents.ContainsValue(k));
            UpdateRows();
        }

        private bool Direct(string key) => m_Effects.TryGetValue(key, out var effect) && effect != null;
        // Keep the viewer default accessible even if it has no effect on this build.
        private bool Offered(string key) => Optional(key) &&
            (Direct(key) || (key == m_DefaultCondition && m_Effects.ContainsKey(key)));
        private bool Available(string key) => m_Extras.Contains(key) || Offered(key);

        private IEnumerable<string> Ranked() => m_Effects.Keys.Where(Offered)
            .OrderByDescending(k => k == m_DefaultCondition)
            .ThenByDescending(k => m_Changes.TryGetValue(k, out int n) ? n : 0)
            .ThenBy(k => k, StringComparer.Ordinal);

        private static bool Matches(string key, string text) =>
            key.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
            Label(key).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;

        private void UpdateRows()
        {
            string text = m_Text.Trim();
            m_Visible.Clear();
            m_RowTops.Clear();
            m_AnchorY = null;
            m_Heading = -1;
            if (m_EditableGender)
            {
                if (Matches("男性", text)) m_Visible.Add("男性");
                if (Matches("女性", text)) m_Visible.Add("女性");
            }
            if (text.Length != 0)
            {
                // Search both groups even when the bottom section is collapsed.
                m_Visible.AddRange(m_All.Where(key => Matches(key, text)));
                m_Visible.AddRange(SortedUnchanged(m_Unchanged.Where(key => Matches(key, text))));
                return;
            }
            var branches = m_All.Where(m_Parents.ContainsKey).ToLookup(k => m_Parents[k]);
            void Append(string key)
            {
                m_Visible.Add(key);
                foreach (string child in branches[key]) Append(child);
            }
            foreach (string key in m_All)
                if (!m_Parents.ContainsKey(key) && !m_KeepBelow.Contains(key)) Append(key);

            if (m_Unchanged.Count + m_KeepBelow.Count == 0) return;
            m_Heading = m_Visible.Count;
            m_Visible.Add(null); // Keyboard-navigable heading, never a condition.
            if (m_ShowUnchanged)
                m_Visible.AddRange(SortedUnchanged(m_Unchanged.Concat(m_KeepBelow)));
        }

        private IEnumerable<string> SortedUnchanged(IEnumerable<string> keys) =>
            keys.OrderBy(k => m_English ? Label(k) : k, StringComparer.OrdinalIgnoreCase)
                .ThenBy(k => k, StringComparer.Ordinal);

        private int Depth(string key)
        {
            int depth = 0;
            if (key != null && string.IsNullOrWhiteSpace(m_Text))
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
            if (keys.Remove(key)) return;
            if (m_EditableGender && CharacterRequest.IsGenderKey(key))
            {
                keys.RemoveAll(CharacterRequest.IsGenderKey);
                keys.Insert(0, key);
                return;
            }
            if (m_Automatic.Contains(key)) return;
            if (Army(key)) keys.RemoveAll(Army);
            keys.Add(key);
        }

        private void ActivateRow(int index)
        {
            if (index != m_Heading)
            {
                Toggle(m_Visible[index]);
                return;
            }

            m_FitUnchanged = false; // Explicit open or close takes precedence over available space.
            m_ShowUnchanged = !m_ShowUnchanged;
            m_KeepBelow.Clear();
            UpdateRows();
            m_Cursor = m_Heading;
            m_Reveal = true;
        }

        private void Toggle(string key)
        {
            if (key == null || key == m_GenderKey || (!m_Extras.Contains(key) && m_Automatic.Contains(key))) return;
            int previous = m_Visible.IndexOf(key);
            float? anchor = previous >= 0 && previous < m_RowTops.Count
                ? m_RowTops[previous] - m_Scroll.y : (float?)null;
            if (m_Heading >= 0 && previous > m_Heading) m_KeepBelow.Add(key);
            ToggleIn(m_Extras, key);
            Refresh(m_Extras.Contains(key) ? key : null);
            int current = m_Visible.IndexOf(key);
            m_Cursor = current >= 0 ? current : Mathf.Min(previous, m_Visible.Count - 1);
            // Other rows can gain or lose lines when their effects change.
            if (current >= 0) m_AnchorY = anchor;
            if (m_Repaint != null) m_Focus = true;
            m_Changed(m_Extras.ToArray());
        }

        private bool HasDefault => !string.IsNullOrEmpty(m_DefaultCondition);
        private bool AtDefault => m_Extras.Count == 1 && m_Extras[0] == m_DefaultCondition;

        private void Clear()
        {
            if (m_Extras.Count != 0) ReplaceConditions(null);
        }

        private void ResetConditions()
        {
            if (HasDefault && !AtDefault) ReplaceConditions(m_DefaultCondition);
        }

        private void ReplaceConditions(string key)
        {
            m_Extras.Clear();
            if (key != null) m_Extras.Add(key);
            m_Parents.Clear();
            m_All.Clear();
            Refresh();
            m_Cursor = -1;
            m_Scroll = Vector2.zero;
            m_Changed(m_Extras.ToArray());
        }

        private string Effect(string key) => Direct(key) ? m_Effects[key] : "No current change";

        private void Dismiss()
        {
            if (m_Dismiss != null) { m_Dismiss(); return; }
            editorWindow.Close();
            GUIUtility.ExitGUI();
        }

        private void RefreshView()
        {
            if (m_Repaint != null) m_Repaint();
            else editorWindow?.Repaint();
        }

        public override void OnGUI(Rect area)
        {
            var e = Event.current;
            if (e.type == EventType.KeyDown && string.IsNullOrEmpty(Input.compositionString))
            {
                if (e.keyCode == KeyCode.Escape && (m_Dismiss != null || editorWindow != null))
                {
                    e.Use();
                    Dismiss();
                    return;
                }
                if ((e.keyCode == KeyCode.DownArrow || e.keyCode == KeyCode.UpArrow) && m_Visible.Count > 0)
                {
                    m_Cursor = Mathf.Clamp(m_Cursor + (e.keyCode == KeyCode.UpArrow ? -1 : 1), 0, m_Visible.Count - 1);
                    m_Reveal = true;
                    e.Use();
                    RefreshView();
                }
                else if ((e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) && m_Visible.Count > 0)
                {
                    e.Use();
                    ActivateRow(Mathf.Max(0, m_Cursor));
                    m_Reveal = true;
                    RefreshView();
                }
            }

            if (m_Focus) { m_Search.SetFocus(); m_Focus = false; }
            ImGui.Label(new Rect(7, 6, 82, 20), "Conditions", EditorStyles.boldLabel);
            bool showClose = HasDefault && m_Dismiss != null;
            var field = new Rect(89, 7, area.width - 177 - (showClose ? 26 : 0), 19);
            string text = m_Search.OnGUI(field, m_Text);
            if (m_Text != text)
            {
                m_Text = text;
                Filter();
            }
            if (m_Text.Length == 0)
                ImGui.Label(new Rect(field.x + 16, field.y, field.width - 32, 18), "Search", EditorStyles.centeredGreyMiniLabel);
            bool showGender = m_GenderKey != null && Matches(m_GenderKey, m_Text.Trim());
            DrawTable(new Rect(0, 30, area.width, area.height - 68), showGender);
            int shown = m_Visible.Count - (m_Heading >= 0 ? 1 : 0) + (showGender ? 1 : 0);
            int total = m_All.Count + m_Unchanged.Count + (m_EditableGender ? 2 : m_GenderKey != null ? 1 : 0);
            ImGui.Label(new Rect(field.xMax + 2, 6, 84, 19), $"{shown:N0} / {total:N0}", EditorStyles.centeredGreyMiniLabel);

            if (showClose && ImGui.Button(new Rect(area.xMax - 26, 7, 20, 19), CloseButton, EditorStyles.miniButton))
            {
                Dismiss();
                return;
            }

            DrawFooter(area);
        }

        private void DrawFooter(Rect area)
        {
            float y = area.yMax - 31;
            using (new EditorGUI.DisabledScope(m_Extras.Count == 0))
                if (ImGui.Button(new Rect(8, y, 76, 23), "Clear")) Clear();
            if (HasDefault)
            {
                using (new EditorGUI.DisabledScope(AtDefault))
                    if (ImGui.Button(new Rect(90, y, 76, 23), "Reset")) ResetConditions();
            }
            if (!HasDefault && (m_Dismiss != null || editorWindow != null) && ImGui.Button(new Rect(area.xMax - 94, y, 86, 23), "Close"))
            {
                Dismiss();
                return;
            }
        }

        private void DrawTable(Rect area, bool showGender)
        {
            var header = new Rect(area.x, area.y, area.width - 16, 20);
            EditorGUI.DrawRect(header, new Color(0, 0, 0, .12f));
            bool both = m_English && m_Japanese;
            DrawCells(header, both ? "English" : "Name", both ? "日本語" : m_Japanese ? "Name" : "Key",
                "What changes", EditorStyles.miniBoldLabel);
            DrawRows(new Rect(area.x, header.yMax, area.width, area.yMax - header.yMax), showGender);
        }

        // Leave room for both names when bilingual. A single name leaves up to
        // half of the table for the complete list of changes.
        private float EffectsWidth(float width) => Mathf.Floor(
            Mathf.Clamp(width - (m_English && m_Japanese ? 376 : 208), width * .37f, width * .5f));

        private List<Combination> Combinations(string key)
        {
            if (key == null || key == m_DefaultCondition || !Optional(key) || Army(key) ||
                !m_Effects.TryGetValue(key, out var effect) || effect != null) return null;
            if (m_Combinations == null)
            {
                // A shortcut may add optional flags, never IDs, automatic flags or
                // mutually exclusive army colors. Verify only rows being shown.
                var selectable = new HashSet<string>(m_Effects.Keys.Where(k => Optional(k) && !Army(k)));
                var inactive = new HashSet<string>(selectable.Where(k => !Direct(k)));
                m_Combinations = new ConditionCombinations(m_Request, m_Automatic, selectable, inactive);
            }
            return m_Combinations.For(key);
        }

        private void ApplyCombination(string key, Combination option)
        {
            // Rebuild branches in selection order but send just one edit to Unity.
            // In particular, restoring a parent must not uncheck its child.
            if (Combinations(key)?.Contains(option) != true) return;
            foreach (string add in option.Missing.Concat(new[] { key }))
            {
                if (m_Extras.Contains(add)) continue;
                m_Extras.Add(add);
                Refresh(add);
            }
            // A checked result found through search may never have appeared
            // beneath its prerequisite. Link the leaf when we activate it.
            if (!m_Parents.ContainsKey(key) && !m_Parents.ContainsValue(key))
            {
                m_Parents[key] = option.Missing.Last();
                UpdateRows();
            }
            m_Cursor = m_Visible.IndexOf(key);
            m_Reveal = true;
            if (m_Repaint != null) m_Focus = true;
            m_Changed(m_Extras.ToArray());
        }

        private float MeasureActions(string key, List<Combination> options, float textWidth)
        {
            var actions = new List<(Rect, GUIContent, Combination)>();
            m_Actions[key] = actions;
            float y = Row;
            float x = 6 + (Mathf.Min(Depth(key), 4) + 1) * 16;
            float maxWidth = Mathf.Max(1, m_TableWidth - textWidth - 10 - x);
            string verb = m_Extras.Contains(key) ? "Add " : "With ";
            foreach (var option in options)
            {
                string names = string.Join(", ", option.Missing.Select(k => $"\"{(m_English ? Label(k) : k)}\""));
                var label = new GUIContent(verb + names);
                float w = Mathf.Min(maxWidth, Mathf.Ceil(m_CombinationStyle.CalcSize(label).x) + 6);
                float h = Mathf.Max(Row - 4, Mathf.Ceil(m_CombinationStyle.CalcHeight(label, w)));
                h = Mathf.Max(h, Mathf.Ceil(m_Wrapped.CalcHeight(new GUIContent(option.Effect), textWidth)));
                actions.Add((new Rect(x, y + 2, w, h), label, option));
                y += h + 4;
            }
            return y;
        }

        private string RowEffect(int i)
        {
            string key = m_Visible[i];
            if (m_Actions.ContainsKey(key) && m_Extras.Contains(key)) return "Inactive";
            return m_Heading >= 0 && i > m_Heading ? "" : Effect(key);
        }

        private void MeasureRows(float width, bool showGender)
        {
            float first = showGender ? Row : 0;
            if (m_RowTops.Count != 0 && m_TableWidth == width && m_RowTops[0] == first) return;
            m_TableWidth = width;
            m_HintHeight = m_Heading >= 0 && (m_ShowUnchanged || m_FitUnchanged)
                ? Mathf.Max(Row, Mathf.Ceil(EditorStyles.wordWrappedMiniLabel.CalcHeight(UnchangedHint, Mathf.Max(1, width - 32))) + 5)
                : 0;
            float textWidth = Mathf.Max(1, EffectsWidth(width) - 6);
            var content = new GUIContent();
            m_Actions.Clear();
            m_RowTops.Clear();
            // Keep the automatic gender out of keyboard navigation while letting it scroll.
            m_RowTops.Add(first);
            for (int i = 0; i < m_Visible.Count; ++i)
            {
                float height = Row;
                if (i == m_Heading && m_ShowUnchanged) height += m_HintHeight;
                else if (Combinations(m_Visible[i]) is List<Combination> options)
                    height = MeasureActions(m_Visible[i], options, textWidth);
                else if (m_Heading < 0 || i < m_Heading)
                {
                    content.text = RowEffect(i);
                    height = Mathf.Max(Row, Mathf.Ceil(m_Wrapped.CalcHeight(content, textWidth)) + 4);
                }
                m_RowTops.Add(m_RowTops[i] + height);
            }
        }

        private void DrawRows(Rect area, bool showGender)
        {
            if (m_Visible.Count == 0 && !showGender)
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
                m_Wrapped = new GUIStyle(EditorStyles.label) { wordWrap = true };
                m_SelectedWrapped = new GUIStyle(m_SelectedStyle) { wordWrap = true };
                m_CombinationStyle = new GUIStyle(EditorStyles.miniButton) { wordWrap = true, fixedHeight = 0 };
            }
            var e = Event.current;
            float width = area.width - 16;
            MeasureRows(width, showGender);
            // Use extra divider space only when the heading, hint and a whole
            // additional choice fit. Never hide the row being edited below.
            if (m_FitUnchanged && m_Heading >= 0 && m_Cursor <= m_Heading && m_KeepBelow.Count == 0)
            {
                bool fit = area.height >= m_RowTops[m_Heading] + Row + m_HintHeight + Row;
                if (fit != m_ShowUnchanged)
                {
                    m_ShowUnchanged = fit;
                    UpdateRows();
                    MeasureRows(width, showGender);
                }
            }
            if (m_AnchorY.HasValue)
            {
                m_Scroll.y = Mathf.Max(0, m_RowTops[m_Cursor] - m_AnchorY.Value);
                m_AnchorY = null;
            }
            if (m_Reveal && e.type == EventType.Repaint && m_Cursor >= 0)
            {
                // If the heading is the last visible row, reveal a few new choices
                // on expansion without jumping to the beginning of the list.
                int last = m_ShowUnchanged && m_Cursor == m_Heading
                    ? Mathf.Min(m_Cursor + 3, m_Visible.Count - 1) : m_Cursor;
                float top = m_RowTops[m_Cursor];
                m_Scroll.y = Mathf.Clamp(m_Scroll.y, Mathf.Min(top, m_RowTops[last + 1] - area.height), top);
                m_Reveal = false;
            }
            // Capture the pointer before entering the scroll view. The hint belongs
            // to the heading and is never a selectable row or a keyboard stop.
            bool click = ImGui.enabled && GUIUtility.hotControl == 0 && e.type == EventType.MouseDown &&
                e.button == 0 && area.Contains(e.mousePosition);
            var mouse = e.mousePosition - area.position;
            int clicked = -1;
            Combination chosen = null;
            var content = new Rect(0, 0, width, m_RowTops[m_Visible.Count]);
            using (var scroll = new ImGui.ScrollViewScope(area, m_Scroll, content, false, true))
            {
                m_Scroll = scroll.scrollPosition;
                mouse += m_Scroll;
                if (showGender) DrawGender(new Rect(0, 0, width, Row));
                for (int i = 0; i < m_Visible.Count && m_RowTops[i] < m_Scroll.y + area.height; ++i)
                {
                    if (m_RowTops[i + 1] <= m_Scroll.y) continue;
                    float height = i == m_Heading ? Row : m_RowTops[i + 1] - m_RowTops[i];
                    var row = new Rect(0, m_RowTops[i], width, height);
                    string key = m_Visible[i];
                    if (key != null && m_Actions.TryGetValue(key, out var actions))
                    {
                        // The parent remains a normal checkbox. Only the indented
                        // buttons beneath it can select multiple conditions.
                        row.height = Row;
                        var option = DrawActions(row, actions, mouse, click);
                        if (option != null)
                        {
                            clicked = i;
                            chosen = option;
                        }
                    }
                    DrawRow(row, i);
                    if (click && row.Contains(mouse) && e.type != EventType.Used)
                    {
                        clicked = i;
                        e.Use();
                    }
                }
            }
            if (clicked >= 0)
            {
                if (chosen != null) ApplyCombination(m_Visible[clicked], chosen);
                else ActivateRow(clicked);
                RefreshView();
            }
        }

        private Combination DrawActions(Rect row, List<(Rect rect, GUIContent label, Combination option)> actions,
            Vector2 mouse, bool click)
        {
            var e = Event.current;
            float width = row.width;
            for (int j = 0; j < actions.Count; ++j)
            {
                var action = actions[j];
                var button = action.rect;
                button.y += row.y;
                var guide = new Color(.55f, .55f, .55f, .75f);
                float middle = Mathf.Floor(button.center.y);
                float end = j + 1 < actions.Count ? button.yMax + 2 : middle + 1;
                EditorGUI.DrawRect(new Rect(button.x - 10, button.y - 2, 1, end - button.y + 2), guide);
                EditorGUI.DrawRect(new Rect(button.x - 10, middle, 8, 1), guide);
                // Use the same scroll-adjusted hit test as the checkbox.
                // The button is part of the row and never takes search focus.
                bool over = button.Contains(mouse);
                if (e.type == EventType.Repaint)
                    m_CombinationStyle.Draw(button, action.label, over, false, false, false);
                if (click && over && e.type != EventType.Used)
                {
                    e.Use();
                    return action.option;
                }
                float changes = EffectsWidth(width);
                ImGui.Label(new Rect(width - changes + 3, button.y, changes - 6, button.height),
                    action.option.Effect, m_Wrapped);
            }
            return null;
        }

        private void DrawRow(Rect row, int i)
        {
            var e = Event.current;
            string key = m_Visible[i];
            bool selected = m_Extras.Contains(key);
            if (i == m_Heading) EditorGUI.DrawRect(row, new Color(0, 0, 0, .12f));
            else if (selected) EditorGUI.DrawRect(row, new Color(.16f, .37f, .61f));
            else if ((i & 1) != 0) EditorGUI.DrawRect(row, new Color(0, 0, 0, .05f));
            if (i == m_Cursor)
                EditorGUI.DrawRect(new Rect(0, row.y, 3, row.height), new Color(.33f, .65f, 1f));
            if (i == m_Heading)
            {
                string arrow = m_ShowUnchanged ? "▼" : "▶";
                ImGui.Label(new Rect(6, row.y, row.width - 6, Row),
                    $"{arrow}  No current change ({m_Unchanged.Count + m_KeepBelow.Count})", EditorStyles.miniBoldLabel);
                if (m_ShowUnchanged)
                    ImGui.Label(new Rect(24, row.yMax + 2, row.width - 32, m_HintHeight - 2),
                        UnchangedHint, EditorStyles.wordWrappedMiniLabel);
                return;
            }

            float indent = Mathf.Min(Depth(key), 4) * 16;
            if (e.type == EventType.Repaint)
            {
                float middle = Mathf.Floor(row.height / 2);
                if (indent > 0)
                {
                    var guide = new Color(.55f, .55f, .55f, .75f);
                    bool continues = i + 1 < m_Visible.Count && Depth(m_Visible[i + 1]) * 16 >= indent;
                    EditorGUI.DrawRect(new Rect(indent - 4, row.y, 1, continues ? row.height : middle + 1), guide);
                    EditorGUI.DrawRect(new Rect(indent - 4, row.y + middle, 8, 1), guide);
                }
                EditorStyles.toggle.Draw(new Rect(6 + indent, row.y + middle - 9, 18, 19), GUIContent.none, false, false, selected, false);
            }
            DrawCells(row, Label(key), key, RowEffect(i), selected ? m_SelectedStyle : EditorStyles.label,
                indent, selected ? m_SelectedWrapped : m_Wrapped);
        }

        private void DrawCells(Rect row, string english, string key, string effect, GUIStyle style,
            float indent = 0, GUIStyle effectStyle = null)
        {
            float x = row.x + 24 + indent;
            float names = row.width - 24 - EffectsWidth(row.width);
            void Cell(float width, string value, bool primary = false)
            {
                var rect = new Rect(x + 3, row.y, width - 6, row.height);
                ImGui.Label(rect, value, style);
                if (primary && key == m_DefaultCondition)
                {
                    rect.xMin += Mathf.Ceil(style.CalcSize(new GUIContent(value)).x);
                    var note = new GUIContent("(Combat Viewer default)");
                    if (EditorStyles.miniLabel.CalcSize(note).x > rect.width) note.text = "(default)";
                    if (EditorStyles.miniLabel.CalcSize(note).x <= rect.width)
                        ImGui.Label(rect, note, EditorStyles.miniLabel);
                }
                x += width;
            }
            if (m_English) Cell((m_Japanese ? Mathf.Floor(names * .54f) : names) - indent, m_Japanese && english == key ? "—" : english, true);
            if (m_Japanese || !m_English) Cell(row.x + 24 + names - x, key, !m_English);
            ImGui.Label(new Rect(x + 3, row.y, row.xMax - x - 6, row.height), effect, effectStyle ?? style);
        }
    }
}
