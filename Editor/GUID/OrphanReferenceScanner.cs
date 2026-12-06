using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace DivineDragon
{
    /// <summary>
    /// Detects GUID references in project YAML that no asset can resolve, and suggests a fix by filename proximity.
    /// </summary>
    public static class OrphanReferenceScanner
    {
        // "m_Foo:" (or any YAML key, at any indent) on a line, for the field an orphan is under.
        private static readonly Regex KeyOnLineRegex = new Regex(@"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*:", RegexOptions.Compiled);

        // Fields that usually hold textures: suggestions under them are restricted to texture extensions.
        private static readonly HashSet<string> TextureFieldNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "m_AtlasTextures", "m_Texture", "m_MainTex", "m_AtlasTexture",
            "m_Sprite", "m_Cubemap", "m_Texture2D", "m_BaseMap",
        };

        private static readonly HashSet<string> TextureExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".psd", ".tga", ".tif", ".tiff", ".exr", ".hdr", ".bmp", ".gif", ".asset"
        };

        // AssetRipper's marker for a reference it could not resolve: there is nothing to suggest for it.
        private const string AssetRipperMissingGuid = "0000000deadbeef15deadf00d0000000";

        /// <param name="knownGuids">GUIDs of the AssetRipper output's metas.</param>
        /// <param name="files">Files to check (the ones an extraction just copied).</param>
        public static void ScanAndRecord(string mainAssetsPath, HashSet<string> knownGuids, SyncOperations operations, IReadOnlyCollection<string> files)
        {
            if (string.IsNullOrEmpty(mainAssetsPath) || !Directory.Exists(mainAssetsPath)) return;

            var totalStopwatch = Stopwatch.StartNew();
            // Main-project basenames for suggestions, built lazily.
            var mainIndex = new Lazy<FilenameIndex>(() => BuildMainFilenameIndex(mainAssetsPath));
            var scanned = files.Where(f => File.Exists(f) && !MetaFileParser.IsMetaFile(f) && UnityFileUtils.ShouldScanForReferences(f)).ToList();
            var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount };

            // 1. Parallel: candidates are GUIDs no ripped meta has. No Unity API.
            var perFileBag = new ConcurrentBag<FileOrphans>();
            Parallel.ForEach(scanned, parallelOptions, filePath =>
            {
                var found = ScanFileForOrphans(filePath, mainAssetsPath, knownGuids);
                if (found != null) perFileBag.Add(found);
            });
            var perFile = perFileBag.ToList();

            // 2. Main thread (AssetDatabase): drop candidates Unity resolves, e.g. packages and built-in resources.
            var resolvable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var guid in perFile.SelectMany(f => f.Ops).Select(o => o.op.OrphanGuid).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(guid)))
                    resolvable.Add(guid);
            }

            // 3. Parallel: suggest a fix for each confirmed orphan and apply it.
            int candidateOpCount = perFile.Sum(f => f.Ops.Count);
            var confirmedBag = new ConcurrentBag<OrphanReferenceOperation>();
            Parallel.ForEach(perFile, parallelOptions, file =>
            {
                var confirmed = file.Ops.Where(o => !resolvable.Contains(o.op.OrphanGuid)).ToList();
                if (confirmed.Count == 0) return;

                var refBaseName = Path.GetFileNameWithoutExtension(file.AbsolutePath); // e.g. "SystemBold SDF"
                Dictionary<string, string> substitutions = null;
                foreach (var (op, index) in confirmed)
                {
                    if (string.Equals(op.OrphanGuid, AssetRipperMissingGuid, StringComparison.OrdinalIgnoreCase)) continue;
                    AttachSuggestion(op, file.AbsolutePath, refBaseName, ContextKeyAt(file.Content, index), mainIndex.Value);
                    if (string.IsNullOrEmpty(op.SuggestedGuid) || string.Equals(op.SuggestedGuid, op.OrphanGuid, StringComparison.OrdinalIgnoreCase)) continue;
                    if (substitutions == null)
                        substitutions = new Dictionary<string, string>(StringComparer.Ordinal);
                    substitutions[op.OrphanGuid] = op.SuggestedGuid;
                }

                if (substitutions != null && TryWrite(file.AbsolutePath, GuidText.Replace(file.Content, substitutions), file.Content))
                {
                    foreach (var (op, _) in confirmed)
                    {
                        if (substitutions.ContainsKey(op.OrphanGuid)) op.WasAutoFixed = true;
                    }
                }

                foreach (var (op, _) in confirmed) confirmedBag.Add(op);
            });

            var ordered = confirmedBag.OrderBy(o => o.AssetPath, StringComparer.Ordinal).ThenBy(o => o.LineNumber).ToList();
            operations.OrphanReferences.AddRange(ordered);
            totalStopwatch.Stop();

            int autoFixed = ordered.Count(o => o.WasAutoFixed);
            int unresolved = ordered.Count - autoFixed;
            int droppedResolvable = candidateOpCount - ordered.Count;
            Debug.Log($"[GUID Sync] OrphanReferenceScanner: scanned {scanned.Count} files in {totalStopwatch.ElapsedMilliseconds}ms — {ordered.Count} confirmed orphans ({autoFixed} auto-fixed, {unresolved} need manual review), {droppedResolvable} candidate refs dropped as Unity-resolvable (packages/built-ins)");

            // The first few, so they're visible without opening the report window.
            int previewCount = Math.Min(5, ordered.Count);
            foreach (var o in ordered.Take(previewCount))
            {
                if (o.WasAutoFixed)
                    Debug.Log($"[GUID Sync] Auto-fixed orphan ref in {o.AssetPath}:{o.LineNumber} → {o.OrphanGuid} → {o.SuggestedGuid} ({o.SuggestedAssetPath})");
                else if (!string.IsNullOrEmpty(o.SuggestedGuid))
                    Debug.LogWarning(
                        $"[GUID Sync] Orphan ref in {o.AssetPath}:{o.LineNumber} → {o.OrphanGuid} " +
                        $"(suggested fix: {o.SuggestedGuid} = {o.SuggestedAssetPath} [{o.SuggestionReason}], could not apply — check write permissions)");
                else
                    Debug.LogWarning($"[GUID Sync] Orphan ref in {o.AssetPath}:{o.LineNumber} → {o.OrphanGuid} (no suggestion — manual fix required)");
            }
            if (ordered.Count > previewCount)
                Debug.Log($"[GUID Sync] ... and {ordered.Count - previewCount} more orphan references (see sync report)");
        }

        /// <summary>
        /// Candidate ops for the file with the index of each first occurrence; null when there are none.
        /// </summary>
        private static FileOrphans ScanFileForOrphans(string filePath, string mainAssetsPath, HashSet<string> knownGuids)
        {
            string content;
            try { content = File.ReadAllText(filePath); }
            catch { return null; }
            if (!GuidText.MayContainGuids(content))
                return null;

            var ops = new List<(OrphanReferenceOperation op, int index)>();
            var byGuid = new Dictionary<string, OrphanReferenceOperation>(StringComparer.Ordinal);
            string unityPath = null;
            int scannedTo = 0, line = 1;
            foreach (var (index, guid) in GuidText.Find(content))
            {
                if (knownGuids.Contains(guid)) continue;
                if (byGuid.TryGetValue(guid, out var existing))
                {
                    existing.Occurrences++;
                    continue;
                }
                var op = new OrphanReferenceOperation
                {
                    AssetPath = unityPath ?? (unityPath = ToUnityPath(filePath, mainAssetsPath)),
                    OrphanGuid = guid,
                    LineNumber = GuidText.LineOf(content, index, ref scannedTo, ref line),
                    Occurrences = 1,
                };
                byGuid[guid] = op;
                ops.Add((op, index));
            }

            return ops.Count == 0 ? null : new FileOrphans { AbsolutePath = filePath, Content = content, Ops = ops };
        }

        /// <summary>The most recent "key:" at or before <paramref name="index"/>, at any indent.</summary>
        private static string ContextKeyAt(string content, int index)
        {
            int lineEnd = index;
            while (lineEnd > 0)
            {
                int lineStart = content.LastIndexOf('\n', lineEnd - 1) + 1;
                var match = KeyOnLineRegex.Match(content.Substring(lineStart, lineEnd - lineStart));
                if (match.Success)
                    return match.Groups[1].Value;
                lineEnd = lineStart - 1;
            }
            return string.Empty;
        }

        private static bool TryWrite(string filePath, string rewritten, string content)
        {
            if (string.Equals(rewritten, content, StringComparison.Ordinal)) return false;
            try
            {
                File.WriteAllText(filePath, rewritten);
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[GUID Sync] Could not write orphan-fix to {filePath}: {ex.Message}");
                return false;
            }
        }

        private sealed class FileOrphans
        {
            public string AbsolutePath;
            public string Content;
            public List<(OrphanReferenceOperation op, int index)> Ops;
        }

        /// <summary>
        /// Finds a main-project file whose basename starts with the referencing file's; suggests only a clear winner.
        /// </summary>
        private static void AttachSuggestion(OrphanReferenceOperation op, string referencingPath, string refBaseName, string contextKey, FilenameIndex mainIndex)
        {
            if (string.IsNullOrEmpty(refBaseName)) return;

            string referencingFullPath = Path.GetFullPath(referencingPath);
            bool isTextureField = !string.IsNullOrEmpty(contextKey) && TextureFieldNames.Contains(contextKey);
            foreach (string prefix in EnumeratePrefixCandidates(refBaseName))
            {
                if (TryFindSuggestion(prefix, refBaseName, contextKey, isTextureField, referencingFullPath, mainIndex, op))
                    return;
            }
        }

        /// <summary>
        /// The basename, then with trailing tokens stripped one at a time, stopping before a single token.
        /// </summary>
        private static IEnumerable<string> EnumeratePrefixCandidates(string baseName)
        {
            yield return baseName;
            int lastSpace;
            while ((lastSpace = baseName.LastIndexOf(' ')) > 0)
            {
                baseName = baseName.Substring(0, lastSpace);
                if (baseName.IndexOf(' ') < 0) yield break;
                yield return baseName;
            }
        }

        private static bool TryFindSuggestion(string prefix, string refBaseNameOriginal, string contextKey, bool isTextureField,
            string referencingFullPath, FilenameIndex mainIndex, OrphanReferenceOperation op)
        {
            var prefixMatches = mainIndex.PrefixMatch(prefix);
            if (prefixMatches == null) return false;

            // A font asset isn't its own atlas.
            var filtered = prefixMatches
                .Where(e => !string.Equals(Path.GetFullPath(e.AbsolutePath), referencingFullPath, StringComparison.OrdinalIgnoreCase)
                            && (!isTextureField || TextureExtensions.Contains(Path.GetExtension(e.AbsolutePath))))
                .ToList();
            if (filtered.Count == 0) return false;

            // The least extra text past the prefix wins ("SystemBold SDF Atlas" over "SystemBoldJP SDF Atlas").
            filtered.Sort((a, b) => a.BaseName.Length.CompareTo(b.BaseName.Length));

            // Clear winner: the only result, strictly shorter than the runner-up, or a different extension.
            bool clearWinner = filtered.Count == 1
                || filtered[0].BaseName.Length != filtered[1].BaseName.Length
                || Path.GetExtension(filtered[0].AbsolutePath) != Path.GetExtension(filtered[1].AbsolutePath);
            if (!clearWinner) return false;

            var pick = filtered[0];
            op.SuggestedAssetPath = pick.UnityPath;
            op.SuggestedGuid = pick.Guid;
            string baseReason = string.Equals(prefix, refBaseNameOriginal, StringComparison.Ordinal) ? "name match" : $"name match (trimmed '{prefix}')";
            op.SuggestionReason = string.IsNullOrEmpty(contextKey) ? baseReason : $"{baseReason} + field '{contextKey}'";
            return true;
        }

        private static FilenameIndex BuildMainFilenameIndex(string mainAssetsPath)
        {
            var index = new FilenameIndex();
            foreach (var metaPath in Directory.EnumerateFiles(mainAssetsPath, "*.meta", SearchOption.AllDirectories))
            {
                var assetPath = metaPath.Substring(0, metaPath.Length - ".meta".Length);
                if (!File.Exists(assetPath) || !MetaFileParser.TryGetGuid(metaPath, out var guid) || string.IsNullOrEmpty(guid)) continue;
                index.Add(new FilenameEntry
                {
                    BaseName = Path.GetFileNameWithoutExtension(assetPath),
                    AbsolutePath = assetPath,
                    UnityPath = ToUnityPath(assetPath, mainAssetsPath),
                    Guid = guid,
                });
            }
            return index;
        }

        // "Assets/..." whatever the separators, tolerating a trailing slash on the root.
        private static string ToUnityPath(string absolutePath, string mainAssetsPath)
        {
            var normalized = absolutePath.Replace('\\', '/');
            var rootNormalized = mainAssetsPath.Replace('\\', '/').TrimEnd('/');
            int idx = normalized.IndexOf(rootNormalized, StringComparison.OrdinalIgnoreCase);
            return idx < 0 ? normalized : "Assets/" + normalized.Substring(idx + rootNormalized.Length).TrimStart('/');
        }

        private struct FilenameEntry
        {
            public string BaseName;
            public string AbsolutePath;
            public string UnityPath;
            public string Guid;
        }

        /// <summary>Main-project files bucketed by the first space-separated token of their basename.</summary>
        private class FilenameIndex
        {
            private readonly Dictionary<string, List<FilenameEntry>> _byFirstToken
                = new Dictionary<string, List<FilenameEntry>>(StringComparer.OrdinalIgnoreCase);

            public void Add(FilenameEntry entry)
            {
                if (string.IsNullOrEmpty(entry.BaseName)) return;
                string token = FirstToken(entry.BaseName);
                if (!_byFirstToken.TryGetValue(token, out var list))
                    _byFirstToken[token] = list = new List<FilenameEntry>();
                list.Add(entry);
            }

            public List<FilenameEntry> PrefixMatch(string baseName)
            {
                if (string.IsNullOrEmpty(baseName) || !_byFirstToken.TryGetValue(FirstToken(baseName), out var list)) return null;
                return list.Where(e => e.BaseName.StartsWith(baseName, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            private static string FirstToken(string baseName)
            {
                int space = baseName.IndexOf(' ');
                return space < 0 ? baseName : baseName.Substring(0, space);
            }
        }
    }
}
