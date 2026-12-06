using System;
using System.Collections.Generic;

namespace DivineDragon
{
    public enum SkipReason { AlreadyExists, DuplicateShader, DuplicateAssembly, InvalidAssembly, NotReferenced, Other }

    public enum FileType { Asset, Meta }

    [Serializable]
    public class SyncTiming
    {
        public long AssetRipperMs;
        public long PlanMs;
        public long ExecutionMs;
        public long ReportMs;
        public long TotalMs;

        public long DirectoryCreateMs;
        public long CopyMs;
        public long ScriptRemapMs;
        public long GuidAnalyzeMs;
        public long GuidApplyMs;
        public long GuidTotalMs;
        public long CleanupMs;
    }

    [Serializable]
    public class CopyAssetOperation
    {
        public string SourcePath { get; set; }
        public string TargetPath { get; set; }
        public string UnityPath { get; set; }
        public bool IsNew { get; set; }
        public FileType Kind { get; set; }
        /// <summary>Set when the copy step read the file and found no GUID references, so later passes skip it.</summary>
        public bool HasNoGuidReferences { get; set; }
    }

    [Serializable]
    public class SkipAssetOperation
    {
        public string UnityPath { get; set; }
        public SkipReason Reason { get; set; }
        public string Details { get; set; }
    }

    [Serializable]
    public class GuidRemapOperation
    {
        public string AssetPath { get; set; }
        public string AssetName { get; set; }
        public string OldGuid { get; set; }
        public string NewGuid { get; set; }
    }

    [Serializable]
    public class FileIdRemapOperation
    {
        public string AssetPath { get; set; }
        public string Guid { get; set; }
        public long OldFileId { get; set; }
        public long NewFileId { get; set; }
    }

    [Serializable]
    public class DependencyOperation
    {
        public string AssetPath { get; set; }
        public string DependencyName { get; set; }
        public string DependencyPath { get; set; }
        public string OldGuid { get; set; }
        public string NewGuid { get; set; }
    }

    [Serializable]
    public class ScriptRemapOperation
    {
        public string AssetPath { get; set; }
        public string ScriptType { get; set; }
        public string StubGuid { get; set; }
        public string RealGuid { get; set; }
        public string StubScriptPath { get; set; }
        public string RealScriptPath { get; set; }
    }

    /// <summary>
    /// A GUID reference in a project YAML file that resolves to no meta in either the project or the AssetRipper output.
    /// </summary>
    [Serializable]
    public class OrphanReferenceOperation
    {
        /// <summary>Unity-style path of the file that contains the dead reference.</summary>
        public string AssetPath { get; set; }
        public string OrphanGuid { get; set; }
        /// <summary>1-based line of the first occurrence.</summary>
        public int LineNumber { get; set; }
        public int Occurrences { get; set; }
        public string SuggestedAssetPath { get; set; }
        public string SuggestedGuid { get; set; }
        /// <summary>Why SuggestedGuid was picked ("name match", etc.). Empty when no suggestion.</summary>
        public string SuggestionReason { get; set; }
        /// <summary>Set when the scanner already rewrote the file in place using SuggestedGuid.</summary>
        public bool WasAutoFixed { get; set; }
    }

    [Serializable]
    public class SyncOperations
    {
        public List<CopyAssetOperation> Copies { get; } = new List<CopyAssetOperation>();
        public List<SkipAssetOperation> Skips { get; } = new List<SkipAssetOperation>();
        public List<GuidRemapOperation> GuidRemaps { get; } = new List<GuidRemapOperation>();
        public List<FileIdRemapOperation> FileIdRemaps { get; } = new List<FileIdRemapOperation>();
        public List<DependencyOperation> Dependencies { get; } = new List<DependencyOperation>();
        public List<ScriptRemapOperation> ScriptRemaps { get; } = new List<ScriptRemapOperation>();
        public List<OrphanReferenceOperation> OrphanReferences { get; } = new List<OrphanReferenceOperation>();
        public SyncTiming Timing { get; } = new SyncTiming();
    }
}
