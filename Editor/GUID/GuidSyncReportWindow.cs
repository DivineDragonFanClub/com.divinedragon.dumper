using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using DivineDragon.GUI.Settings;

namespace DivineDragon
{
    /// Visualizes the results of a GUID sync operation; verify by inspecting the assets themselves.
    public class GuidSyncReportWindow : EditorWindow
    {
        private static readonly Color OldColor = new Color(0.3f, 0.15f, 0.15f, 0.2f);
        private static readonly Color NewColor = new Color(0.15f, 0.3f, 0.15f, 0.2f);
        private static readonly Color HoverColor = new Color(0.6f, 0.8f, 1f);
        private static readonly Color Gray = new Color(0.7f, 0.7f, 0.7f);
        private static readonly Color FixedColor = new Color(0.6f, 1f, 0.6f);
        private static readonly Color FixedTextColor = new Color(0.7f, 0.95f, 0.7f);
        private static readonly Dictionary<string, string> _findAssetsByNameCache = new Dictionary<string, string>(StringComparer.Ordinal);

        [SerializeField] private GuidSyncReport _report;
        [SerializeField] private string _reportPath;
        [SerializeField] private string _reportDirectory;
        private ScrollView _scrollView;

        private static string ProjectRoot => Path.GetDirectoryName(Application.dataPath);

        [MenuItem("Divine Dragon/Dumper/Open GUID Sync Report... (Dev Only)", priority = 2000)]
        public static void OpenReportFromFile()
        {
            var path = EditorUtility.OpenFilePanel("Select GUID Sync Report", GetDefaultReportDirectory(), "json");
            if (string.IsNullOrEmpty(path))
                return;

            try
            {
                var restored = GuidSyncReport.FromJson(File.ReadAllText(path));
                if (restored == null)
                    Debug.LogWarning($"Selected file is not a valid GUID sync report: {path}");
                else
                    ShowReport(restored, path, Path.GetDirectoryName(path));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Failed to open GUID sync report: {ex.Message}");
            }
        }

        [MenuItem("Divine Dragon/Dumper/Open GUID Sync Report... (Dev Only)", true)]
        private static bool ValidateOpenReportFromFile() => DivineRipperSettingsProvider.IsSyncDevModeEnabled;

        public static void HandleReport(GuidSyncReport report, string exportDirectory, bool syncDevModeEnabled)
        {
            if (report == null)
                Debug.LogWarning("HandleReport called with null report");
            else if (syncDevModeEnabled)
                ShowReport(report, null, exportDirectory);
        }

        // A null path means "persist the report next to the export and use that file".
        private static void ShowReport(GuidSyncReport report, string path, string directory)
        {
            var window = GetWindow<GuidSyncReportWindow>("GUID Sync Report");
            window._report = report;
            window._reportDirectory = directory;
            window._reportPath = path ?? window.PersistReportToDisk(report);
            window.minSize = new Vector2(600, 500);
            window.Show();
            window.RefreshUI();
        }

        // The report itself isn't Unity-serializable, so reload it from disk after a domain reload.
        private void OnEnable()
        {
            if (_report != null || string.IsNullOrEmpty(_reportPath) || !File.Exists(_reportPath))
                return;

            try
            {
                var restored = GuidSyncReport.FromJson(File.ReadAllText(_reportPath));
                if (restored == null)
                    return;

                _report = restored;
                _reportDirectory = Path.GetDirectoryName(_reportPath);
                _reportPath = PersistReportToDisk(_report);
                if (rootVisualElement.childCount > 0)
                    RefreshUI();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Failed to reload GUID sync report: {ex.Message}");
            }
        }

        private void CreateGUI() => RefreshUI();

        private void RefreshUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingTop = root.style.paddingBottom = root.style.paddingLeft = root.style.paddingRight = 10;
            root.Add(Styled(MakeLabel("GUID Synchronization Report", 18, true), s => s.marginBottom = 10));

            if (_report == null)
            {
                root.Add(Styled(MakeLabel("No report data available.", 14), s => s.opacity = 0.6f));
                AddCloseButton(root);
                return;
            }

