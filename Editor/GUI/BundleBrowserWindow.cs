using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dragonstone;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace DivineDragon
{
    // Bundle picker: folder tree of the Switch dump with search and a type filter.
    public class BundleBrowserWindow : EditorWindow
    {
        private class Node
        {
            public string Name, FullPath, TypeName; // FullPath and TypeName: files only
            public bool IsFolder, Expanded, Selected;
            public readonly List<Node> Children = new List<Node>();
        }

        private struct Row { public Node Node; public int Depth; }

        // Remembers its own stripe colour so hover can restore it on exit.
        private class RowElement : VisualElement { public Color BaseColor; }

        private Node _root;
        private readonly List<Node> _allFiles = new List<Node>();
        private readonly List<Row> _visibleRows = new List<Row>();
        private readonly Dictionary<Node, (int total, int selected)> _folderCounts = new Dictionary<Node, (int total, int selected)>();
        private string _search = string.Empty, _typeSearch = string.Empty;

        private ListView _listView;
        private Label _statusLabel, _placeholder;
        private Button _extractButton, _clearButton, _kebabButton;
        private TextField _searchField;
        private VisualElement _typeMenu;
        private ScrollView _typeMenuList;
        private bool _typeMenuVisible;

        private readonly HashSet<string> _typeFilter = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _availableTypes = new List<string>();
        private bool _typesLoaded;

        private Texture _folderIcon, _fileIcon, _searchIcon;

        private const int RowHeight = 22, SearchRowHeight = 38;
        private const string UntypedKey = "(untyped)";
        private static readonly Color Cobalt = new Color(0.0f, 0.28f, 0.67f, 1.0f);

        // Theme-aware tints so the same panel reads well in both the light and dark editor skins.
        private static bool Pro => EditorGUIUtility.isProSkin;
        private static Color StripeColor => Pro ? new Color(1, 1, 1, 0.035f) : new Color(0, 0, 0, 0.035f);
        private static Color HoverColor => Pro ? new Color(1, 1, 1, 0.08f) : new Color(0, 0, 0, 0.06f);
        private static Color PanelColor => Pro ? new Color(0, 0, 0, 0.15f) : new Color(0, 0, 0, 0.04f);
        private static Color LineColor => Pro ? new Color(0, 0, 0, 0.35f) : new Color(0, 0, 0, 0.18f);
        private static Color MutedColor => Pro ? new Color(1, 1, 1, 0.45f) : new Color(0, 0, 0, 0.45f);
        private static Color FieldColor => Pro ? new Color(1, 1, 1, 0.06f) : new Color(1, 1, 1, 0.7f);
        private static Color PopupColor => Pro ? new Color(0.24f, 0.24f, 0.24f, 1f) : new Color(0.95f, 0.95f, 0.95f, 1f);
        private static Color BadgeColor => Pro ? new Color(1, 1, 1, 0.08f) : new Color(0, 0, 0, 0.08f);

        private static string BuildPath => EngageAddressableSettings.GameBuildPath;
        private static bool Configured => !string.IsNullOrEmpty(EngageAddressableSettings.GameRuntimePath);
        private bool FilterActive => _typeFilter.Count > 0;
        private bool SearchActive => !string.IsNullOrEmpty(_search);

        [MenuItem("Divine Dragon/Dumper/Extract bundles...", true)]
        private static bool ValidateOpen() => Configured;

        [MenuItem("Divine Dragon/Dumper/Extract bundles...", false, 1400)]
        public static void Open()
        {
            // utility:true makes it a floating panel, so it never docks as a tab.
            var window = GetWindow<BundleBrowserWindow>(true, "Extract Bundles");
            window.minSize = new Vector2(500, 420);
            window.Focus();
        }

        private void CreateGUI()
        {
            _folderIcon = GetIcon("Folder Icon");
            _fileIcon = GetIcon("DefaultAsset Icon");
            _searchIcon = GetIcon("Search Icon");
            RebuildTree(false);
            BuildUI();
        }

        private void Reload()
        {
            RebuildTree(true);
            BuildUI();
        }

        // The dump doesn't change, so it is scanned once per session, in the background, and shared by every window.
        private static Task<string[]> s_Scan;
        private static string s_ScanPath;

        [InitializeOnLoadMethod]
        private static void PrefetchBundleList() => EditorApplication.update += StartPrefetch;

        // First editor update, once Core has read its settings.
        private static void StartPrefetch()
        {
            EditorApplication.update -= StartPrefetch;
            if (s_Scan == null && Configured) StartScan(BuildPath);
        }

        private static void StartScan(string path)
        {
            s_ScanPath = path;
            s_Scan = Task.Run(() => Directory.Exists(path) ? Directory.GetFiles(path, "*.bundle", SearchOption.AllDirectories) : new string[0]);
        }

        private static string[] ScannedBundles(string path, bool rescan)
        {
            if (rescan || s_Scan == null || s_ScanPath != path || s_Scan.IsFaulted) StartScan(path);
            return s_Scan.Result;
        }

        private static Texture GetIcon(string name) => EditorGUIUtility.IconContent(Pro ? "d_" + name : name)?.image;

        private static void Border(IStyle s, float width, Color? color = null)
        {
            s.borderTopWidth = s.borderBottomWidth = s.borderLeftWidth = s.borderRightWidth = width;
            if (color.HasValue)
                s.borderTopColor = s.borderBottomColor = s.borderLeftColor = s.borderRightColor = color.Value;
        }

        private static void Radius(IStyle s, float r) =>
            s.borderTopLeftRadius = s.borderTopRightRadius = s.borderBottomLeftRadius = s.borderBottomRightRadius = r;

        private static void ZeroMargins(IStyle s) => s.marginTop = s.marginBottom = s.marginLeft = s.marginRight = 0;

        private static VisualElement HBox(float left, float right, float top, float bottom) => new VisualElement
        {
            style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, paddingLeft = left, paddingRight = right, paddingTop = top, paddingBottom = bottom }
        };

        private static Image Icon(Texture texture, float size, float marginRight) => new Image
        {
            image = texture, scaleMode = ScaleMode.ScaleToFit, style = { width = size, height = size, marginRight = marginRight }
        };

        private static Button GhostButton(string text, Action action)
        {
            var b = new Button(action) { text = text, style = { marginLeft = 3, backgroundColor = Color.clear, color = MutedColor } };
            Border(b.style, 0);
            b.RegisterCallback<MouseEnterEvent>(_ => b.style.color = Pro ? Color.white : Color.black);
            b.RegisterCallback<MouseLeaveEvent>(_ => b.style.color = MutedColor);
            return b;
        }

        private static string Plural(int count, string word) => $"{count} {word}{(count == 1 ? string.Empty : "s")}";

        private static void ShowError(string message) => EditorUtility.DisplayDialog("Error", message, "OK");

        // Walk the Switch dump and turn every .bundle path into folder + file nodes.
        private void RebuildTree(bool rescan)
        {
            _root = new Node { Name = string.Empty, IsFolder = true };
            _allFiles.Clear();
            _typesLoaded = false;
            _typeFilter.Clear();

            string basePath = BuildPath;
            if (!Configured || !Directory.Exists(basePath)) return;

            var folders = new Dictionary<string, Node>(StringComparer.Ordinal) { [string.Empty] = _root };
            foreach (string file in ScannedBundles(basePath, rescan))
            {
                string fullPath = file.Replace("\\", "/");
                string relative = fullPath.Substring(basePath.Length).TrimStart('/');
                int slash = relative.LastIndexOf('/');
                var leaf = new Node { Name = relative.Substring(slash + 1), FullPath = fullPath };
                GetFolder(folders, slash < 0 ? string.Empty : relative.Substring(0, slash)).Children.Add(leaf);
                _allFiles.Add(leaf);
            }
            SortFolder(_root);
        }

        private static Node GetFolder(Dictionary<string, Node> folders, string path)
        {
            if (folders.TryGetValue(path, out Node folder)) return folder;
            int slash = path.LastIndexOf('/');
            folder = new Node { Name = path.Substring(slash + 1), IsFolder = true };
            GetFolder(folders, slash < 0 ? string.Empty : path.Substring(0, slash)).Children.Add(folder);
            return folders[path] = folder;
        }

        // Folders first, then files, both alphabetical, so the tree reads like a file browser.
        private static void SortFolder(Node folder)
        {
            folder.Children.Sort((a, b) => a.IsFolder != b.IsFolder
                ? (a.IsFolder ? -1 : 1)
                : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            foreach (Node child in folder.Children.Where(n => n.IsFolder))
                SortFolder(child);
        }

        private void BuildUI()
        {
            VisualElement root = rootVisualElement;
            root.Clear();
            _typeMenuVisible = false;
            root.Add(BuildHeader());

            if (_allFiles.Count == 0)
            {
                root.Add(BuildEmptyState());
                return;
            }

            // Use the catalog if an earlier extract already loaded it.
            if (!_typesLoaded && CBT.Initialized) AssignTypesFromCatalog();

            root.Add(BuildSearchBar());
            _listView = new ListView(_visibleRows, RowHeight, MakeRow, BindRow)
            {
                selectionType = SelectionType.None,
                style = { flexGrow = 1, borderTopWidth = 1, borderBottomWidth = 1, borderTopColor = LineColor, borderBottomColor = LineColor }
            };
            root.Add(_listView);
            root.Add(BuildFooter());

            // The type menu floats above everything, so it's the last child of the root.
            _typeMenu = new VisualElement { style = { position = Position.Absolute, display = DisplayStyle.None, backgroundColor = PopupColor } };
            Border(_typeMenu.style, 1, LineColor);
            Radius(_typeMenu.style, 6);
            root.Add(_typeMenu);

            root.RegisterCallback<MouseDownEvent>(OnRootMouseDown);
            root.RegisterCallback<GeometryChangedEvent>(_ => { if (_typeMenuVisible) PositionTypeMenu(); });
            RefreshList();
        }

        private VisualElement BuildHeader()
        {
            var header = HBox(10, 8, 8, 8);
            header.style.backgroundColor = PanelColor;
            header.style.borderBottomWidth = 1;
            header.style.borderBottomColor = LineColor;

            header.Add(Icon(_fileIcon, 18, 6));
            header.Add(new Label("Extract Bundles") { style = { unityFontStyleAndWeight = FontStyle.Bold, fontSize = 13 } });
            header.Add(new VisualElement { style = { flexGrow = 1 } });
            header.Add(new Label(Plural(_allFiles.Count, "bundle")) { style = { color = MutedColor, marginRight = 4 } });

            _kebabButton = new Button(ToggleTypeMenu) { text = "⋮", tooltip = "Filter by asset type", style = { width = 24, height = 22, fontSize = 15 } };
            Border(_kebabButton.style, 0);
            Radius(_kebabButton.style, 3);
            header.Add(_kebabButton);
            UpdateKebabIndicator();
            return header;
        }

        // Full-width, roomy search box with a magnifier, placeholder and clear button.
        private VisualElement BuildSearchBar()
        {
            var bar = HBox(8, 4, 0, 0);
            bar.style.height = 30;
            bar.style.marginLeft = 8; bar.style.marginRight = 8; bar.style.marginTop = 8; bar.style.marginBottom = 6;
            bar.style.backgroundColor = FieldColor;
            Border(bar.style, 1, LineColor);
            Radius(bar.style, 6);

            Image magnifier = Icon(_searchIcon, 15, 6);
            magnifier.pickingMode = PickingMode.Ignore;
            bar.Add(magnifier);

            _searchField = new TextField { value = _search, style = { flexGrow = 1 } };
            ZeroMargins(_searchField.style);
            var input = _searchField.Q("unity-text-input");
            if (input != null)
            {
                input.style.backgroundColor = Color.clear;
                Border(input.style, 0);
                input.style.fontSize = 13;
                input.style.paddingLeft = 0;
            }
            _searchField.RegisterValueChangedCallback(evt => OnSearchChanged(evt.newValue));
            _searchField.RegisterCallback<KeyDownEvent>(OnSearchKeyDown);
            bar.Add(_searchField);

            // Placeholder sits on top of the (empty) field and ignores clicks so focus still lands on the field.
            _placeholder = new Label("Search bundles by name or path")
            {
                pickingMode = PickingMode.Ignore,
                style = { position = Position.Absolute, left = 29, top = 0, bottom = 0, unityTextAlign = TextAnchor.MiddleLeft, color = MutedColor, fontSize = 13 }
            };
            bar.Add(_placeholder);

            _clearButton = new Button(() => _searchField.value = string.Empty) { text = "✕", style = { backgroundColor = Color.clear, color = MutedColor, width = 20 } };
            Border(_clearButton.style, 0);
            bar.Add(_clearButton);

            UpdateSearchChrome();
            return bar;
        }

        private VisualElement BuildFooter()
        {
            var footer = HBox(8, 8, 6, 6);
            footer.style.backgroundColor = PanelColor;

            footer.Add(_statusLabel = new Label { style = { flexGrow = 1 } });
            footer.Add(GhostButton("Expand all", () => SetAllExpanded(true)));
            footer.Add(GhostButton("Collapse all", () => SetAllExpanded(false)));
            footer.Add(GhostButton("Clear", () => { _allFiles.ForEach(f => f.Selected = false); RefreshList(); }));
            footer.Add(GhostButton("Refresh", Reload));

            _extractButton = new Button(ExtractSelected)
            {
                text = "Extract",
                style = { marginLeft = 8, paddingLeft = 14, paddingRight = 14, height = 24, color = Color.white, unityFontStyleAndWeight = FontStyle.Bold, backgroundColor = Cobalt }
            };
            Radius(_extractButton.style, 3);
            footer.Add(_extractButton);
            return footer;
        }

        private VisualElement BuildEmptyState()
        {
            var box = new VisualElement { style = { flexGrow = 1, justifyContent = Justify.Center, alignItems = Align.Center } };
            box.Add(new Label(Configured
                ? $"No .bundle files found under:\n{BuildPath}"
                : "The path to your game dump's settings.json is not set.\nConfigure it in Divine Dragon settings first.")
            {
                style = { unityTextAlign = TextAnchor.MiddleCenter, color = MutedColor, marginBottom = 10 }
            });
            box.Add(Configured
                ? new Button(Reload) { text = "Refresh" }
                : new Button(() => SettingsService.OpenProjectSettings("Project/Divine Dragon")) { text = "Open Settings" });
            return box;
        }

        private void OnSearchChanged(string text)
        {
            _search = text ?? string.Empty;
            UpdateSearchChrome();
            RefreshList();
        }

        private void UpdateSearchChrome()
        {
            _placeholder.style.display = SearchActive ? DisplayStyle.None : DisplayStyle.Flex;
            _clearButton.style.display = SearchActive ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void OnSearchKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Escape) _searchField.value = string.Empty;
            else if (evt.keyCode != KeyCode.Return && evt.keyCode != KeyCode.KeypadEnter) return;
            evt.StopPropagation();
        }

        // Labels are single-styled, so a highlighted match is a row of Labels.
        private VisualElement HighlightedLine(string text, bool bold, Color? baseColor, int fontSize)
        {
            var line = new VisualElement { style = { flexDirection = FlexDirection.Row, overflow = Overflow.Hidden } };
            int start = 0;
            if (SearchActive)
            {
                for (int found; (found = text.IndexOf(_search, start, StringComparison.OrdinalIgnoreCase)) >= 0; start = found + _search.Length)
                {
                    if (found > start)
                        line.Add(Segment(text.Substring(start, found - start), bold, baseColor, fontSize, false));
                    line.Add(Segment(text.Substring(found, _search.Length), bold, baseColor, fontSize, true));
                }
            }
            if (!SearchActive || start < text.Length)
                line.Add(Segment(text.Substring(start), bold, baseColor, fontSize, false));
            return line;
        }

        private static Label Segment(string s, bool bold, Color? baseColor, int fontSize, bool highlight)
        {
            var label = new Label(s)
            {
                style =
                {
                    fontSize = fontSize, unityFontStyleAndWeight = bold || highlight ? FontStyle.Bold : FontStyle.Normal,
                    paddingTop = 0, paddingBottom = 0, paddingLeft = 0, paddingRight = 0
                }
            };
            ZeroMargins(label.style);
            if (highlight)
            {
                label.style.color = Color.white;
                label.style.backgroundColor = new Color(Cobalt.r, Cobalt.g, Cobalt.b, 0.85f);
                Radius(label.style, 2);
            }
            else if (baseColor.HasValue) label.style.color = baseColor.Value;
            return label;
        }

        private bool IsFileVisible(Node file) => !FilterActive || _typeFilter.Contains(file.TypeName ?? UntypedKey);

        private static string DisplayType(string type) => type == UntypedKey ? "Other (untyped)" : type;

        private void ToggleTypeMenu()
        {
            if (_typeMenuVisible)
            {
                HideTypeMenu();
                return;
            }
            _typeSearch = string.Empty;
            EnsureTypesLoaded();
            PopulateTypeMenu();
            _typeMenu.style.display = DisplayStyle.Flex;
            _typeMenuVisible = true;
            PositionTypeMenu();
        }

        private void HideTypeMenu()
        {
            if (_typeMenu != null) _typeMenu.style.display = DisplayStyle.None;
            _typeMenuVisible = false;
        }

        private void PopulateTypeMenu()
        {
            _typeMenu.Clear();
            _typeMenu.Add(new Label("Filter by asset type")
            {
                style = { unityFontStyleAndWeight = FontStyle.Bold, paddingLeft = 10, paddingRight = 10, paddingTop = 8, paddingBottom = 6 }
            });

            if (!_typesLoaded)
            {
                _typeMenu.Add(new Label("Couldn't load the game catalog. Check the console for details.")
                {
                    style = { whiteSpace = WhiteSpace.Normal, color = MutedColor, paddingLeft = 10, paddingRight = 10, paddingBottom = 8 }
                });
                return;
            }

            var typeSearch = new TextField { value = _typeSearch, tooltip = "Filter the type list", style = { marginLeft = 8, marginRight = 8, marginBottom = 4 } };
            var typeInput = typeSearch.Q("unity-text-input");
            if (typeInput != null) typeInput.style.fontSize = 12;
            typeSearch.RegisterValueChangedCallback(evt => { _typeSearch = evt.newValue ?? string.Empty; RefreshTypeList(); });
            _typeMenu.Add(typeSearch);

            var actions = new VisualElement { style = { flexDirection = FlexDirection.Row, paddingLeft = 8, paddingBottom = 4 } };
            actions.Add(GhostButton("Select all", () => SetTypeFilter(_availableTypes)));
            actions.Add(GhostButton("Clear filter", () => SetTypeFilter(Enumerable.Empty<string>())));
            _typeMenu.Add(actions);

            _typeMenu.Add(_typeMenuList = new ScrollView { style = { maxHeight = 300 } });
            RefreshTypeList();
        }

        // Separate from PopulateTypeMenu so typing in the menu's search box doesn't recreate it.
        private void RefreshTypeList()
        {
            if (_typeMenuList == null) return;
            _typeMenuList.Clear();

            List<string> shown = _availableTypes.Where(t => DisplayType(t).IndexOf(_typeSearch, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (shown.Count == 0)
                _typeMenuList.Add(new Label("No types match")
                {
                    style = { color = MutedColor, paddingLeft = 12, paddingTop = 8, paddingBottom = 8, unityFontStyleAndWeight = FontStyle.Italic }
                });

            foreach (string type in shown)
            {
                var toggle = new Toggle { text = DisplayType(type), style = { paddingLeft = 10, paddingRight = 10, paddingTop = 2, paddingBottom = 2 } };
                toggle.SetValueWithoutNotify(_typeFilter.Contains(type));
                toggle.RegisterValueChangedCallback(evt =>
                {
                    if (evt.newValue) _typeFilter.Add(type);
                    else _typeFilter.Remove(type);
                    UpdateKebabIndicator();
                    RefreshList();
                });
                _typeMenuList.Add(toggle);
            }
        }

        private void SetTypeFilter(IEnumerable<string> types)
        {
            _typeFilter.Clear();
            _typeFilter.UnionWith(types);
            UpdateKebabIndicator();
            RefreshList();
            RefreshTypeList();
            PositionTypeMenu();
        }

        // Anchor the menu under the ⋮ button, right edge aligned with it.
        private void PositionTypeMenu()
        {
            Rect wb = _kebabButton.worldBound;
            if (float.IsNaN(wb.x)) return;
            const float width = 250f;
            Vector2 topRight = rootVisualElement.WorldToLocal(new Vector2(wb.xMax, wb.yMax + 2f));
            _typeMenu.style.width = width;
            _typeMenu.style.left = Mathf.Max(4f, topRight.x - width);
            _typeMenu.style.top = topRight.y;
        }

        private void EnsureTypesLoaded()
        {
            if (_typesLoaded) return;
            // Only the first catalog load is slow; no progress bar once CBT is loaded.
            bool needsLoad = !CBT.Initialized;
            if (needsLoad) EditorUtility.DisplayProgressBar("Dumper", "Loading game catalog...", 0.35f);
            try
            {
                if (Dumper.Initialize()) AssignTypesFromCatalog();
                else
                    EditorUtility.DisplayDialog("Filter by type", "Couldn't load the game catalog. Check the console for details.", "OK");
            }
            catch (Exception ex)
            {
                Debug.LogError($"Failed to load asset types: {ex}");
                EditorUtility.DisplayDialog("Filter by type", $"Failed to load asset types:\n{ex.Message}", "OK");
            }
            finally
            {
                if (needsLoad) EditorUtility.ClearProgressBar();
            }
        }

        private void AssignTypesFromCatalog()
        {
            foreach (Node file in _allFiles)
                file.TypeName = CBT.GetTypeForBundlePath(file.FullPath);

            var types = new HashSet<string>(_allFiles.Select(f => f.TypeName ?? UntypedKey));
            _availableTypes.Clear();
            _availableTypes.AddRange(types.Where(k => k != UntypedKey).OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
            if (types.Contains(UntypedKey)) _availableTypes.Add(UntypedKey);
            _typesLoaded = true;
        }

        private void UpdateKebabIndicator()
        {
            _kebabButton.text = FilterActive ? $"⋮ {_typeFilter.Count}" : "⋮";
            _kebabButton.style.color = FilterActive ? Color.white : MutedColor;
            _kebabButton.style.backgroundColor = FilterActive ? Cobalt : Color.clear;
        }

        private void OnRootMouseDown(MouseDownEvent evt)
        {
            var target = evt.target as VisualElement;
            if (_typeMenuVisible && !IsWithin(target, _typeMenu) && !IsWithin(target, _kebabButton)) HideTypeMenu();
        }

        private static bool IsWithin(VisualElement element, VisualElement ancestor)
        {
            for (VisualElement e = element; e != null; e = e.parent)
                if (e == ancestor) return true;
            return false;
        }

        // Reusable row: [arrow] [icon] [checkbox] [name] [type] ... [count badge]. BindRow fills it in per node.
        private VisualElement MakeRow()
        {
            var row = new RowElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, paddingRight = 8 } };

            var arrow = new Label { name = "arrow", style = { width = 14, unityTextAlign = TextAnchor.MiddleCenter, color = MutedColor } };
            arrow.RegisterCallback<MouseDownEvent>(_ => ToggleExpand(row.userData as Node));
            row.Add(arrow);

            Image icon = Icon(null, 16, 4);
            icon.name = "icon";
            row.Add(icon);

            var toggle = new Toggle { name = "toggle", style = { marginRight = 2 } };
            toggle.RegisterValueChangedCallback(evt => OnToggleChanged(row.userData as Node, evt.newValue));
            row.Add(toggle);

            // A container rather than a Label so the search match can be highlighted.
            var label = new VisualElement { name = "label", style = { flexDirection = FlexDirection.Column, justifyContent = Justify.Center, flexShrink = 1, overflow = Overflow.Hidden } };
            label.RegisterCallback<MouseDownEvent>(_ => ToggleExpand(row.userData as Node));
            row.Add(label);

            row.Add(new Label { name = "type", style = { color = MutedColor, fontSize = 10, marginLeft = 6 } });
            row.Add(new VisualElement { style = { flexGrow = 1 } });

            var badge = new Label { name = "badge", style = { fontSize = 10, paddingLeft = 6, paddingRight = 6, unityTextAlign = TextAnchor.MiddleCenter } };
            Radius(badge.style, 8);
            row.Add(badge);

            row.RegisterCallback<MouseEnterEvent>(_ => row.style.backgroundColor = HoverColor);
            row.RegisterCallback<MouseLeaveEvent>(_ => row.style.backgroundColor = row.BaseColor);
            return row;
        }

        private void BindRow(VisualElement element, int index)
        {
            Row row = _visibleRows[index];
            Node node = row.Node;
            var rowElement = (RowElement)element;
            rowElement.userData = node;
            rowElement.style.paddingLeft = 6 + row.Depth * 14;
            rowElement.style.backgroundColor = rowElement.BaseColor = index % 2 == 1 ? StripeColor : Color.clear;

            var arrow = element.Q<Label>("arrow");
            arrow.text = node.IsFolder ? (node.Expanded || FilterActive ? "▾" : "▸") : string.Empty;
            arrow.visible = node.IsFolder;
            element.Q<Image>("icon").image = node.IsFolder ? _folderIcon : _fileIcon;

            var label = element.Q<VisualElement>("label");
            label.Clear();
            if (SearchActive && !node.IsFolder)
            {
                string rel = RelativePath(node);
                int slash = rel.LastIndexOf('/');
                label.Add(HighlightedLine(rel.Substring(slash + 1), true, null, 12));
                if (slash >= 0) label.Add(HighlightedLine(rel.Substring(0, slash + 1), false, MutedColor, 10));
            }
            else label.Add(HighlightedLine(node.Name, false, null, 12));

            var toggle = element.Q<Toggle>("toggle");
            var badge = element.Q<Label>("badge");
            element.Q<Label>("type").text = !node.IsFolder && _typesLoaded ? node.TypeName ?? string.Empty : string.Empty;
            badge.style.display = node.IsFolder ? DisplayStyle.Flex : DisplayStyle.None;
            if (!node.IsFolder)
            {
                toggle.SetValueWithoutNotify(node.Selected);
                badge.text = string.Empty;
                return;
            }

            _folderCounts.TryGetValue(node, out var counts);
            toggle.SetValueWithoutNotify(counts.selected == counts.total && counts.total > 0);
            bool any = counts.selected > 0;
            badge.text = any ? $"{counts.selected} / {counts.total}" : counts.total.ToString();
            badge.style.color = any ? Color.white : MutedColor;
            badge.style.backgroundColor = any ? Cobalt : BadgeColor;
        }

        private void OnToggleChanged(Node node, bool value)
        {
            if (node == null) return;
            if (node.IsFolder) SetSelectedRecursive(node, value);
            else node.Selected = value;
            RefreshList();
        }

        // Checking a folder only touches the bundles you can currently see (respects the type filter).
        private void SetSelectedRecursive(Node folder, bool value)
        {
            foreach (Node child in folder.Children)
                if (child.IsFolder) SetSelectedRecursive(child, value);
                else if (IsFileVisible(child)) child.Selected = value;
        }

        private void ToggleExpand(Node node)
        {
            if (node == null || !node.IsFolder || FilterActive) return;
            node.Expanded = !node.Expanded;
            RefreshList();
        }

        private void SetAllExpanded(bool expanded)
        {
            void Walk(Node parent)
            {
                foreach (Node folder in parent.Children.Where(n => n.IsFolder))
                {
                    folder.Expanded = expanded;
                    Walk(folder);
                }
            }
            Walk(_root);
            RefreshList();
        }

        // Recompute counts, rebuild the flattened visible list, repaint.
        private void RefreshList()
        {
            _folderCounts.Clear();
            CountFolder(_root);

            _visibleRows.Clear();
            if (SearchActive) // Flat list of matching bundles.
                _visibleRows.AddRange(_allFiles
                    .Where(f => RelativePath(f).IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0 && IsFileVisible(f))
                    .OrderBy(RelativePath, StringComparer.OrdinalIgnoreCase)
                    .Select(f => new Row { Node = f, Depth = 0 }));
            else BuildTreeRows(_root, 0);

            if (_listView == null) return;
            // Taller rows while searching so the two-line filename + path entry fits.
            int rowHeight = SearchActive ? SearchRowHeight : RowHeight;
            if (_listView.itemHeight != rowHeight) _listView.itemHeight = rowHeight;
            _listView.itemsSource = _visibleRows;
            _listView.Refresh();

            int total = _allFiles.Count(f => f.Selected);
            _statusLabel.text = total > 0 ? Plural(total, "bundle") + " selected" : "Nothing selected";
            _statusLabel.style.color = total > 0 ? Color.white : MutedColor;
            _statusLabel.style.unityFontStyleAndWeight = total > 0 ? FontStyle.Bold : FontStyle.Normal;
            _extractButton.text = total > 0 ? $"Extract  ({total})" : "Extract";
            _extractButton.SetEnabled(total > 0);
        }

        // Per-folder visible + selected counts, both aware of the active type filter.
        private (int total, int selected) CountFolder(Node node)
        {
            if (!node.IsFolder)
            {
                bool visible = IsFileVisible(node);
                return (visible ? 1 : 0, visible && node.Selected ? 1 : 0);
            }
            int total = 0, selected = 0;
            foreach (Node child in node.Children)
            {
                var (t, s) = CountFolder(child);
                total += t;
                selected += s;
            }
            return _folderCounts[node] = (total, selected);
        }

        // With a filter on, branches are forced open and empty folders pruned.
        private bool BuildTreeRows(Node folder, int depth)
        {
            bool emitted = false;
            foreach (Node child in folder.Children)
            {
                if (child.IsFolder)
                {
                    int before = _visibleRows.Count;
                    _visibleRows.Add(new Row { Node = child, Depth = depth });
                    bool sub = (FilterActive || child.Expanded) && BuildTreeRows(child, depth + 1);
                    if (FilterActive && !sub) _visibleRows.RemoveRange(before, _visibleRows.Count - before);
                    else emitted = true;
                }
                else if (IsFileVisible(child))
                {
                    _visibleRows.Add(new Row { Node = child, Depth = depth });
                    emitted = true;
                }
            }
            return emitted;
        }

        private string RelativePath(Node file)
        {
            string basePath = BuildPath;
            return file.FullPath != null && file.FullPath.Length > basePath.Length
                ? file.FullPath.Substring(basePath.Length).TrimStart('/')
                : file.Name;
        }

        private void ExtractSelected()
        {
            string[] paths = _allFiles.Where(f => f.Selected).Select(f => f.FullPath).ToArray();
            if (paths.Length == 0)
            {
                EditorUtility.DisplayDialog("Extract Bundles", "Select at least one bundle to extract.", "OK");
                return;
            }
            if (!EditorUtility.DisplayDialog("Extract Bundles", $"Extract {Plural(paths.Length, "bundle")} (dependencies included)?", "Extract", "Cancel"))
                return;

            try
            {
                if (!Dumper.Initialize())
                {
                    ShowError("Dumper failed to initialize. Check the console for details.");
                    return;
                }
                ExtractionRequest request = Dumper.ExtractAssetsInBackground(paths);
                if (request == null) ShowError("Failed to start the extraction. Check the console for details.");
                else
                    request.Completed += r => EditorUtility.DisplayDialog(r.Succeeded ? "Success" : "Error",
                        r.Succeeded ? "Assets extracted successfully." : "Failed to extract assets. Check the console for details.", "OK");
            }
            catch (Exception ex)
            {
                Debug.LogError($"Error running AssetRipper: {ex}");
                ShowError($"Error running AssetRipper:\n{ex.Message}");
            }
        }
    }
}
