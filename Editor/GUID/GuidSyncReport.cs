using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DivineDragon
{
    // The private camelCase fields are the JSON names used by existing GuidSyncReport_*.json files.

    [Serializable]
    public class AssemblySkipInfo
    {
        [SerializeField] private string assemblyName, folderPath;
        public string AssemblyName { get => assemblyName; set => assemblyName = value; }
        public string FolderPath { get => folderPath; set => folderPath = value; }
    }

    [Serializable]
    public class GuidMapping
    {
        [SerializeField] private string assetPath, assetName, oldGuid, newGuid;
        public string OldGuid { get => oldGuid; set => oldGuid = value; }
        public string NewGuid { get => newGuid; set => newGuid = value; }
        public string AssetName { get => assetName; set => assetName = value; }
        public string AssetPath { get => assetPath; set => assetPath = value; }
    }

    [Serializable]
    public class DependencyUpdate
    {
        [SerializeField] private string dependencyName, dependencyPath, oldGuid, newGuid;
        public string DependencyName { get => dependencyName; set => dependencyName = value; }
        public string DependencyPath { get => dependencyPath; set => dependencyPath = value; }
        public string OldGuid { get => oldGuid; set => oldGuid = value; }
        public string NewGuid { get => newGuid; set => newGuid = value; }
    }

    [Serializable]
    public class FileIdRemapping
    {
        [SerializeField] private string fileGuid, filePath;
        [SerializeField] private long oldFileId, newFileId;
        public string FileGuid { get => fileGuid; set => fileGuid = value; }
        public string FilePath { get => filePath; set => filePath = value; }
        public long OldFileId { get => oldFileId; set => oldFileId = value; }
        public long NewFileId { get => newFileId; set => newFileId = value; }
    }

    [Serializable]
    public class ScriptGuidRemapping
    {
        [SerializeField] private string assetPath, scriptType, stubScriptPath, realScriptPath, oldGuid, newGuid;
        public string TargetAssetPath { get => assetPath; set => assetPath = value; }
        public string ScriptType { get => scriptType; set => scriptType = value; }
        public string StubScriptPath { get => stubScriptPath; set => stubScriptPath = value; }
        public string RealScriptPath { get => realScriptPath; set => realScriptPath = value; }
        public string StubGuid { get => oldGuid; set => oldGuid = value; }
        public string RealGuid { get => newGuid; set => newGuid = value; }
    }

    [Serializable]
    public class OrphanReference
    {
        [SerializeField] private string assetPath, orphanGuid, suggestedAssetPath, suggestedGuid, suggestionReason;
        [SerializeField] private int lineNumber, occurrences;
        [SerializeField] private bool wasAutoFixed;
        public string AssetPath { get => assetPath; set => assetPath = value; }
        public string OrphanGuid { get => orphanGuid; set => orphanGuid = value; }
        public int LineNumber { get => lineNumber; set => lineNumber = value; }
        public int Occurrences { get => occurrences; set => occurrences = value; }
        public string SuggestedAssetPath { get => suggestedAssetPath; set => suggestedAssetPath = value; }
        public string SuggestedGuid { get => suggestedGuid; set => suggestedGuid = value; }
        public string SuggestionReason { get => suggestionReason; set => suggestionReason = value; }
        public bool WasAutoFixed { get => wasAutoFixed; set => wasAutoFixed = value; }
    }

    public class GuidSyncReport
    {
        private static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;

        public SyncOperations Operations { get; private set; }

        public List<string> NewFilesImported { get; private set; }
        public List<string> SkippedFiles { get; private set; }
        public List<string> DuplicateShaders { get; private set; }
        public List<AssemblySkipInfo> DuplicateAssemblies { get; private set; }
        public List<GuidMapping> Mappings { get; private set; }
        public List<FileIdRemapping> FileIdRemappings { get; private set; }
        public List<ScriptGuidRemapping> ScriptGuidRemappings { get; private set; }
        public Dictionary<string, List<DependencyUpdate>> FileDependencyUpdates { get; private set; }
        public List<OrphanReference> OrphanReferences { get; private set; }

        public string SummaryText { get; private set; }
        public SyncTiming Timing { get; private set; }

        private GuidSyncReport() { }

        [Serializable]
        private class ReportJsonPayload
        {
            public List<NewFileJson> newFiles;
            public List<string> skippedFiles;
            public List<GuidMapping> uuidMappings;
            public List<ScriptGuidRemapping> scriptGuidRemappings;
            public List<string> duplicateShaders;
            public List<AssemblySkipInfo> duplicateAssemblies;
            public List<FileIdRemapping> fileIdRemappings;
            public List<FileDependencyJson> fileDependencies;
            public List<OrphanReference> orphanReferences;
            public string summary;
            public string operationsJson;
            public SyncTiming timing;
        }

        [Serializable]
        private class FileDependencyJson
        {
            public string filePath;
            public List<DependencyUpdate> dependencies;
        }

        [Serializable]
        private class NewFileJson : FileDependencyJson
        {
            public List<FileIdRemapping> fileIdRemappings;
        }

        public static GuidSyncReport CreateFromOperations(SyncOperations operations)
        {
            var ops = operations ?? new SyncOperations();
            var report = new GuidSyncReport
            {
                Operations = ops,
                Timing = ops.Timing ?? new SyncTiming(),
                NewFilesImported = SortedPaths(ops.Copies.Where(c => c.IsNew && c.Kind == FileType.Asset).Select(c => c.UnityPath)),
                SkippedFiles = SortedPaths(ops.Skips
                    .Where(s => s.Reason != SkipReason.DuplicateAssembly && s.Reason != SkipReason.InvalidAssembly)
                    .Select(s => s.UnityPath)),
                DuplicateShaders = SortedPaths(ops.Skips.Where(s => s.Reason == SkipReason.DuplicateShader).Select(s => s.UnityPath)),
                DuplicateAssemblies = ops.Skips
                    .Where(s => s.Reason == SkipReason.DuplicateAssembly || s.Reason == SkipReason.InvalidAssembly)
                    .Select(s => new AssemblySkipInfo
                    {
                        AssemblyName = s.Reason == SkipReason.InvalidAssembly ? s.Details ?? "Invalid Assembly" : s.Details,
                        FolderPath = s.UnityPath
                    })
                    .ToList(),
                Mappings = ops.GuidRemaps
                    .Select(op => new GuidMapping { AssetPath = op.AssetPath, AssetName = op.AssetName, OldGuid = op.OldGuid, NewGuid = op.NewGuid })
                    .OrderBy(m => m.AssetPath, Cmp)
                    .ToList(),
                FileIdRemappings = ops.FileIdRemaps
                    .Select(op => new FileIdRemapping { FileGuid = op.Guid, FilePath = op.AssetPath, OldFileId = op.OldFileId, NewFileId = op.NewFileId })
                    .ToList(),
                ScriptGuidRemappings = ops.ScriptRemaps
                    .Select(op => new ScriptGuidRemapping
                    {
                        TargetAssetPath = op.AssetPath,
                        ScriptType = op.ScriptType,
                        StubScriptPath = op.StubScriptPath,
                        RealScriptPath = op.RealScriptPath,
                        StubGuid = op.StubGuid,
                        RealGuid = op.RealGuid
                    })
                    .ToList(),
                FileDependencyUpdates = ops.Dependencies
                    .GroupBy(d => d.AssetPath)
                    .ToDictionary(
                        g => g.Key,
                        g => g.Select(d => new DependencyUpdate
                        {
                            DependencyName = d.DependencyName,
                            DependencyPath = d.DependencyPath,
                            OldGuid = d.OldGuid,
                            NewGuid = d.NewGuid
                        }).OrderBy(d => d.DependencyName, Cmp).ToList(),
                        Cmp),
                OrphanReferences = ops.OrphanReferences
                    .Select(op => new OrphanReference
                    {
                        AssetPath = op.AssetPath,
                        OrphanGuid = op.OrphanGuid,
                        LineNumber = op.LineNumber,
                        Occurrences = op.Occurrences,
                        SuggestedAssetPath = op.SuggestedAssetPath,
                        SuggestedGuid = op.SuggestedGuid,
                        SuggestionReason = op.SuggestionReason,
                        WasAutoFixed = op.WasAutoFixed
                    })
                    .OrderBy(o => o.AssetPath, Cmp)
                    .ThenBy(o => o.LineNumber)
                    .ToList()
            };
            report.SummaryText = report.BuildSummary();
            return report;
        }

        public static GuidSyncReport FromJson(string json)
        {
            if (string.IsNullOrEmpty(json))
                return null;

            ReportJsonPayload p;
            try
            {
                p = JsonUtility.FromJson<ReportJsonPayload>(json);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Failed to parse GUID sync report JSON: {ex.Message}");
                return null;
            }

            if (p == null)
                return null;

            return new GuidSyncReport
            {
                Operations = new SyncOperations(),
                Timing = p.timing ?? new SyncTiming(),
                NewFilesImported = SortedPaths(NonEmpty(p.newFiles?.Select(n => n?.filePath))),
                SkippedFiles = SortedPaths(NonEmpty(p.skippedFiles)),
                DuplicateShaders = SortedPaths(NonEmpty(p.duplicateShaders)),
                DuplicateAssemblies = WithKey(p.duplicateAssemblies, a => a.FolderPath).OrderBy(a => a.FolderPath, Cmp).ToList(),
                Mappings = WithKey(p.uuidMappings, m => m.AssetPath).OrderBy(m => m.AssetName ?? string.Empty, Cmp).ToList(),
                FileIdRemappings = WithKey(p.fileIdRemappings, f => f.FilePath).ToList(),
                ScriptGuidRemappings = p.scriptGuidRemappings?.Where(s => s != null).ToList() ?? new List<ScriptGuidRemapping>(),
                FileDependencyUpdates = BuildDependencyDictionary(p),
                OrphanReferences = WithKey(p.orphanReferences, o => o.AssetPath)
                    .OrderBy(o => o.AssetPath, Cmp)
                    .ThenBy(o => o.LineNumber)
                    .ToList(),
                SummaryText = p.summary ?? string.Empty
            };
        }

        private static List<string> SortedPaths(IEnumerable<string> paths) => paths.Distinct(Cmp).OrderBy(p => p, Cmp).ToList();

        private static IEnumerable<string> NonEmpty(IEnumerable<string> items) =>
            (items ?? Enumerable.Empty<string>()).Where(s => !string.IsNullOrEmpty(s));

        private static IEnumerable<T> WithKey<T>(IEnumerable<T> items, Func<T, string> key) where T : class =>
            (items ?? Enumerable.Empty<T>()).Where(i => i != null && !string.IsNullOrEmpty(key(i)));

        private static string Lower(string s) => s?.ToLowerInvariant();

        private static Dictionary<string, List<DependencyUpdate>> BuildDependencyDictionary(ReportJsonPayload p)
        {
            var entries = (p.fileDependencies ?? Enumerable.Empty<FileDependencyJson>())
                .Concat(p.newFiles ?? Enumerable.Empty<NewFileJson>());

            return entries
                .Where(e => !string.IsNullOrEmpty(e?.filePath))
                .GroupBy(e => e.filePath, Cmp)
                .ToDictionary(
                    g => g.Key,
                    g => g.SelectMany(e => e.dependencies ?? Enumerable.Empty<DependencyUpdate>())
                        .Where(d => d != null && (!string.IsNullOrEmpty(d.DependencyName) || !string.IsNullOrEmpty(d.DependencyPath)))
                        .GroupBy(d => (Lower(d.DependencyName), Lower(d.DependencyPath), Lower(d.OldGuid), Lower(d.NewGuid)))
                        .Select(dupes => dupes.First())
                        .OrderBy(d => d.DependencyName ?? string.Empty, Cmp)
                        .ToList(),
                    Cmp);
        }

        private string BuildSummary()
        {
            var lines = new List<string>
            {
                $"New Files Imported: {NewFilesImported.Count}",
                $"Files Skipped: {SkippedFiles.Count}",
                $"Duplicate Shaders Skipped: {DuplicateShaders.Count}",
                $"Duplicate Assemblies Skipped: {DuplicateAssemblies.Count}",
                $"Script Stub Remappings: {ScriptGuidRemappings.Count}",
                $"UUID Mappings: {Mappings.Count}",
                $"FileID Remappings: {FileIdRemappings.Count}",
                $"Orphan References: {OrphanReferences.Count}"
            };
            if (Timing.TotalMs > 0)
                lines.Add($"Total Sync Time: {Timing.TotalMs} ms");
            if (Timing.AssetRipperMs > 0)
                lines.Add($"AssetRipper Duration: {Timing.AssetRipperMs} ms");
            return string.Join("\n", lines);
        }

        public string ToJson()
        {
            var remapsByFile = FileIdRemappings
                .Where(r => !string.IsNullOrEmpty(r.FilePath))
                .GroupBy(r => r.FilePath, Cmp)
                .ToDictionary(g => g.Key, g => g.ToList(), Cmp);

            var payload = new ReportJsonPayload
            {
                newFiles = NewFilesImported.Select(path => new NewFileJson
                {
                    filePath = path,
                    dependencies = FileDependencyUpdates.TryGetValue(path, out var deps) ? deps : new List<DependencyUpdate>(),
                    fileIdRemappings = remapsByFile.TryGetValue(path, out var remaps) ? remaps : new List<FileIdRemapping>()
                }).ToList(),
                skippedFiles = SkippedFiles,
                uuidMappings = Mappings,
                scriptGuidRemappings = ScriptGuidRemappings,
                duplicateShaders = DuplicateShaders,
                duplicateAssemblies = DuplicateAssemblies,
                fileIdRemappings = FileIdRemappings,
                fileDependencies = FileDependencyUpdates
                    .Select(kvp => new FileDependencyJson { filePath = kvp.Key, dependencies = kvp.Value })
                    .ToList(),
                orphanReferences = OrphanReferences,
                summary = SummaryText,
                operationsJson = JsonUtility.ToJson(Operations),
                timing = Timing
            };

            return JsonUtility.ToJson(payload, true);
        }
    }
}