            var summary = Styled(new VisualElement(), s =>
            {
                Box(s, new Color(0.2f, 0.2f, 0.2f, 0.3f), 14, 18, 6);
                s.marginBottom = 22;
                s.alignItems = Align.FlexStart;
                s.flexShrink = 0;
            });
            summary.Add(Styled(MakeLabel("Summary", 14, true), s => s.marginBottom = 5));
            summary.Add(Styled(new Label(_report.SummaryText ?? "No summary available"), s =>
            {
                s.whiteSpace = WhiteSpace.Normal;
                s.marginTop = 6;
                s.marginBottom = 8;
            }));
            root.Add(summary);

            root.Add(Styled(new Button(RevealJsonReport) { text = "Show JSON Report" }, s =>
            {
                s.minWidth = 190;
                s.height = 26;
                s.alignSelf = Align.FlexStart;
                s.paddingLeft = s.paddingRight = 10;
                s.marginLeft = 2;
                s.marginTop = 6;
                s.marginBottom = 18;
            }));

            AddTimingSection(root);

            _scrollView = Styled(new ScrollView(), s => s.flexGrow = 1);
            root.Add(_scrollView);
            PopulateReport();

            AddCloseButton(root);
        }

        private void AddCloseButton(VisualElement root)
        {
            var row = Styled(new VisualElement(), s =>
            {
                s.flexDirection = FlexDirection.Row;
                s.justifyContent = Justify.FlexEnd;
                s.marginTop = 10;
            });
            row.Add(Styled(new Button(Close) { text = "Close" }, s => s.width = 100));
            root.Add(row);
        }

        private void RevealJsonReport()
        {
            var path = _reportPath;
            if (path == null)
            {
                var directory = ResolveReportDirectory();
                path = Path.Combine(directory, DetermineReportFileName(directory));
            }

            if (File.Exists(path))
                EditorUtility.RevealInFinder(path);
            else
                Debug.LogWarning("No persisted GUID sync report found to reveal.");
        }

