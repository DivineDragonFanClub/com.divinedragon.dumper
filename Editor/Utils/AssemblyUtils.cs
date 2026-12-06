using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor.Compilation;
using UnityEngine;

namespace DivineDragon
{
    public static class AssemblyUtils
    {
        [Serializable]
        private class AssemblyDefinition
        {
            public string name;
        }

        public static HashSet<string> GetExistingAssemblyNames()
        {
            var assemblyNames = new HashSet<string>(CompilationPipeline.GetAssemblies().Select(a => a.name), StringComparer.OrdinalIgnoreCase);
            Debug.Log($"Found {assemblyNames.Count} existing assemblies in project");
            return assemblyNames;
        }

        /// <returns>The asmdef's name, or null if it is missing, blank or unreadable.</returns>
        public static string ExtractAssemblyName(string asmdefPath)
        {
            if (!File.Exists(asmdefPath))
                return null;
            try
            {
                string name = JsonUtility.FromJson<AssemblyDefinition>(File.ReadAllText(asmdefPath))?.name;
                return string.IsNullOrWhiteSpace(name) ? null : name;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Failed to extract assembly name from {asmdefPath}: {ex.Message}");
                return null;
            }
        }

        public static bool IsAssemblyDefinitionFile(string filePath) =>
            !string.IsNullOrEmpty(filePath) && filePath.EndsWith(".asmdef", StringComparison.OrdinalIgnoreCase);

        public static string GetAssemblyFolder(string asmdefPath) => Path.GetDirectoryName(asmdefPath);

        public static bool IsPathInFolder(string filePath, string folderPath)
        {
            var normalizedFile = Path.GetFullPath(filePath).Replace('\\', '/');
            var normalizedFolder = Path.GetFullPath(folderPath).Replace('\\', '/').TrimEnd('/') + "/";
            return normalizedFile.StartsWith(normalizedFolder, StringComparison.OrdinalIgnoreCase);
        }
    }
}
