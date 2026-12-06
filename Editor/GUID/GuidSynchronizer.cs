using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;
using FileIdRemapKey = System.ValueTuple<string, long, long>;

namespace DivineDragon
{
    /// <summary>
    /// Points references in the ripped assets at the GUIDs and fileIDs the project already uses for the same paths.
    /// </summary>
    public class GuidSynchronizer
    {
        // Unity YAML object headers: --- !u!1 &1483090000831832
        private static readonly Regex YamlFileIdDefinitionRegex = new Regex(@"^--- !u!\d+ &(-?\d+)", RegexOptions.Multiline | RegexOptions.Compiled);

        private readonly string _mainProjectPath;
        private readonly string _subordinateProjectPath;
        // In the order found; subordinate GUID -> mapping.
        private readonly List<GuidMapping> _mappings = new List<GuidMapping>();
        private Dictionary<string, GuidMapping> _bySubordinateGuid;
        private HashSet<string> _subordinateGuids;

        private readonly ConcurrentDictionary<string, HashSet<string>> _fileUpdates =
            new ConcurrentDictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, HashSet<FileIdRemapKey>> _fileIdUpdates =
            new ConcurrentDictionary<string, HashSet<FileIdRemapKey>>(StringComparer.OrdinalIgnoreCase);

        private class GuidMapping
        {
            public string RelativePath; // of the .meta, relative to Assets
            public string MainGuid;
            public string SubordinateGuid;
            public long? MainMainObjectFileId;
            public long? SubordinateMainObjectFileId;
            public readonly Dictionary<long, long> FileIdMappings = new Dictionary<long, long>();
        }

        public GuidSynchronizer(string mainProjectPath, string subordinateProjectPath)
        {
            _mainProjectPath = NormalizeAssetsPath(mainProjectPath);
            _subordinateProjectPath = NormalizeAssetsPath(subordinateProjectPath);
        }