        private string PersistReportToDisk(GuidSyncReport report)
        {
            string path;
            try
            {
                var directory = ResolveReportDirectory();
                path = Path.Combine(directory, DetermineReportFileName(directory));
                Directory.CreateDirectory(directory);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Failed to prepare GUID sync report directory: {ex.Message}");
                return null;
            }

            Task.Run(() =>
            {
                try
                {
                    File.WriteAllText(path, report.ToJson());
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"Failed to persist GUID sync report: {ex.Message}");
                }
            });
            return path;
        }

        private static string ExistingDirectory(string path) => !string.IsNullOrEmpty(path) && Directory.Exists(path) ? path : null;

        private string ResolveReportDirectory()
        {
            try
            {
                var existing = ExistingDirectory(_reportDirectory) ?? ExistingDirectory(DivineRipperWindow.GetLastExportPath());
                if (existing != null)
                    return existing;

                if (DivineRipperSettingsProvider.IsSyncDevModeEnabled)
                {
                    var exports = Path.Combine(ProjectRoot, "AssetRipperExports");
                    Directory.CreateDirectory(exports);
                    return exports;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Failed to determine AssetRipperExports report directory: {ex.Message}");
            }

            var fallback = Path.Combine(Path.GetTempPath(), "GuidSyncReports");
            Directory.CreateDirectory(fallback);
            return fallback;
        }

        private static string DetermineReportFileName(string directory)
        {
            try
            {
                var dirName = Path.GetFileName(Path.GetFullPath(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
                if (!string.IsNullOrEmpty(dirName))
                    return $"GuidSyncReport_{dirName}.json";
            }
            catch
            {
                // fall back to the default name
            }
            return "GuidSyncReport.json";
        }

        private static string GetDefaultReportDirectory() =>
            ExistingDirectory(DivineRipperWindow.GetLastExportPath())
            ?? ExistingDirectory(Path.Combine(ProjectRoot, "AssetRipperExports"))
            ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        private void PopulateReport()
        {
            var r = _report;

            if (r.NewFilesImported.Count > 0)
                CreateNewFilesSection();

            if (r.Mappings.Count > 0 || r.FileIdRemappings.Count > 0)
                CreateRemappedFilesSection();

            if (r.ScriptGuidRemappings.Count > 0)
                CreateScriptRemappingsSection();

            if (r.SkippedFiles.Count > 0)
            {
                var list = AddListSection($"Files Skipped ({r.SkippedFiles.Count})", new Color(0.3f, 0.3f, 0.2f, 0.1f));
                foreach (var file in r.SkippedFiles)
                    list.Add(Styled(Link($"- {file}", file, new Color(1f, 1f, 0.5f)), s => { s.marginLeft = 5; s.marginBottom = 3; }));
            }

            if (r.DuplicateShaders.Count > 0)
            {
                var list = AddListSection($"Duplicate Shaders Skipped ({r.DuplicateShaders.Count})",
                    new Color(0.3f, 0.25f, 0.1f, 0.15f), new Color(1f, 0.8f, 0.4f));
                foreach (var file in r.DuplicateShaders.OrderBy(f => f))
                    list.Add(Styled(Link(file, file), s => s.marginBottom = 2));
            }

            if (r.DuplicateAssemblies.Count > 0)
            {
                var list = AddListSection($"Duplicate Assemblies Skipped ({r.DuplicateAssemblies.Count})",
                    new Color(0.35f, 0.2f, 0.1f, 0.15f), new Color(1f, 0.6f, 0.3f));
                foreach (var info in r.DuplicateAssemblies.OrderBy(a => a.AssemblyName))
                {
                    var entry = Styled(new VisualElement(), s => s.marginBottom = 5);
                    entry.Add(Styled(MakeLabel($"Assembly: {info.AssemblyName}", bold: true), s => s.marginBottom = 2));
                    entry.Add(Styled(new Label($"  Folder: {info.FolderPath}"), s => { s.opacity = 0.8f; s.marginLeft = 10; }));
                    list.Add(entry);
                }
            }

            if (r.OrphanReferences.Count > 0)
                CreateOrphanReferencesSection();
        }

        private VisualElement AddSection()
        {
            var section = Styled(new VisualElement(), s => { s.marginTop = 10; s.marginBottom = 20; });
            _scrollView.Add(section);
            return section;
        }

        private ScrollView AddListSection(string title, Color boxColor, Color? titleColor = null, float maxHeight = 200, string help = null)
        {
            var section = AddSection();
            section.Add(Styled(MakeLabel(title, 14, true, titleColor), s => s.marginBottom = help == null ? 8 : 4));
            if (help != null)
            {
                section.Add(Styled(MakeLabel(help, 11, color: new Color(0.85f, 0.85f, 0.85f)), s =>
                {
                    s.marginBottom = 8;
                    s.whiteSpace = WhiteSpace.Normal;
                }));
            }

            var list = Styled(new ScrollView(ScrollViewMode.Vertical), s =>
            {
                s.maxHeight = maxHeight;
                Box(s, boxColor, 10, 10, 5);
            });
            section.Add(list);
            return list;
        }

        private Dictionary<string, List<FileIdRemapping>> BuildFileIdLookup() =>
            _report.FileIdRemappings.GroupBy(r => NormalizePath(r.FilePath)).ToDictionary(g => g.Key, g => g.ToList());

        private static void AddFileIdRows(VisualElement parent, Dictionary<string, List<FileIdRemapping>> lookup, string key)
        {
            if (key == null || !lookup.TryGetValue(key, out var remaps))
                return;
            foreach (var remap in remaps)
                parent.Add(ChangeRow("FileID:", remap.OldFileId.ToString(), remap.NewFileId.ToString()));
        }

        private void CreateNewFilesSection()
        {
            var lookup = BuildFileIdLookup();
            var list = AddListSection($"New Files Imported ({_report.NewFilesImported.Count})", new Color(0.2f, 0.3f, 0.2f, 0.1f));

            foreach (var file in _report.NewFilesImported)
            {
                var entry = Styled(new VisualElement(), s => s.marginBottom = 8);
                entry.Add(Styled(Link($"- {file}", file, new Color(0.5f, 1f, 0.5f)), s => s.marginLeft = 5));
                AddFileIdRows(entry, lookup, file);

                if (_report.FileDependencyUpdates.TryGetValue(file, out var dependencies))
                {
                    foreach (var dep in dependencies)
                    {
                        var depPath = ConvertToUnityAssetPath(dep.DependencyPath.Replace(".meta", ""));
                        var column = Styled(new VisualElement(), s => { s.marginLeft = 25; s.marginTop = 2; s.marginBottom = 4; });
                        var header = Row();
                        header.Add(Styled(MakeLabel("->", 10, color: Gray), s => s.marginRight = 5));
                        header.Add(Link(dep.DependencyName, depPath, Gray, 10));
                        column.Add(header);
                        column.Add(ChangeRow("GUID:", dep.OldGuid, dep.NewGuid, 15));
                        AddFileIdRows(column, lookup, NormalizePath(depPath));
                        entry.Add(column);
                    }
                }

                list.Add(entry);
            }
        }

        private void CreateRemappedFilesSection()
        {
            var lookup = BuildFileIdLookup();
            var foldout = new Foldout
            {
                text = $"Remapped IDs (GUID {_report.Mappings.Count}, FileID {_report.FileIdRemappings.Count})",
                value = false
            };
            foldout.style.fontSize = 14;

            var list = Styled(new ScrollView(ScrollViewMode.Vertical), s =>
            {
                s.maxHeight = 400;
                s.marginTop = 8;
                Box(s, new Color(0.15f, 0.15f, 0.15f, 0.05f), 10, 10, 5);
            });

            foreach (var mapping in _report.Mappings.OrderBy(m => m.AssetName))
            {
                var displayPath = ConvertToUnityAssetPath(mapping.AssetPath.Replace(".meta", ""));
                var key = NormalizePath(displayPath);
                var container = RemapContainer(displayPath);
                container.Add(ChangeRow("GUID:", mapping.OldGuid, mapping.NewGuid));
                AddFileIdRows(container, lookup, key);
                lookup.Remove(key);
                list.Add(container);
            }

            // FileID remaps for files whose GUID didn't change.
            foreach (var key in lookup.Keys.OrderBy(k => k).ToList())
            {
                var container = RemapContainer(key);
                AddFileIdRows(container, lookup, key);
                list.Add(container);
            }

            foldout.Add(list);
            AddSection().Add(foldout);
        }

        private void CreateScriptRemappingsSection()
        {
            var section = AddSection();
            section.Add(Styled(MakeLabel($"Script Stub Remappings ({_report.ScriptGuidRemappings.Count})", 14, true), s => s.marginBottom = 8));
            var foldout = new Foldout { text = "Script Remaps", value = false };

            var groups = _report.ScriptGuidRemappings
                .OrderBy(r => r.TargetAssetPath)
                .ThenBy(r => r.ScriptType)
                .GroupBy(r => string.IsNullOrEmpty(r.TargetAssetPath) ? "(Unknown Asset)" : r.TargetAssetPath);

            foreach (var group in groups)
            {
                var container = RemapContainer(group.Key);
                foreach (var remap in group)
                {
                    var block = Styled(new VisualElement(), s => { s.marginLeft = 15; s.marginBottom = 8; });
                    var header = Row();
                    header.Add(Styled(MakeLabel("->", 10, color: new Color(0.7f, 0.7f, 0.9f)), s => s.marginRight = 6));
                    header.Add(MakeLabel(remap.ScriptType ?? "(Unknown Script)", 11, true));
                    block.Add(header);

                    if (!string.IsNullOrEmpty(remap.RealScriptPath))
                    {
                        var realPath = ConvertToUnityAssetPath(remap.RealScriptPath);
                        var row = Row(0, 2);
                        row.Add(FieldLabel("Real Script:"));
                        row.Add(Styled(Link(realPath, realPath, null, 9), s => s.paddingLeft = s.paddingRight = 2));
                        block.Add(row);
                    }

                    if (!string.IsNullOrEmpty(remap.StubScriptPath))
                    {
                        var row = Row(0, 2);
                        row.Add(FieldLabel("Stub Source:"));
                        row.Add(Styled(MakeLabel(remap.StubScriptPath.Replace('\\', '/'), 9), s => s.opacity = 0.7f));
                        block.Add(row);
                    }

                    block.Add(ChangeRow("GUID:", remap.StubGuid, remap.RealGuid, 0));
                    container.Add(block);
                }
                foldout.Add(container);
            }

            section.Add(foldout);
        }

        private VisualElement RemapContainer(string displayPath)
        {
            var container = Styled(new VisualElement(), s =>
            {
                Box(s, new Color(0.2f, 0.2f, 0.2f, 0.3f), 10, 12, 4);
                s.marginBottom = 8;
            });
            var resolvedPath = ConvertToUnityAssetPath(displayPath);
            container.Add(Styled(Link(resolvedPath, resolvedPath), s =>
            {
                s.unityFontStyleAndWeight = FontStyle.Bold;
                s.marginBottom = 5;
            }));
            return container;
        }

        // Red-tinted: project-data errors the sync couldn't fix.
        private void CreateOrphanReferencesSection()
        {
            var orphans = _report.OrphanReferences;
            int autoFixed = orphans.Count(o => o.WasAutoFixed);
            int needsAttention = orphans.Count - autoFixed;
            var list = AddListSection(
                $"Orphan References ({orphans.Count} — {autoFixed} auto-fixed, {needsAttention} need attention)",
                new Color(0.35f, 0.18f, 0.18f, 0.18f),
                needsAttention > 0 ? new Color(1f, 0.55f, 0.55f) : FixedColor,
                320,
                "GUIDs referenced by main-project YAML that resolve to no asset in either project. " +
                "Typical cause: a previous dump imported a font/material whose internal references " +
                "point to an atlas GUID that no longer exists. Entries marked ✓ were rewritten in place " +
                "using the filename-proximity guess; rows with no suggestion need a manual fix.");

            foreach (var orphan in orphans)
                list.Add(BuildOrphanRow(orphan));
        }

        private VisualElement BuildOrphanRow(OrphanReference orphan)
        {
            var row = Styled(new VisualElement(), s =>
            {
                Box(s, new Color(0, 0, 0, 0.15f), 4, 6, 3);
                s.marginBottom = 8;
            });

            var text = $"{(orphan.WasAutoFixed ? "✓ " : "")}{orphan.AssetPath}:{orphan.LineNumber}"
                       + (orphan.Occurrences > 1 ? $"  ×{orphan.Occurrences}" : "");
            row.Add(Styled(Link(text, orphan.AssetPath, orphan.WasAutoFixed ? FixedColor : new Color(1f, 0.8f, 0.8f)), s =>
            {
                s.unityFontStyleAndWeight = FontStyle.Bold;
                s.paddingLeft = 0;
            }));

            row.Add(Detail(orphan.WasAutoFixed
                    ? $"Rewrote {orphan.Occurrences} reference(s): {orphan.OrphanGuid} → {orphan.SuggestedGuid}"
                    : $"Dead reference → guid: {orphan.OrphanGuid}",
                orphan.WasAutoFixed ? FixedTextColor : new Color(0.95f, 0.7f, 0.7f)));

            if (orphan.WasAutoFixed)
            {
                row.Add(Detail($"→ {orphan.SuggestedAssetPath} ({orphan.SuggestionReason})", FixedTextColor));
            }
            else if (!string.IsNullOrEmpty(orphan.SuggestedGuid))
            {
                // The scanner had a suggestion but couldn't write it (file likely read-only / locked).
                var retry = Row(12, 2);
                retry.Add(Styled(Detail($"Suggested: {orphan.SuggestedAssetPath} ({orphan.SuggestedGuid}) — {orphan.SuggestionReason}. Auto-apply failed, retry here:",
                    new Color(0.8f, 1f, 0.8f)), s => { s.marginLeft = 0; s.flexGrow = 1f; }));
                retry.Add(Styled(new Button(() => ApplyOrphanFix(orphan, row)) { text = "Retry" }, s =>
                {
                    s.height = 22;
                    s.minWidth = 60;
                    s.marginLeft = 8;
                }));
                row.Add(retry);
            }
            else
            {
                row.Add(Styled(Detail("No suggestion (manual fix required)", Gray), s => s.unityFontStyleAndWeight = FontStyle.Italic));
            }

            return row;
        }

        // Rewrites the orphan GUID to the suggested one and reimports the file.
        private void ApplyOrphanFix(OrphanReference orphan, VisualElement row)
        {
            const string title = "Apply Orphan Fix";
            if (string.IsNullOrEmpty(orphan.AssetPath) || string.IsNullOrEmpty(orphan.OrphanGuid) || string.IsNullOrEmpty(orphan.SuggestedGuid))
                return;

            string osPath = Path.Combine(ProjectRoot, orphan.AssetPath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(osPath))
            {
                EditorUtility.DisplayDialog(title, $"Could not find file on disk:\n{osPath}", "OK");
                return;
            }

            int replacements;
            try
            {
                string content = File.ReadAllText(osPath);
                // Both GUIDs are 32 hex chars, so the file length can't show whether anything changed.
                replacements = Regex.Matches(content, Regex.Escape(orphan.OrphanGuid)).Count;
                if (replacements == 0)
                {
                    EditorUtility.DisplayDialog(title, "No occurrences of the orphan GUID were found — the file may have changed since the report was generated.", "OK");
                    return;
                }
                File.WriteAllText(osPath, content.Replace(orphan.OrphanGuid, orphan.SuggestedGuid));
            }
            catch (Exception ex)
            {
                EditorUtility.DisplayDialog(title, $"Failed to rewrite {orphan.AssetPath}:\n{ex.Message}", "OK");
                return;
            }

            AssetDatabase.ImportAsset(orphan.AssetPath, ImportAssetOptions.ForceUpdate);
            Debug.Log($"[GUID Sync] Replaced {replacements} orphan GUID reference(s) in {orphan.AssetPath} → {orphan.SuggestedGuid}");

            row.Clear();
            row.Add(Styled(MakeLabel($"✓ {orphan.AssetPath}: rewrote {replacements} reference(s) to {orphan.SuggestedAssetPath}", bold: true, color: FixedColor),
                s => s.whiteSpace = WhiteSpace.Normal));
        }

        private void AddTimingSection(VisualElement root)
        {
            var t = _report.Timing;
            var columns = Styled(new VisualElement(), s =>
            {
                s.flexDirection = FlexDirection.Row;
                s.flexWrap = Wrap.Wrap;
                s.maxWidth = 640;
                s.minHeight = 120;
            });

            Label TimingLabel(string text, bool bold) => Styled(MakeLabel(text, 12, bold), s => s.marginBottom = 4);

            // Columns without a header show their entries in bold; a header column lists plain entries under a bold title.
            void AddColumn(string header, params (string name, long ms)[] entries)
            {
                var present = entries.Where(e => e.ms > 0).ToList();
                if (present.Count == 0)
                    return;

                var column = Styled(new VisualElement(), s =>
                {
                    Box(s, new Color(0.15f, 0.15f, 0.15f, 0.15f), 10, 12, 5);
                    s.marginRight = 10;
                    s.marginBottom = 10;
                });
                if (header != null)
                    column.Add(TimingLabel(header, true));
                foreach (var (name, ms) in present)
                    column.Add(TimingLabel($"- {name}: {FormatDuration(ms)}", header == null));
                columns.Add(column);
            }

            AddColumn(null, ("AssetRipper", t.AssetRipperMs), ("Planning", t.PlanMs), ("Execution", t.ExecutionMs), ("Report", t.ReportMs), ("Total", t.TotalMs));
            AddColumn("Execution Breakdown", ("Directory Creation", t.DirectoryCreateMs), ("File Copy", t.CopyMs), ("Script Remap", t.ScriptRemapMs));
            AddColumn("GUID Sync", ("Analyze", t.GuidAnalyzeMs), ("Apply", t.GuidApplyMs), ("Total", t.GuidTotalMs));
            AddColumn(null, ("Cleanup", t.CleanupMs));

            if (columns.childCount == 0)
                return;

            var container = Styled(new VisualElement(), s => s.marginBottom = 20);
            container.Add(Styled(MakeLabel("Timing", 14, true), s => s.marginBottom = 6));
            container.Add(columns);
            root.Add(container);
        }

        private static string FormatDuration(long ms) =>
            ms < 1000 ? $"{ms} ms"
            : ms < 60000 ? $"{ms} ms ({ms / 1000.0:F2}s)"
            : $"{ms} ms ({ms / 60000.0:F2}m)";

        private static T Styled<T>(T element, Action<IStyle> apply) where T : VisualElement
        {
            apply(element.style);
            return element;
        }

        private static void Box(IStyle s, Color background, float padVertical, float padHorizontal, float radius)
        {
            s.backgroundColor = background;
            s.paddingTop = s.paddingBottom = padVertical;
            s.paddingLeft = s.paddingRight = padHorizontal;
            s.borderTopLeftRadius = s.borderTopRightRadius = s.borderBottomLeftRadius = s.borderBottomRightRadius = radius;
        }

        private static Label MakeLabel(string text, int fontSize = 0, bool bold = false, Color? color = null)
        {
            var label = new Label(text);
            if (fontSize > 0)
                label.style.fontSize = fontSize;
            if (bold)
                label.style.unityFontStyleAndWeight = FontStyle.Bold;
            if (color.HasValue)
                label.style.color = color.Value;
            return label;
        }

        private static Label FieldLabel(string text) => Styled(MakeLabel(text, 9), s => s.marginRight = 6);

        private static Label Detail(string text, Color color) => Styled(MakeLabel(text, 11, color: color), s =>
        {
            s.marginLeft = 12;
            s.whiteSpace = WhiteSpace.Normal;
        });

        private static VisualElement Row(float marginLeft = 0, float marginTop = 0) => Styled(new VisualElement(), s =>
        {
            s.flexDirection = FlexDirection.Row;
            s.alignItems = Align.Center;
            s.marginLeft = marginLeft;
            s.marginTop = marginTop;
        });

        private static Button FlatButton(string text, Action onClick, int fontSize)
        {
            var button = new Button(onClick) { text = text };
            var s = button.style;
            s.fontSize = fontSize;
            s.unityTextAlign = TextAnchor.MiddleLeft;
            s.backgroundColor = Color.clear;
            s.borderLeftWidth = s.borderRightWidth = s.borderTopWidth = s.borderBottomWidth = 0;
            return button;
        }

        private static Button Link(string text, string assetPath, Color? color = null, int fontSize = 12)
        {
            var button = FlatButton(text, () => SelectAssetInProject(assetPath), fontSize);
            var normal = color.HasValue ? new StyleColor(color.Value) : new StyleColor(StyleKeyword.Null);
            button.style.color = normal;
            button.RegisterCallback<MouseEnterEvent>(_ => button.style.color = HoverColor);
            button.RegisterCallback<MouseLeaveEvent>(_ => button.style.color = normal);
            return button;
        }

        private static Button CopyButton(string value, Color background)
        {
            var button = FlatButton(value, () => GUIUtility.systemCopyBuffer = value, 9);
            button.style.backgroundColor = background;
            button.style.paddingLeft = button.style.paddingRight = 2;
            return button;
        }

        private static VisualElement ChangeRow(string label, string oldValue, string newValue, float marginLeft = 10)
        {
            var row = Row(marginLeft, 3);
            row.Add(FieldLabel(label));
            row.Add(CopyButton(oldValue, OldColor));
            row.Add(Styled(MakeLabel(" -> ", 9), s => { s.marginLeft = 6; s.marginRight = 6; }));
            row.Add(CopyButton(newValue, NewColor));
            return row;
        }

        private static string NormalizePath(string rawPath) => rawPath?.Replace(".meta", string.Empty).Replace('\\', '/');

        private static string ConvertToUnityAssetPath(string filePath)
        {
            int assetsIndex = filePath.LastIndexOf("Assets" + Path.DirectorySeparatorChar);
            if (assetsIndex >= 0)
                return filePath.Substring(assetsIndex).Replace('\\', '/');

            string fileName = Path.GetFileNameWithoutExtension(filePath);
            if (!_findAssetsByNameCache.TryGetValue(fileName, out var resolved))
            {
                string[] guids = AssetDatabase.FindAssets(fileName);
                resolved = guids.Length > 0 ? AssetDatabase.GUIDToAssetPath(guids[0]) : null;
                _findAssetsByNameCache[fileName] = resolved;
            }
            return resolved ?? filePath;
        }

        private static void SelectAssetInProject(string assetPath)
        {
            var asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath);
            if (asset == null)
            {
                Debug.LogWarning($"Could not find asset at path: {assetPath}");
                return;
            }
            EditorGUIUtility.PingObject(asset);
            Selection.activeObject = asset;
            EditorUtility.FocusProjectWindow();
        }
    }
}
