using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace DivineDragon
{
    public class SyncPlan
    {
        public SyncOperations Operations { get; } = new SyncOperations();
        public HashSet<string> DirectoriesToCreate { get; } = new HashSet<string>();
        public List<ScriptUtils.ScriptMapping> StubScriptMappings { get; } = new List<ScriptUtils.ScriptMapping>();

        /// <summary>Ripped shader GUID -> GUID of the same-named shader kept instead.</summary>
        public Dictionary<string, string> ShaderGuidRemaps { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public static class SyncOperationPlanner
    {
        internal const string PrivateFolderSuffix = "_Resources";
        private const string SharedScriptsRoot = "Assets/Scripts";

        private static readonly HashSet<string> AlwaysKeptExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".asmdef", ".asmref", ".dll", ".rsp"
        };

        private static readonly string[] ImageExtensions = { ".png", ".tga", ".bmp", ".jpg", ".exr", ".hdr" };

        /// <param name="roots">Assets needed; only files they reach are copied (scripts always). Null copies everything.</param>
        public static SyncPlan BuildPlan(string sourceDir, string targetDir, IReadOnlyCollection<string> roots = null)
        {
            if (string.IsNullOrEmpty(sourceDir)) throw new ArgumentException("Source directory is required", nameof(sourceDir));
            if (string.IsNullOrEmpty(targetDir)) throw new ArgumentException("Target directory is required", nameof(targetDir));

            var plan = new SyncPlan();
            var operations = plan.Operations;
            foreach (var dirPath in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
                plan.DirectoriesToCreate.Add(Path.Combine(targetDir, UnityPathUtils.GetRelativePath(sourceDir, dirPath)));

            var allFiles = Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories);
            // Meta path -> GUID (null if unreadable), so each ripped meta is parsed at most once.
            var metaGuids = new Dictionary<string, string>();

            var keptShaderGuids = ShaderUtils.GetExistingShaderGuids();
            var skipFolders = new HashSet<string>();
            var assemblySkips = IdentifyAssemblyConflicts(plan, sourceDir, allFiles, AssemblyUtils.GetExistingAssemblyNames(), skipFolders);

            var referenced = roots != null && roots.Count > 0 ? FindReferencedFiles(sourceDir, allFiles, roots, metaGuids) : null;

            // Loose game scripts (no asmdef, so IdentifyAssemblyConflicts misses them) are deduped against the whole project.
            var looseStubSkips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mapping in ScriptUtils.CreateStubToRealGuidMappings(sourceDir))
            {
                if (IsInSkippedFolder(mapping.StubPath, skipFolders))
                    continue; // already handled as a whole duplicate assembly
                plan.StubScriptMappings.Add(mapping);
                looseStubSkips.Add(mapping.StubPath);
                looseStubSkips.Add(mapping.StubPath + ".meta");
            }

            var relocationOverrides = BuildPrivateDependencyOverrides(sourceDir, allFiles, skipFolders, metaGuids);
            foreach (var relocated in relocationOverrides.Values)
            {
                var directory = Path.GetDirectoryName(relocated);
                if (!string.IsNullOrEmpty(directory))
                    plan.DirectoriesToCreate.Add(Path.Combine(targetDir, directory));
            }

            foreach (var filePath in allFiles)
            {
                if (IsInSkippedFolder(filePath, skipFolders) || looseStubSkips.Contains(filePath))
                    continue;

                bool isMetaFile = MetaFileParser.IsMetaFile(filePath);
                if (referenced != null && !referenced.Contains(StripMeta(Path.GetFullPath(filePath))))
                {
                    if (!isMetaFile)
                        operations.Skips.Add(Skip(UnityPathUtils.FromAbsolute(filePath, sourceDir), SkipReason.NotReferenced));
                    continue;
                }

                var relativeFile = NormalizeRelativePath(UnityPathUtils.GetRelativePath(sourceDir, filePath));
                if (relocationOverrides.TryGetValue(relativeFile, out var relocatedRelative))
                    relativeFile = relocatedRelative;
                string targetFilePath = Path.Combine(targetDir, relativeFile);
                string unityPath = UnityPathUtils.FromAbsolute(targetFilePath, targetDir);

                SkipReason? skip = ShouldSkipShader(keptShaderGuids, filePath, isMetaFile, plan.ShaderGuidRemaps, metaGuids) ? SkipReason.DuplicateShader
                    : FindExisting(targetFilePath) != null ? SkipReason.AlreadyExists
                    : (SkipReason?)null;
                if (skip.HasValue)
                {
                    if (!isMetaFile)
                        operations.Skips.Add(Skip(unityPath, skip.Value));
                    continue;
                }

                operations.Copies.Add(new CopyAssetOperation
                {
                    SourcePath = filePath,
                    TargetPath = targetFilePath,
                    UnityPath = unityPath,
                    IsNew = true,
                    Kind = isMetaFile ? FileType.Meta : FileType.Asset
                });
            }

            operations.Skips.AddRange(assemblySkips);
            return plan;
        }

        private static SkipAssetOperation Skip(string unityPath, SkipReason reason, string details = null)
            => new SkipAssetOperation { UnityPath = unityPath, Reason = reason, Details = details };

        private static string StripMeta(string path) => MetaFileParser.IsMetaFile(path) ? path.Substring(0, path.Length - ".meta".Length) : path;

        private static string MetaGuid(Dictionary<string, string> metaGuids, string metaPath)
        {
            if (!metaGuids.TryGetValue(metaPath, out var guid))
                metaGuids[metaPath] = guid = MetaFileParser.TryGetGuid(metaPath, out var parsed) ? parsed : null;
            return guid;
        }

        /// <summary>Files reachable from <paramref name="roots"/> plus their folders. Null if a root is missing, so everything is copied.</summary>
        private static HashSet<string> FindReferencedFiles(string sourceDir, string[] allFiles, IReadOnlyCollection<string> roots, Dictionary<string, string> metaGuids)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var byGuid = new Dictionary<string, string>(StringComparer.Ordinal);
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in allFiles)
            {
                string full = Path.GetFullPath(file);
                if (!MetaFileParser.IsMetaFile(full))
                    existing.Add(full);
                else if (MetaGuid(metaGuids, file) is string guid)
                    byGuid[guid] = StripMeta(full);
            }

            var queue = new Queue<string>();
            foreach (string root in roots)
            {
                string found = FindRoot(sourceDir, root, existing);
                if (found == null)
                {
                    Debug.LogWarning($"[GUID Sync] {root} is not in the export; copying everything instead of only what it references.");
                    return null;
                }
                queue.Enqueue(found);
            }

            var reached = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (queue.Count > 0)
            {
                string file = queue.Dequeue();
                if (!reached.Add(file) || !UnityFileUtils.ShouldScanForReferences(file))
                    continue;
                string content;
                try { content = File.ReadAllText(file); }
                catch (IOException) { continue; }
                foreach (var (_, guid) in GuidText.Find(content))
                {
                    if (byGuid.TryGetValue(guid, out string target) && !reached.Contains(target))
                        queue.Enqueue(target);
                }
            }

            reached.UnionWith(existing.Where(file => AlwaysKeptExtensions.Contains(Path.GetExtension(file))));

            string rootDir = Path.GetFullPath(sourceDir).TrimEnd('\\', '/');
            foreach (string file in reached.ToList())
            {
                for (string dir = Path.GetDirectoryName(file); dir != null && dir.Length > rootDir.Length && reached.Add(dir); dir = Path.GetDirectoryName(dir))
                {
                }
            }

            int kept = reached.Count(existing.Contains);
            Debug.Log($"[GUID Sync] Keeping {kept} of {existing.Count} exported files, the ones {roots.Count} requested asset(s) reference ({watch.ElapsedMilliseconds}ms)");
            return reached;
        }

        // AssetRipper keeps the catalog's paths but not always the extension (clips listed as .fbx come out as .anim).
        private static string FindRoot(string sourceDir, string projectPath, HashSet<string> existing)
        {
            string relative = projectPath.Replace('\\', '/');
            if (relative.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                relative = relative.Substring("Assets/".Length);
            string full = Path.GetFullPath(Path.Combine(sourceDir, relative));
            if (existing.Contains(full))
                return full;
            string directory = Path.GetDirectoryName(full);
            string stem = Path.GetFileNameWithoutExtension(full);
            if (directory == null || !Directory.Exists(directory))
                return null;
            return Directory.GetFiles(directory, stem + ".*")
                .Select(Path.GetFullPath)
                .FirstOrDefault(candidate => existing.Contains(candidate)
                    && string.Equals(Path.GetFileNameWithoutExtension(candidate), stem, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Moves non-shared dependencies of shared assets into a "&lt;shared asset&gt;_Resources" folder. Returns source -> relocated path.</summary>
        private static Dictionary<string, string> BuildPrivateDependencyOverrides(string sourceDir, string[] allFiles, HashSet<string> skipFolders, Dictionary<string, string> metaGuids)
        {
            var guidToUnityPath = new Dictionary<string, string>();
            var unityToRelative = new Dictionary<string, string>();
            var unityMetaToRelative = new Dictionary<string, string>();
            var assetFiles = new List<(string filePath, string unityPath)>();
            foreach (var file in allFiles)
            {
                if (IsInSkippedFolder(file, skipFolders))
                    continue;

                var unityPath = UnityPathUtils.FromAbsolute(file, sourceDir);
                var relativePath = NormalizeRelativePath(UnityPathUtils.GetRelativePath(sourceDir, file));
                if (MetaFileParser.IsMetaFile(file))
                {
                    unityMetaToRelative[unityPath] = relativePath;
                    var guid = MetaGuid(metaGuids, file);
                    var assetFile = file.Substring(0, file.Length - 5);
                    if (guid != null && File.Exists(assetFile))
                        guidToUnityPath[guid] = UnityPathUtils.FromAbsolute(assetFile, sourceDir);
                }
                else
                {
                    unityToRelative[unityPath] = relativePath;
                    assetFiles.Add((file, unityPath));
                }
            }

            // Asset -> the other assets it references.
            var dependencyGraph = new ConcurrentDictionary<string, HashSet<string>>();
            Parallel.ForEach(assetFiles, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, tuple =>
            {
                var (filePath, unityPath) = tuple;
                if (!UnityFileUtils.IsUnityYamlFile(filePath))
                    return;
                string content;
                try { content = File.ReadAllText(filePath); }
                catch { return; }

                HashSet<string> set = null;
                foreach (var (_, referencedGuid) in GuidText.Find(content))
                {
                    if (!guidToUnityPath.TryGetValue(referencedGuid, out var dependencyUnityPath) || dependencyUnityPath == unityPath)
                        continue;
                    if (set == null)
                        dependencyGraph[unityPath] = set = new HashSet<string>();
                    set.Add(dependencyUnityPath);
                }
            });

            var overrides = new Dictionary<string, string>();
            var visitedShare = new HashSet<string>();
            var queuedPrivate = new HashSet<string>();
            var queue = new Queue<(string assetUnity, string baseFolder)>();
            foreach (var assetUnity in unityToRelative.Keys)
            {
                if (IsShareUnityPath(assetUnity) && visitedShare.Add(assetUnity))
                    queue.Enqueue((assetUnity, GetDependencyBucket(assetUnity)));
            }

            while (queue.Count > 0)
            {
                var (currentUnity, baseFolder) = queue.Dequeue();
                if (!dependencyGraph.TryGetValue(currentUnity, out var dependencies))
                    continue;

                foreach (var dependencyUnity in dependencies)
                {
                    if (IsShareUnityPath(dependencyUnity))
                    {
                        if (visitedShare.Add(dependencyUnity))
                            queue.Enqueue((dependencyUnity, GetDependencyBucket(dependencyUnity)));
                        continue;
                    }

                    // Shared scripts stay where they are.
                    var normalizedDependency = UnityPathUtils.NormalizeAssetPath(dependencyUnity);
                    if (!unityToRelative.TryGetValue(dependencyUnity, out var dependencyRelative)
                        || normalizedDependency == SharedScriptsRoot || normalizedDependency.StartsWith(SharedScriptsRoot + "/")
                        || !normalizedDependency.StartsWith("Assets/") || normalizedDependency.Length <= 7)
                        continue;

                    var relocatedUnity = UnityPathUtils.NormalizeAssetPath($"{baseFolder}/{normalizedDependency.Substring(7)}");
                    if (relocatedUnity == dependencyUnity)
                        continue;
                    var relocatedRelative = NormalizeRelativePath(relocatedUnity.Substring(7));

                    // The first shared asset to reach a dependency keeps it.
                    if (!TryClaim(overrides, dependencyRelative, relocatedRelative))
                        continue;
                    if (unityMetaToRelative.TryGetValue(dependencyUnity + ".meta", out var dependencyMetaRelative)
                        && !TryClaim(overrides, dependencyMetaRelative, relocatedRelative + ".meta"))
                        continue;

                    if (queuedPrivate.Add(dependencyUnity))
                        queue.Enqueue((dependencyUnity, baseFolder));
                }
            }

            return overrides;
        }

        private static bool TryClaim(Dictionary<string, string> overrides, string relative, string relocated)
        {
            if (overrides.TryGetValue(relative, out var existing))
                return existing == relocated;
            overrides[relative] = relocated;
            return true;
        }

        // "Assets/Share/Foo/Bar.prefab" -> "Assets/Share/Foo/Bar_Resources".
        private static string GetDependencyBucket(string unityPath)
        {
            var normalized = UnityPathUtils.NormalizeAssetPath(unityPath);
            var lastDot = normalized.LastIndexOf('.');
            if (lastDot > normalized.LastIndexOf('/'))
                normalized = normalized.Substring(0, lastDot);
            return normalized.EndsWith(PrivateFolderSuffix) ? normalized : normalized + PrivateFolderSuffix;
        }

        private static bool IsShareUnityPath(string unityPath) => unityPath.StartsWith("Assets/Share/");

        private static string NormalizeRelativePath(string path)
            => path.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);

        private static bool IsInSkippedFolder(string path, HashSet<string> skipFolders)
            => skipFolders.Any(folder => AssemblyUtils.IsPathInFolder(path, folder));

        /// <summary>Skips the folders of ripped assemblies the project already has, or that have no name.</summary>
        private static List<SkipAssetOperation> IdentifyAssemblyConflicts(SyncPlan plan, string sourceDir, string[] allFiles,
            HashSet<string> existingAssemblyNames, HashSet<string> skipFolders)
        {
            var skips = new List<SkipAssetOperation>();
            foreach (var filePath in allFiles.Where(AssemblyUtils.IsAssemblyDefinitionFile))
            {
                string assemblyName = AssemblyUtils.ExtractAssemblyName(filePath);
                bool invalid = string.IsNullOrEmpty(assemblyName);
                if (!invalid && !existingAssemblyNames.Contains(assemblyName))
                    continue;

                string assemblyFolder = AssemblyUtils.GetAssemblyFolder(filePath);
                if (!invalid)
                    plan.StubScriptMappings.AddRange(ScriptUtils.CreateStubToRealGuidMappings(assemblyFolder));
                skipFolders.Add(assemblyFolder);
                skips.Add(Skip(UnityPathUtils.NormalizeAssetPath(UnityPathUtils.GetRelativePath(sourceDir, assemblyFolder)),
                    invalid ? SkipReason.InvalidAssembly : SkipReason.DuplicateAssembly,
                    invalid ? "Invalid/Empty Assembly" : assemblyName));
            }
            return skips;
        }

        /// <summary>Skips a ripped shader when one with the same name is already kept, remapping its GUID.</summary>
        private static bool ShouldSkipShader(Dictionary<string, string> keptShaderGuids, string filePath, bool isMetaFile,
            Dictionary<string, string> guidRemaps, Dictionary<string, string> metaGuids)
        {
            string shaderFile = isMetaFile ? filePath.Substring(0, filePath.Length - 5) : filePath;
            if (!ShaderUtils.IsShaderFile(shaderFile))
                return false;
            var shader = ShaderUtils.ExtractShaderName(shaderFile);
            if (string.IsNullOrEmpty(shader))
                return false;

            var rippedGuid = MetaGuid(metaGuids, shaderFile + ".meta");
            if (!keptShaderGuids.TryGetValue(shader, out var keptGuid))
            {
                // First copy of this shader: keep it, and send later duplicates in this rip to it.
                keptShaderGuids[shader] = rippedGuid;
                return false;
            }

            // This is the copy being kept (its .shader or its .meta).
            if (!string.IsNullOrEmpty(rippedGuid) && string.Equals(rippedGuid, keptGuid, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrEmpty(rippedGuid) && !string.IsNullOrEmpty(keptGuid))
                guidRemaps[rippedGuid] = keptGuid;
            return true;
        }

        /// <summary>The project's copy of the target, possibly under another image format, or null.</summary>
        internal static string FindExisting(string targetPath)
        {
            if (File.Exists(targetPath))
                return targetPath;

            bool isMeta = targetPath.EndsWith(".meta", StringComparison.OrdinalIgnoreCase);
            string assetPath = isMeta ? targetPath.Substring(0, targetPath.Length - 5) : targetPath;
            string extension = Path.GetExtension(assetPath);
            if (!ImageExtensions.Any(e => string.Equals(e, extension, StringComparison.OrdinalIgnoreCase)))
                return null;

            string stem = assetPath.Substring(0, assetPath.Length - extension.Length);
            return ImageExtensions.Select(other => stem + other + (isMeta ? ".meta" : "")).FirstOrDefault(File.Exists);
        }
    }
}
