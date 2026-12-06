using System;
using System.Collections.Generic;
using System.Text;

namespace DivineDragon
{
    /// <summary>Finds and rewrites <c>guid: …</c> references in Unity YAML without Regex, which is slow on Mono.</summary>
    internal static class GuidText
    {
        private const string Key = "guid:";
        private const int GuidLength = 32;

        /// <summary>Called per reference; <paramref name="fileId"/> is set for the {fileID, guid, type} form. Return true to rewrite.</summary>
        public delegate bool Rewrite(string guid, long? fileId, out string newGuid, out long newFileId);

        /// <summary>Every GUID referenced in <paramref name="content"/>, with the index of its first character.</summary>
        public static IEnumerable<(int index, string guid)> Find(string content)
        {
            int pos = 0;
            for (int start; (start = Next(content, ref pos, out _)) >= 0;)
                yield return (start, content.Substring(start, GuidLength));
        }

        /// <summary>True if the content mentions "guid:" at all.</summary>
        public static bool MayContainGuids(string content)
            => !string.IsNullOrEmpty(content) && content.IndexOf(Key, StringComparison.Ordinal) >= 0;

        /// <summary>Rewrites references in one pass; returns the input instance when nothing changed.</summary>
        public static string Replace(string content, Rewrite rewrite)
        {
            if (!MayContainGuids(content))
                return content;

            StringBuilder builder = null;
            int copied = 0, pos = 0;
            for (int start; (start = Next(content, ref pos, out int key)) >= 0;)
            {
                bool compound = TryReadFileId(content, key, out int idStart, out int idEnd, out long fileId);
                if (!rewrite(content.Substring(start, GuidLength), compound ? fileId : (long?)null, out string newGuid, out long newFileId))
                    continue;

                if (builder == null)
                    builder = new StringBuilder(content.Length);
                if (compound && newFileId != fileId)
                    builder.Append(content, copied, idStart - copied).Append(newFileId).Append(content, idEnd, start - idEnd);
                else
                    builder.Append(content, copied, start - copied);
                builder.Append(newGuid);
                copied = start + GuidLength;
            }

            if (builder == null)
                return content;
            return builder.Append(content, copied, content.Length - copied).ToString();
        }

        /// <summary>Replaces the GUIDs found in <paramref name="map"/>, keeping any fileID.</summary>
        public static string Replace(string content, IDictionary<string, string> map)
        {
            if (map == null || map.Count == 0)
                return content;
            return Replace(content, (string guid, long? fileId, out string newGuid, out long newFileId) =>
            {
                newFileId = fileId ?? 0;
                return map.TryGetValue(guid, out newGuid);
            });
        }

        /// <summary>1-based line of a character index; resumes from the previous call, so indices must not decrease.</summary>
        public static int LineOf(string content, int index, ref int scannedTo, ref int line)
        {
            for (; scannedTo < index; scannedTo++)
            {
                if (content[scannedTo] == '\n')
                    line++;
            }
            return line;
        }

        // Start of the next GUID after "guid:" at or past pos (-1 if none); key is where its "guid:" is.
        private static int Next(string s, ref int pos, out int key)
        {
            while ((key = s.IndexOf(Key, pos, StringComparison.Ordinal)) >= 0)
            {
                int start = key + Key.Length;
                while (start < s.Length && (s[start] == ' ' || s[start] == '\t'))
                    start++;
                pos = start;
                if (IsGuidAt(s, start))
                {
                    pos = start + GuidLength;
                    return start;
                }
            }
            return -1;
        }

        private static bool IsGuidAt(string s, int i)
        {
            if (i + GuidLength > s.Length)
                return false;
            for (int k = 0; k < GuidLength; k++)
            {
                char c = s[i + k];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                    return false;
            }
            return true;
        }

        // Reads N from "fileID: N, " just before "guid:" at keyIndex.
        private static bool TryReadFileId(string s, int keyIndex, out int start, out int end, out long fileId)
        {
            start = end = 0;
            fileId = 0;
            int k = keyIndex - 1;
            while (k >= 0 && s[k] == ' ')
                k--;
            if (k < 0 || s[k] != ',')
                return false;
            k--;
            end = k + 1;
            while (k >= 0 && s[k] >= '0' && s[k] <= '9')
                k--;
            if (k >= 0 && s[k] == '-')
                k--;
            start = k + 1;
            if (start >= end)
                return false;
            while (k >= 0 && s[k] == ' ')
                k--;
            const string fileIdKey = "fileID:";
            if (k < fileIdKey.Length - 1 || string.CompareOrdinal(s, k - fileIdKey.Length + 1, fileIdKey, 0, fileIdKey.Length) != 0)
                return false;
            return long.TryParse(s.Substring(start, end - start), out fileId);
        }
    }
}
