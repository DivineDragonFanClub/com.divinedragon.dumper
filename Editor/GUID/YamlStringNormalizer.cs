using System.Globalization;
using System.Text.RegularExpressions;

namespace DivineDragon
{
    /// <summary>
    /// Decodes AssetRipper-style <c>\uXXXX</c> escapes inside double-quoted YAML scalars back into raw characters.
    /// </summary>
    public static class YamlStringNormalizer
    {
        // One `key: "..."` line: lead = up to the opening quote, body = quoted content, tail = closing quote onwards.
        private static readonly Regex QuotedScalarLineRegex = new Regex(
            @"^(?<lead>[^""\n]*?:\s*"")(?<body>(?:\\.|[^""\\])*)(?<tail>"".*)$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        // YAML's fixed-width \uXXXX, and \UXXXXXXXX.
        private static readonly Regex UnicodeEscapeRegex = new Regex(
            @"\\u(?<hex>[0-9a-fA-F]{4})|\\U(?<hex8>[0-9a-fA-F]{8})",
            RegexOptions.Compiled);

        /// <summary>
        /// Decodes \u / \U escapes in double-quoted scalars; returns the same instance when nothing changed.
        /// </summary>
        internal static string Normalize(string content)
        {
            if (string.IsNullOrEmpty(content))
                return content;

            bool anyChange = false;
            string rewritten = QuotedScalarLineRegex.Replace(content, match =>
            {
                string body = match.Groups["body"].Value;
                if (body.IndexOf("\\u", System.StringComparison.Ordinal) < 0 && body.IndexOf("\\U", System.StringComparison.Ordinal) < 0)
                    return match.Value;

                // Other escapes (\\, \", \n...) stay: Unity writes them too, and the scalar stays double-quoted.
                bool changed = false;
                string decoded = UnicodeEscapeRegex.Replace(body, m =>
                {
                    var hex = m.Groups["hex"].Success ? m.Groups["hex"] : m.Groups["hex8"];
                    int codepoint = int.Parse(hex.Value, NumberStyles.HexNumber);
                    if (codepoint > 0x10FFFF)
                        return m.Value;
                    changed = true;
                    return char.ConvertFromUtf32(codepoint);
                });
                if (!changed)
                    return match.Value;

                anyChange = true;
                return match.Groups["lead"].Value + decoded + match.Groups["tail"].Value;
            });

            return anyChange ? rewritten : content;
        }
    }
}