        /// <summary>Before copying: finds ripped assets the project already has under another GUID. Only reads metas.</summary>
        public void PrepareMappings()
        {
            var scanStopwatch = Stopwatch.StartNew();
            var subordinateMetas = ScanMetaFiles(_subordinateProjectPath);
            _subordinateGuids = new HashSet<string>(subordinateMetas.Values.Select(v => v.guid), StringComparer.OrdinalIgnoreCase);

            // Only project files at the same paths as ripped ones can need a mapping.
            // The planner skips an image the project has in another format (PNG vs TGA), so that copy is mapped too.
            foreach (var kvp in subordinateMetas)
            {
                if (IsSharePrivate(kvp.Key))
                    continue;
                var mainMetaPath = SyncOperationPlanner.FindExisting(Path.Combine(_mainProjectPath, kvp.Key));
                if (mainMetaPath == null
                    || !MetaFileParser.TryGetGuidAndMainFileId(mainMetaPath, out var mainGuid, out var mainFileId)
                    || mainGuid == kvp.Value.guid)
                    continue;
                _mappings.Add(new GuidMapping
                {
                    RelativePath = mainMetaPath.Substring(_mainProjectPath.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    MainGuid = mainGuid,
                    SubordinateGuid = kvp.Value.guid,
                    MainMainObjectFileId = mainFileId,
                    SubordinateMainObjectFileId = kvp.Value.fileId
                });
            }

            Parallel.ForEach(_mappings, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, PopulateFileIdMappings);
            Debug.Log($"[GUID Sync]     ScanProjects: {scanStopwatch.ElapsedMilliseconds}ms, found {_mappings.Count} mappings");

            _bySubordinateGuid = _mappings.ToDictionary(m => m.SubordinateGuid, m => m);
        }

        /// <summary>Points references in a copied asset's text at the project's GUIDs. Returns <paramref name="content"/> itself when unchanged.</summary>
        public string RewriteReferences(string targetPath, string content)
        {
            if (_bySubordinateGuid == null || _bySubordinateGuid.Count == 0 || !GuidText.MayContainGuids(content))
                return content;

            var replacedGuids = new HashSet<string>();
            var fileIdRemaps = new HashSet<FileIdRemapKey>();
            string result = GuidText.Replace(content, (string oldGuid, long? oldFileId, out string newGuid, out long finalFileId) =>
            {
                finalFileId = oldFileId ?? 0;
                newGuid = null;
                if (!_bySubordinateGuid.TryGetValue(oldGuid, out var mapping))
                    return false;
                newGuid = mapping.MainGuid;
                replacedGuids.Add(oldGuid);
                if (oldFileId.HasValue
                    && mapping.FileIdMappings.TryGetValue(oldFileId.Value, out var mappedFileId)
                    && mappedFileId != oldFileId.Value)
                {
                    finalFileId = mappedFileId;
                    fileIdRemaps.Add((oldGuid, oldFileId.Value, finalFileId));
                }
                return true;
            });

            if (replacedGuids.Count == 0)
                return content;
            _fileUpdates[targetPath] = replacedGuids;
            if (fileIdRemaps.Count > 0)
                _fileIdUpdates[targetPath] = fileIdRemaps;
            return result;
        }

        /// <summary>After copying: records what <see cref="RewriteReferences"/> changed, and optionally scans for orphans.</summary>
        public void Finish(SyncOperations operations, bool scanOrphanReferences)
        {
            if (operations == null)
                throw new ArgumentNullException(nameof(operations));

            RecordOperations(operations);
            Debug.Log($"[GUID Sync]     References pointed at existing assets in {_fileUpdates.Count} files");

            if (!scanOrphanReferences)
                return;

            // Only the files this extraction copied can hold the ripper's GUIDs.
            var copiedFiles = operations.Copies
                .Where(c => c.Kind == FileType.Asset && !c.HasNoGuidReferences && !string.IsNullOrEmpty(c.TargetPath))
                .Select(c => c.TargetPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            OrphanReferenceScanner.ScanAndRecord(_mainProjectPath, _subordinateGuids, operations, copiedFiles);
        }

        private void RecordOperations(SyncOperations operations)
        {
            var replacedGuids = new HashSet<string>(_fileUpdates.SelectMany(kvp => kvp.Value));
            foreach (var mapping in _mappings.Where(m => replacedGuids.Contains(m.SubordinateGuid)))
            {
                var assetPath = ToAssetPath(mapping.RelativePath);
                operations.GuidRemaps.Add(new GuidRemapOperation
                {
                    AssetPath = assetPath,
                    AssetName = Path.GetFileNameWithoutExtension(assetPath),
                    OldGuid = mapping.SubordinateGuid,
                    NewGuid = mapping.MainGuid
                });
            }

            foreach (var kvp in _fileUpdates)
            {
                foreach (var guid in kvp.Value)
                {
                    if (!_bySubordinateGuid.TryGetValue(guid, out var mapping))
                        continue;
                    var assetPath = ToAssetPath(mapping.RelativePath);
                    operations.Dependencies.Add(new DependencyOperation
                    {
                        AssetPath = ToReportPath(kvp.Key),
                        DependencyName = Path.GetFileNameWithoutExtension(assetPath),
                        DependencyPath = assetPath,
                        OldGuid = mapping.SubordinateGuid,
                        NewGuid = mapping.MainGuid
                    });
                }
            }

            foreach (var kvp in _fileIdUpdates)
            {
                foreach (var (guid, oldFileId, newFileId) in kvp.Value)
                {
                    operations.FileIdRemaps.Add(new FileIdRemapOperation
                    {
                        AssetPath = _bySubordinateGuid.TryGetValue(guid, out var mapping) ? ToAssetPath(mapping.RelativePath) : ToReportPath(kvp.Key),
                        Guid = guid,
                        OldFileId = oldFileId,
                        NewFileId = newFileId
                    });
                }
            }
        }

        // Meta path relative to Assets -> "Assets/..." path of its asset.
        private static string ToAssetPath(string relativePath)
        {
            var normalized = relativePath.Replace(Path.DirectorySeparatorChar, '/');
            if (!normalized.StartsWith("Assets/"))
                normalized = "Assets/" + normalized.TrimStart('/');
            return normalized.EndsWith(".meta") ? normalized.Substring(0, normalized.Length - ".meta".Length) : normalized;
        }

        private static string ToReportPath(string filePath)
        {
            int assetsIndex = filePath.IndexOf("Assets");
            return (assetsIndex >= 0 ? filePath.Substring(assetsIndex) : filePath).Replace('\\', '/');
        }

        private static string NormalizeAssetsPath(string projectPath)
        {
            if (string.IsNullOrEmpty(projectPath))
                return projectPath;
            var trimmed = projectPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.EndsWith("Assets") ? trimmed : Path.Combine(trimmed, "Assets");
        }

        // Every meta under assetsPath, keyed by path relative to it.
        private static Dictionary<string, (string guid, long? fileId)> ScanMetaFiles(string assetsPath)
        {
            var metaFiles = new Dictionary<string, (string, long?)>();
            if (!Directory.Exists(assetsPath))
            {
                Debug.LogWarning($"Assets folder not found at: {assetsPath}");
                return metaFiles;
            }

            foreach (var filePath in Directory.EnumerateFiles(assetsPath, "*.meta", SearchOption.AllDirectories))
            {
                if (!MetaFileParser.TryGetGuidAndMainFileId(filePath, out var guid, out var fileId))
                    continue;
                var relativePath = filePath.StartsWith(assetsPath, StringComparison.OrdinalIgnoreCase)
                    ? filePath.Substring(assetsPath.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    : UnityPathUtils.GetRelativePath(assetsPath, filePath);
                metaFiles[relativePath] = (guid, fileId);
            }
            return metaFiles;
        }

        private void PopulateFileIdMappings(GuidMapping mapping)
        {
            if (mapping.SubordinateMainObjectFileId.HasValue && mapping.MainMainObjectFileId.HasValue)
                mapping.FileIdMappings[mapping.SubordinateMainObjectFileId.Value] = mapping.MainMainObjectFileId.Value;

            var assetRelativePath = mapping.RelativePath.EndsWith(".meta")
                ? mapping.RelativePath.Substring(0, mapping.RelativePath.Length - ".meta".Length)
                : mapping.RelativePath;
            var mainAssetPath = Path.Combine(_mainProjectPath, assetRelativePath);
            var subordinateAssetPath = Path.Combine(_subordinateProjectPath, assetRelativePath);
            if (!File.Exists(mainAssetPath) || !File.Exists(subordinateAssetPath)
                || !UnityFileUtils.IsUnityYamlFile(mainAssetPath) || !UnityFileUtils.IsUnityYamlFile(subordinateAssetPath))
                return;

            var mainFileIds = ExtractFileIdDefinitions(mainAssetPath);
            var subordinateFileIds = ExtractFileIdDefinitions(subordinateAssetPath);
            if (mainFileIds.Count == 0 || subordinateFileIds.Count == 0)
                return;

            // Unity assigns fileIDs deterministically within an asset, so they are matched by order of appearance.
            int count = Math.Min(subordinateFileIds.Count, mainFileIds.Count);
            for (int i = 0; i < count; i++)
                mapping.FileIdMappings[subordinateFileIds[i]] = mainFileIds[i];
            if (subordinateFileIds.Count != mainFileIds.Count)
                Debug.LogWarning($"FileID count mismatch: source has {subordinateFileIds.Count}, destination has {mainFileIds.Count}");
        }

        // The distinct object fileIDs a YAML asset defines, in order.
        private static List<long> ExtractFileIdDefinitions(string filePath)
        {
            var fileIds = new List<long>();
            try
            {
                var unique = new HashSet<long>();
                foreach (Match match in YamlFileIdDefinitionRegex.Matches(File.ReadAllText(filePath)))
                {
                    if (long.TryParse(match.Groups[1].Value, out long fileId) && unique.Add(fileId))
                        fileIds.Add(fileId);
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"Failed to extract FileIDs from {filePath}: {ex.Message}");
            }
            return fileIds;
        }

        // Private dependencies relocated under Assets/Share/..._Resources are this tool's own layout, never remapped.
        private static bool IsSharePrivate(string relativePath)
        {
            var unityPath = UnityPathUtils.NormalizeAssetPath(relativePath);
            const string suffix = SyncOperationPlanner.PrivateFolderSuffix;
            return unityPath.StartsWith("Assets/Share/")
                && (unityPath.IndexOf("/" + suffix + "/") >= 0 || unityPath.EndsWith(suffix + ".meta"));
        }
    }
}
