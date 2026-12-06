using System;
using System.Collections.Generic;
using System.IO;

namespace DivineDragon
{
    public static class UnityFileUtils
    {
        private static readonly HashSet<string> YamlExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".prefab", ".unity", ".controller", ".overrideController", ".anim", ".mat",
            ".physicMaterial", ".physicsMaterial2D", ".spriteatlas", ".spriteatlasv2",
            ".preset", ".lighting", ".playable", ".signal", ".mixer", ".terrainlayer",
            ".asmdef", ".guiskin", ".flare", ".fontsettings", ".brush", ".mask",
            ".rendertexture", ".cubemap", ".giparams", ".lightmapparams",
            ".shadervariants",
        };

        /// True for Unity YAML files; .asset files are checked by header since they can also be binary.
        public static bool ShouldScanForReferences(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return false;
            var ext = Path.GetExtension(filePath);
            if (YamlExtensions.Contains(ext)) return true;
            return string.Equals(ext, ".asset", StringComparison.OrdinalIgnoreCase) && IsUnityYamlFile(filePath);
        }

        public static bool IsUnityYamlFile(string filePath)
        {
            try
            {
                using (var reader = new StreamReader(filePath))
                {
                    var firstLine = reader.ReadLine();
                    return firstLine != null && (firstLine.StartsWith("%YAML") || firstLine.StartsWith("---"));
                }
            }
            catch
            {
                return false;
            }
        }
    }

    public static class UnityPathUtils
    {
        public static string FromAbsolute(string absolutePath, string assetsRoot)
        {
            if (string.IsNullOrEmpty(absolutePath))
                return absolutePath;

            var normalizedPath = Path.GetFullPath(absolutePath).Replace('\\', '/');
            var normalizedRoot = Path.GetFullPath(assetsRoot).Replace('\\', '/');
            if (!normalizedRoot.EndsWith("/"))
                normalizedRoot += "/";

            return normalizedPath.StartsWith(normalizedRoot)
                ? NormalizeAssetPath(normalizedPath.Substring(normalizedRoot.Length))
                : normalizedPath;
        }

        /// "Assets/..." with forward slashes, whether or not the path already starts with Assets.
        public static string NormalizeAssetPath(string path)
        {
            var normalized = path?.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrEmpty(normalized) || normalized == "Assets")
                return "Assets";
            return normalized.StartsWith("Assets/") ? normalized : "Assets/" + normalized;
        }

        public static string GetRelativePath(string basePath, string fullPath)
        {
            if (string.IsNullOrEmpty(basePath))
                throw new ArgumentException("Base path is required", nameof(basePath));
            if (string.IsNullOrEmpty(fullPath))
                throw new ArgumentException("Full path is required", nameof(fullPath));

            basePath = Path.GetFullPath(basePath);
            fullPath = Path.GetFullPath(fullPath);
            if (!basePath.EndsWith(Path.DirectorySeparatorChar.ToString()))
                basePath += Path.DirectorySeparatorChar;

            if (fullPath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
                return fullPath.Substring(basePath.Length);

            var relativeUri = new Uri(basePath).MakeRelativeUri(new Uri(fullPath));
            return Uri.UnescapeDataString(relativeUri.ToString()).Replace('/', Path.DirectorySeparatorChar);
        }
    }
}
