using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace DivineDragon
{
    public static class SyncOperationRunner
    {
        public static void Run(
            string targetDir,
            string sourceDir,
            SyncOperations operations,
            IEnumerable<string> directoriesToCreate,
            IEnumerable<ScriptUtils.ScriptMapping> stubMappings,
            IDictionary<string, string> shaderGuidRemaps = null,
            bool uncompressedTextures = false,
            bool scanOrphanReferences = false,
            bool noMipmaps = false)
        {
            if (operations == null) throw new ArgumentNullException(nameof(operations));
            if (string.IsNullOrEmpty(targetDir)) throw new ArgumentException("Target directory is required", nameof(targetDir));
            if (string.IsNullOrEmpty(sourceDir)) throw new ArgumentException("Source directory is required", nameof(sourceDir));

            var timing = operations.Timing;
            var stopwatch = Stopwatch.StartNew();
            var createdDirectories = new HashSet<string>();
            foreach (var dir in directoriesToCreate ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrEmpty(dir))
                    continue;
                var normalized = Path.GetFullPath(dir);
                if (!Directory.Exists(normalized))
                    createdDirectories.Add(normalized);
                Directory.CreateDirectory(normalized);
            }
            timing.DirectoryCreateMs = stopwatch.ElapsedMilliseconds;
            Debug.Log($"[GUID Sync] Directory creation took: {timing.DirectoryCreateMs}ms");

            // Assets the project already has under another GUID; only reads metas.
            stopwatch.Restart();
            var synchronizer = new GuidSynchronizer(targetDir, sourceDir);
            synchronizer.PrepareMappings();
            long prepareMs = stopwatch.ElapsedMilliseconds;

            // Copy, fixing up text files in memory. \uXXXX unescaping goes first: the GUID edits expect unescaped text.
            stopwatch.Restart();
            var edits = new CopyEdits(sourceDir, targetDir, stubMappings, shaderGuidRemaps, uncompressedTextures, noMipmaps, synchronizer);
            ExecuteCopies(operations.Copies, edits);
            timing.CopyMs = stopwatch.ElapsedMilliseconds;
            operations.ScriptRemaps.AddRange(edits.ScriptRemaps);
            Debug.Log($"[GUID Sync] Copy and fix-up took: {timing.CopyMs}ms ({operations.Copies.Count} files; " +
                      $"{edits.Unescaped} unescaped, {edits.ScriptRemaps.Count} script remaps, {edits.ShaderFiles} pointed at existing shaders, " +
                      $"{edits.Textures} texture import settings changed)");

            stopwatch.Restart();
            synchronizer.Finish(operations, scanOrphanReferences);
            long guidMs = prepareMs + stopwatch.ElapsedMilliseconds;
            Debug.Log($"[GUID Sync] GUID mapping (outside the copy) took: {guidMs}ms");
            timing.GuidTotalMs = guidMs;
            // The report window shows Analyze and Apply; all of it counts as Apply.
            timing.GuidApplyMs = guidMs;

            stopwatch.Restart();
            foreach (var dir in createdDirectories.OrderByDescending(d => d.Length))
            {
                if (!Directory.Exists(dir) || Directory.EnumerateFileSystemEntries(dir).Any())
                    continue;
                try { Directory.Delete(dir); }
                catch (Exception ex) { Debug.LogWarning($"Failed to delete empty directory {dir}: {ex.Message}"); }
            }
            timing.CleanupMs = stopwatch.ElapsedMilliseconds;
            Debug.Log($"[GUID Sync] Directory cleanup took: {timing.CleanupMs}ms");
        }

        private static void ExecuteCopies(IList<CopyAssetOperation> copies, CopyEdits edits)
        {
            // Capped at ProcessorCount to avoid thrashing the disk.
            var failures = new ConcurrentQueue<(string source, string target, Exception ex)>();
            Parallel.ForEach(copies, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, copy =>
            {
                try
                {
                    if (edits.Applies(copy))
                    {
                        string content = File.ReadAllText(copy.SourcePath);
                        string updated = edits.Apply(copy, content);
                        copy.HasNoGuidReferences = copy.Kind == FileType.Asset && !GuidText.MayContainGuids(updated);
                        if (!ReferenceEquals(updated, content))
                        {
                            File.WriteAllText(copy.TargetPath, updated);
                            return;
                        }
                    }
                    // Unchanged files are copied byte for byte.
                    File.Copy(copy.SourcePath, copy.TargetPath, true);
                }
                catch (Exception ex)
                {
                    failures.Enqueue((copy.SourcePath, copy.TargetPath, ex));
                }
            });

            if (failures.IsEmpty)
                return;
            foreach (var (source, target, ex) in failures)
                Debug.LogError($"Failed to copy asset {source} -> {target}: {ex.Message}");
            throw failures.First().ex;
        }

        /// <summary>The in-memory fix-ups applied to copied files. Thread-safe.</summary>
        private sealed class CopyEdits
        {
            private readonly string _sourceDir;
            private readonly string _targetDir;
            private readonly Dictionary<string, ScriptUtils.ScriptMapping> _stubScripts = new Dictionary<string, ScriptUtils.ScriptMapping>();
            private readonly IDictionary<string, string> _shaderRemaps;
            private readonly bool _uncompressedTextures;
            private readonly bool _noMipmaps;
            private readonly GuidSynchronizer _synchronizer;
            private readonly ConcurrentBag<ScriptRemapOperation> _scriptRemaps = new ConcurrentBag<ScriptRemapOperation>();
            private int _unescaped, _shaderFiles, _textures;

            public CopyEdits(string sourceDir, string targetDir, IEnumerable<ScriptUtils.ScriptMapping> stubMappings,
                IDictionary<string, string> shaderRemaps, bool uncompressedTextures, bool noMipmaps, GuidSynchronizer synchronizer)
            {
                _sourceDir = sourceDir;
                _targetDir = targetDir;
                _shaderRemaps = shaderRemaps ?? new Dictionary<string, string>();
                _uncompressedTextures = uncompressedTextures;
                _noMipmaps = noMipmaps;
                _synchronizer = synchronizer;
                foreach (var mapping in stubMappings ?? Enumerable.Empty<ScriptUtils.ScriptMapping>())
                {
                    if (!string.IsNullOrEmpty(mapping.StubGuid))
                        _stubScripts[mapping.StubGuid] = mapping;
                }
            }

            public IReadOnlyCollection<ScriptRemapOperation> ScriptRemaps => _scriptRemaps;
            public int Unescaped => _unescaped;
            public int ShaderFiles => _shaderFiles;
            public int Textures => _textures;

            /// <summary>Whether the file is read as text; binary assets can't hold any of these edits.</summary>
            public bool Applies(CopyAssetOperation copy) => copy.Kind == FileType.Meta
                ? _uncompressedTextures || _noMipmaps
                : UnityFileUtils.ShouldScanForReferences(copy.TargetPath);

            /// <summary>Returns <paramref name="content"/> itself when nothing changed.</summary>
            public string Apply(CopyAssetOperation copy, string content)
            {
                if (string.IsNullOrEmpty(content))
                    return content;

                if (copy.Kind == FileType.Meta)
                {
                    if (content.IndexOf("TextureImporter:", StringComparison.Ordinal) < 0)
                        return content;
                    string edited = content;
                    if (_uncompressedTextures)
                        edited = SetIntegerFields(edited, "textureCompression: ");
                    if (_noMipmaps)
                        edited = SetIntegerFields(edited, "enableMipMap: ");
                    if (!ReferenceEquals(edited, content))
                        Interlocked.Increment(ref _textures);
                    return edited;
                }

                string result = content;
                if (result.IndexOf("\\u", StringComparison.Ordinal) >= 0)
                {
                    string normalized = YamlStringNormalizer.Normalize(result);
                    if (!ReferenceEquals(normalized, result))
                    {
                        result = normalized;
                        Interlocked.Increment(ref _unescaped);
                    }
                }

                if (!GuidText.MayContainGuids(result))
                    return result;

                if (_stubScripts.Count > 0)
                    result = RemapStubScripts(copy, result);

                string remapped = GuidText.Replace(result, _shaderRemaps);
                if (!ReferenceEquals(remapped, result))
                {
                    result = remapped;
                    Interlocked.Increment(ref _shaderFiles);
                }

                return _synchronizer.RewriteReferences(copy.TargetPath, result);
            }

            // Points references to AssetRipper's stub scripts at the project's real scripts.
            private string RemapStubScripts(CopyAssetOperation copy, string content)
            {
                HashSet<string> recorded = null;
                return GuidText.Replace(content, (string oldGuid, long? fileId, out string realGuid, out long newFileId) =>
                {
                    newFileId = fileId ?? 0;
                    realGuid = null;
                    if (!_stubScripts.TryGetValue(oldGuid, out var mapping))
                        return false;

                    if (recorded == null)
                        recorded = new HashSet<string>();
                    if (recorded.Add(mapping.StubGuid))
                    {
                        _scriptRemaps.Add(new ScriptRemapOperation
                        {
                            AssetPath = copy.UnityPath,
                            ScriptType = mapping.TypeName,
                            StubGuid = mapping.StubGuid,
                            RealGuid = mapping.RealGuid,
                            StubScriptPath = UnityPathUtils.FromAbsolute(mapping.StubPath, _sourceDir),
                            RealScriptPath = UnityPathUtils.FromAbsolute(mapping.RealPath, _targetDir)
                        });
                    }

                    realGuid = mapping.RealGuid;
                    return true;
                });
            }

            /// <summary>Sets every integer field named <paramref name="key"/> in a texture meta to 0.</summary>
            private static string SetIntegerFields(string content, string key)
            {
                StringBuilder builder = null;
                int copied = 0, pos = 0;
                while ((pos = content.IndexOf(key, pos, StringComparison.Ordinal)) >= 0)
                {
                    int valueStart = pos + key.Length;
                    int valueEnd = valueStart;
                    while (valueEnd < content.Length && char.IsDigit(content[valueEnd]))
                        valueEnd++;
                    if (valueEnd > valueStart && !(valueEnd - valueStart == 1 && content[valueStart] == '0'))
                    {
                        if (builder == null)
                            builder = new StringBuilder(content.Length);
                        builder.Append(content, copied, valueStart - copied).Append('0');
                        copied = valueEnd;
                    }
                    pos = valueEnd;
                }
                return builder == null ? content : builder.Append(content, copied, content.Length - copied).ToString();
            }
        }
    }
}
