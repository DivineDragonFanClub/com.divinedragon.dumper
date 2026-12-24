using System.Collections.Generic;
using System.Linq;
using App;

namespace DivineDragon.Characters
{
    /// <summary>Find additive ways to make a currently ineffective condition matter.</summary>
    internal sealed class ConditionCombinations
    {
        internal sealed class Option
        {
            internal readonly string[] Missing;
            internal readonly string Effect;

            internal Option(string[] missing, string effect)
            {
                Missing = missing;
                Effect = effect;
            }
        }

        private readonly CharacterRequest m_Request;
        private readonly Dictionary<string, List<string[]>> m_Candidates = new Dictionary<string, List<string[]>>();
        private readonly Dictionary<string, List<Option>> m_Verified = new Dictionary<string, List<Option>>();

        // Index only rules for this build. Different groups must all match, while
        // alternatives inside a group are independent routes, never a bundle.
        internal ConditionCombinations(CharacterRequest request, IEnumerable<string> automatic,
            HashSet<string> selectable, HashSet<string> inactive)
        {
            m_Request = request.Clone();
            var active = new HashSet<string>(automatic.Concat(request.Conditions));
            var targets = new HashSet<string>();
            var missing = new List<List<string>>();
            foreach (var row in StructData<AssetTable>.GetList())
            {
                if (!string.IsNullOrEmpty(row.PresetName) || row.Conditions == null || row.Conditions.Length < 2) continue;
                if (request.Mode != AssetTable.Modes.Common && row.Mode != AssetTable.Modes.Common && row.Mode != request.Mode) continue;

                targets.Clear();
                missing.Clear();
                bool possible = true;
                foreach (string group in row.Conditions)
                {
                    if (string.IsNullOrWhiteSpace(group)) continue;
                    bool satisfied = false;
                    List<string> choices = null;
                    foreach (string part in group.Split('|'))
                    {
                        string key = part.Trim();
                        if (key.Length == 0) continue;
                        if (key[0] == '!')
                        {
                            // A negation tests absence. Never add it or remove a checked key.
                            if (!active.Contains(key.Substring(1))) satisfied = true;
                            continue;
                        }
                        if (inactive.Contains(key)) targets.Add(key);
                        if (active.Contains(key)) satisfied = true;
                        else if (selectable.Contains(key)) (choices ??= new List<string>()).Add(key);
                    }
                    if (satisfied) continue;
                    if (choices == null) { possible = false; break; }
                    missing.Add(choices);
                }
                if (!possible || missing.Count == 0) continue;
                foreach (var target in targets)
                    Collect(target, missing, 0, new List<string>());
            }
            // Add an already effective parent before the options it reveals.
            foreach (var paths in m_Candidates.Values)
                for (int i = 0; i < paths.Count; ++i)
                    paths[i] = paths[i].OrderBy(inactive.Contains).ToArray();
        }

        private void Collect(string target, List<List<string>> groups, int index, List<string> path)
        {
            if (index == groups.Count)
            {
                if (path.Count == 0) return;
                if (!m_Candidates.TryGetValue(target, out var options))
                    m_Candidates[target] = options = new List<string[]>();
                if (!options.Any(other => other.Length == path.Count && other.All(path.Contains)))
                    options.Add(path.ToArray());
                return;
            }
            var group = groups[index];
            if (group.Contains(target) || group.Any(path.Contains))
            {
                Collect(target, groups, index + 1, path);
                return;
            }
            foreach (var key in group)
            {
                path.Add(key);
                Collect(target, groups, index + 1, path);
                path.RemoveAt(path.Count - 1);
            }
        }

        // Compare WITH and WITHOUT the requested condition on the exact same
        // combination. Otherwise the prerequisite's own effects give false positives.
        internal List<Option> For(string target)
        {
            if (!m_Candidates.TryGetValue(target, out var paths)) return null;
            if (m_Verified.TryGetValue(target, out var cached)) return cached;
            var result = new List<Option>();
            var probe = m_Request.Clone();
            var basis = probe.Conditions.Where(k => k != target).ToArray();
            foreach (var path in paths.OrderBy(p => p.Length))
            {
                if (result.Any(earlier => earlier.Missing.All(path.Contains))) continue;
                probe.Conditions = basis.Concat(path).ToArray();
                using (var alone = CharacterExtraction.BuildAppearance(probe, out _, out _))
                {
                    if (alone == null) continue;
                    probe.Conditions = probe.Conditions.Append(target).ToArray();
                    using (var together = CharacterExtraction.BuildAppearance(probe, out _, out _))
                    {
                        if (AssetConditionPicker.ChangedParts(alone, together) == null) continue;
                        // The button previews the entire edit, including any changes
                        // from the prerequisites. Skip combinations that cancel out.
                        using (var current = CharacterExtraction.BuildAppearance(m_Request, out _, out _))
                        {
                            var effect = AssetConditionPicker.ChangedParts(current, together);
                            if (effect != null) result.Add(new Option(path, effect));
                        }
                    }
                }
            }
            return m_Verified[target] = result.Count == 0 ? null : result;
        }
    }
}
