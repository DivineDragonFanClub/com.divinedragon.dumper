using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace DivineDragon
{
    public static class ShaderUtils
    {
        private static readonly Regex ShaderNameRegex = new Regex(@"Shader\s+""([^""]+)""", RegexOptions.Compiled | RegexOptions.Multiline);

        /// <summary>Name -> GUID of every .shader file in the project, packages included.</summary>
        public static Dictionary<string, string> GetExistingShaderGuids()
        {
            var shaderGuids = new Dictionary<string, string>(StringComparer.Ordinal);
            // Names are read from disk: LoadAssetAtPath<Shader> force-compiles every shader in the project.
            foreach (var guid in AssetDatabase.FindAssets("t:Shader"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (!IsShaderFile(path))
                    continue;
                var shaderName = ExtractShaderName(path);
                if (!string.IsNullOrEmpty(shaderName) && !shaderGuids.ContainsKey(shaderName))
                    shaderGuids.Add(shaderName, guid);
            }
            Debug.Log($"Found {shaderGuids.Count} existing shaders in project");
            return shaderGuids;
        }

        public static string ExtractShaderName(string shaderFilePath)
        {
            if (!File.Exists(shaderFilePath))
                return null;
            try
            {
                var match = ShaderNameRegex.Match(File.ReadAllText(shaderFilePath));
                return match.Success ? match.Groups[1].Value : null;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Failed to extract shader name from {shaderFilePath}: {ex.Message}");
                return null;
            }
        }

        public static bool IsShaderFile(string filePath) =>
            !string.IsNullOrEmpty(filePath) && filePath.EndsWith(".shader", StringComparison.OrdinalIgnoreCase);
    }
}
