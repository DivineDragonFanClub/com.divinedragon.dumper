using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace DivineDragon
{
    public static class ScriptUtils
    {
        private static readonly Regex NamespaceRegex = new Regex(@"^\s*namespace\s+([^\s{]+)", RegexOptions.Multiline);
        private static readonly Regex ClassRegex = new Regex(@"^\s*public\s+(?:partial\s+)?(?:abstract\s+)?(?:sealed\s+)?class\s+([^\s:<{]+)", RegexOptions.Multiline);
        private static readonly Regex StubCommentRegex = new Regex(@"Dummy class\.", RegexOptions.IgnoreCase);

        // Full type name per script path, reused while the file's timestamp and size are unchanged.
        private static readonly Dictionary<string, (DateTime mtime, long length, string fullName)> s_TypeNameCache
            = new Dictionary<string, (DateTime, long, string)>(StringComparer.Ordinal);

        public class ScriptMapping
        {
            public string StubGuid { get; set; }
            public string RealGuid { get; set; }
            public string TypeName { get; set; }
            public string StubPath { get; set; }
            public string RealPath { get; set; }
        }

        public static List<ScriptMapping> CreateStubToRealGuidMappings(string stubFolderPath)
        {
            var mappings = new List<ScriptMapping>();
            var stubScripts = Directory.GetFiles(stubFolderPath, "*.cs", SearchOption.AllDirectories).Where(IsStubScript).ToList();
            if (stubScripts.Count == 0)
                return mappings;

            // Built once per merge rather than per stub.
            Dictionary<string, MonoScript> projectScripts = null;
            var unresolved = new List<string>();
            foreach (var stubScript in stubScripts)
            {
                string typeName = ExtractFullTypeName(stubScript);
                if (typeName == null || !MetaFileParser.TryGetGuid(stubScript + ".meta", out string stubGuid) || string.IsNullOrEmpty(stubGuid))
                    continue;

                projectScripts ??= IndexProjectScripts();
                string path = projectScripts.TryGetValue(typeName, out MonoScript script) ? AssetDatabase.GetAssetPath(script) : null;
                string realGuid = string.IsNullOrEmpty(path) ? null : AssetDatabase.AssetPathToGUID(path);
                if (string.IsNullOrEmpty(realGuid))
                {
                    unresolved.Add(typeName);
                    continue;
                }
                mappings.Add(new ScriptMapping
                {
                    StubGuid = stubGuid,
                    RealGuid = realGuid,
                    TypeName = typeName,
                    StubPath = stubScript,
                    RealPath = NormalizeAbsolutePath(path)
                });
            }

            Debug.Log($"Mapped {mappings.Count} stub scripts to the project's real scripts.");
            if (unresolved.Count > 0)
                Debug.LogWarning($"Failed to resolve real scripts for {unresolved.Count} stub(s); their GUIDs are not remapped:\n{string.Join("\n", unresolved)}");
            return mappings;
        }

        /// <summary>The project's MonoScripts by the full name of the class they define.</summary>
        private static Dictionary<string, MonoScript> IndexProjectScripts()
        {
            var byTypeName = new Dictionary<string, MonoScript>(StringComparer.Ordinal);
            foreach (MonoScript script in MonoImporter.GetAllRuntimeMonoScripts())
            {
                Type type = script != null ? script.GetClass() : null;
                if (type?.FullName != null && typeof(UnityEngine.Object).IsAssignableFrom(type) && !byTypeName.ContainsKey(type.FullName))
                    byTypeName.Add(type.FullName, script);
            }
            return byTypeName;
        }

        private static bool IsStubScript(string scriptPath)
        {
            try { return StubCommentRegex.IsMatch(File.ReadAllText(scriptPath)); }
            catch { return false; }
        }

        private static string ExtractFullTypeName(string scriptPath)
        {
            var info = new FileInfo(scriptPath);
            if (!info.Exists)
                return null;
            if (s_TypeNameCache.TryGetValue(scriptPath, out var cached) && cached.mtime == info.LastWriteTimeUtc && cached.length == info.Length)
                return cached.fullName;

            string fullName = null;
            try
            {
                string content = File.ReadAllText(scriptPath);
                Match classMatch = ClassRegex.Match(content);
                if (classMatch.Success)
                {
                    Match namespaceMatch = NamespaceRegex.Match(content);
                    fullName = (namespaceMatch.Success ? namespaceMatch.Groups[1].Value + "." : "") + classMatch.Groups[1].Value;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Failed to extract type info from {scriptPath}: {ex.Message}");
            }
            s_TypeNameCache[scriptPath] = (info.LastWriteTimeUtc, info.Length, fullName);
            return fullName;
        }

        private static string NormalizeAbsolutePath(string path)
        {
            try { return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(Application.dataPath, "..", path)).Replace('\\', '/'); }
            catch { return path.Replace('\\', '/'); }
        }
    }
}
