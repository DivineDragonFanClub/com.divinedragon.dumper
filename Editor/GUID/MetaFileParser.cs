using System;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;

namespace DivineDragon
{
    /// Reads the GUID (and main object fileID) out of Unity .meta files
    public static class MetaFileParser
    {
        // Quoted or not: guid: 0123456789abcdef0123456789abcdef
        private static readonly Regex GuidRegex = new Regex(@"^guid:\s*['""]?([a-f0-9]{32})['""]?\s*$", RegexOptions.Multiline);
        private static readonly Regex MainObjectFileIdRegex = new Regex(@"^\s*mainObjectFileID:\s*(-?\d+)\s*$", RegexOptions.Multiline);

        public static bool TryGetGuid(string metaFilePath, out string guid) => TryRead(metaFilePath, false, out guid, out _);

        /// The main object fileID is null when the meta has none (folders, scripts...).
        public static bool TryGetGuidAndMainFileId(string metaFilePath, out string guid, out long? mainFileId)
            => TryRead(metaFilePath, true, out guid, out mainFileId);

        private static bool TryRead(string metaFilePath, bool readFileId, out string guid, out long? mainFileId)
        {
            guid = null;
            mainFileId = null;
            try
            {
                if (!File.Exists(metaFilePath))
                {
                    Debug.LogWarning($"Meta file not found: {metaFilePath}");
                    return false;
                }

                string content = File.ReadAllText(metaFilePath);
                Match guidMatch = GuidRegex.Match(content);
                if (!guidMatch.Success)
                {
                    Debug.LogWarning($"No GUID found in meta file: {metaFilePath}");
                    return false;
                }
                guid = guidMatch.Groups[1].Value;

                if (readFileId)
                {
                    Match fileIdMatch = MainObjectFileIdRegex.Match(content);
                    if (fileIdMatch.Success && long.TryParse(fileIdMatch.Groups[1].Value, out var parsedFileId))
                        mainFileId = parsedFileId;
                }
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"Failed to read meta file {metaFilePath}: {ex.Message}");
                return false;
            }
        }

        public static bool IsMetaFile(string filePath) => filePath.EndsWith(".meta");
    }
}
