using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace QuickLocalization.Core
{
    /// <summary>
    /// 识别游戏内实际显示的文本是否为“尚未汉化的英文内容”，用于审计与反馈开关捕获。
    /// 在执行正则之前进行零分配单遍预扫描，避免运行期热路径额外内存分配。
    /// </summary>
    public static class TextLanguageDetector
    {
        private static readonly Regex EncyclopediaTagRegex = new Regex(@"\{g\|[^}]*\}|\{/g\}", RegexOptions.Compiled);
        private static readonly Regex TemplateTagRegex = new Regex(@"\{mf\|([^|}]*)\|([^}]*)\}", RegexOptions.Compiled);
        private static readonly Regex PlaceholderRegex = new Regex(@"\{(?:\d+(?::[^}]*)?|[a-zA-Z_]\w*)\}", RegexOptions.Compiled);
        private static readonly Regex RichTagRegex = new Regex(@"<[^>]+>", RegexOptions.Compiled);
        private static readonly Regex GuidHexRegex = new Regex(@"^[0-9a-fA-F]{32}$|^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$", RegexOptions.Compiled);
        private static readonly Regex InternalNameRegex = new Regex(@"^[A-Za-z0-9]*[a-z][A-Z][a-zA-Z0-9]*[a-z][A-Z][a-zA-Z0-9]*$", RegexOptions.Compiled);
        private static readonly Regex DiceRegex = new Regex(@"^\d*d\d+(?:[+-]\d+)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex RomanNumeralRegex = new Regex(@"^(?=[MDCLXVI]+$)M{0,4}(CM|CD|D?C{0,3})(XC|XL|L?X{0,3})(IX|IV|V?I{0,3})$", RegexOptions.Compiled);
        private static readonly Regex WordRegex = new Regex(@"[A-Za-z]{2,}", RegexOptions.Compiled);

        private static readonly HashSet<string> IgnoredTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "DC", "AC", "HP", "MP", "XP", "BAB", "CL", "DR", "SR", "UMD", "CR", "HD",
            "CMD", "CMB", "AOO", "OK", "NA", "UI", "MOD", "DLC", "WIP", "TBD", "ON", "OFF",
            "STR", "DEX", "CON", "INT", "WIS", "CHA", "ATK", "DMG", "FT", "AP", "SP",
            "JSON", "XML", "URL", "ID", "KEY"
        };

        public static bool ContainsCjk(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if ((c >= '\u4E00' && c <= '\u9FFF') ||
                    (c >= '\u3400' && c <= '\u4DBF') ||
                    (c >= '\uF900' && c <= '\uFAFF'))
                {
                    return true;
                }
            }

            return false;
        }

        public static string StripFormattingTags(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            string cleaned = text;
            if (cleaned.IndexOf('{') >= 0)
            {
                cleaned = EncyclopediaTagRegex.Replace(cleaned, " ");
                cleaned = TemplateTagRegex.Replace(cleaned, "$1");
                cleaned = PlaceholderRegex.Replace(cleaned, " ");
            }
            if (cleaned.IndexOf('<') >= 0)
            {
                cleaned = RichTagRegex.Replace(cleaned, " ");
            }
            return cleaned.Trim();
        }

        /// <summary>
        /// 判断文本是否极可能为尚未汉化的英文玩家可见文本（排除中文、纯数字、GUID、内部标识及游戏缩写）。
        /// </summary>
        public static bool IsLikelyUntranslatedEnglish(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            // 零分配单遍预扫描：若发现 CJK 汉字直接退出；统计字母与关键字符以快速排除绝大多数非英文文本或纯内部 Key
            bool hasSpace = false;
            bool hasBracesOrAngle = false;
            bool hasInternalSeparator = false;
            int rawAsciiLetters = 0;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if ((c >= '\u4E00' && c <= '\u9FFF') ||
                    (c >= '\u3400' && c <= '\u4DBF') ||
                    (c >= '\uF900' && c <= '\uFAFF'))
                {
                    return false;
                }

                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))
                {
                    rawAsciiLetters++;
                }
                else if (char.IsWhiteSpace(c))
                {
                    hasSpace = true;
                }
                else if (c == '{' || c == '<')
                {
                    hasBracesOrAngle = true;
                }
                else if (c == '_' || c == '/' || c == '\\' || (c == '.' && i < text.Length - 1))
                {
                    hasInternalSeparator = true;
                }
            }

            if (rawAsciiLetters < 3)
            {
                return false;
            }

            if (!hasSpace && hasInternalSeparator && !hasBracesOrAngle)
            {
                return false;
            }

            string cleaned = hasBracesOrAngle ? StripFormattingTags(text) : text.Trim();
            if (string.IsNullOrEmpty(cleaned))
            {
                return false;
            }

            if (cleaned.StartsWith("[unknown key:", StringComparison.OrdinalIgnoreCase) || GuidHexRegex.IsMatch(cleaned) || InternalNameRegex.IsMatch(cleaned))
            {
                return false;
            }

            if (!cleaned.Contains(" ") && (cleaned.Contains("_") || cleaned.Contains("/") || cleaned.Contains("\\") || cleaned.TrimEnd('.').Contains(".")))
            {
                return false;
            }

            int asciiLetters = 0;
            if (hasBracesOrAngle)
            {
                for (int i = 0; i < cleaned.Length; i++)
                {
                    char c = cleaned[i];
                    if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))
                    {
                        asciiLetters++;
                    }
                }
                if (asciiLetters < 3)
                {
                    return false;
                }
            }

            var matches = WordRegex.Matches(cleaned);
            if (matches.Count == 0)
            {
                return false;
            }

            int validWords = 0;
            foreach (Match m in matches)
            {
                string word = m.Value;
                if (IgnoredTokens.Contains(word))
                {
                    continue;
                }

                if (DiceRegex.IsMatch(word))
                {
                    continue;
                }

                if (word.Length <= 4 && RomanNumeralRegex.IsMatch(word))
                {
                    continue;
                }

                validWords++;
                // 已确认包含有效英文单词，无需继续扫描后续全部匹配项
                return true;
            }

            return validWords > 0;
        }
    }
}
