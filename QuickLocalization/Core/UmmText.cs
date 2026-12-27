using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace QuickLocalization.Core
{
    internal sealed class UmmText
    {
        internal const string Prefix = "UMM/";
        private readonly Dictionary<string, string> _texts = new Dictionary<string, string>(StringComparer.Ordinal);
        private bool _hasTemplates;
        private static readonly Regex Numbers = new Regex(@"[-+]?[0-9]+(?:[.,][0-9]+)?");
        private static readonly Regex Placeholder = new Regex(@"\{([0-9]+)\}");

        internal static Dictionary<string, UmmText> Index(Dictionary<string, string> entries)
        {
            var result = new Dictionary<string, UmmText>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in entries)
            {
                if (!pair.Key.StartsWith(Prefix, StringComparison.Ordinal)) continue;
                int slash = pair.Key.IndexOf('/', Prefix.Length);
                if (slash <= Prefix.Length || slash == pair.Key.Length - 1) continue;
                string id = pair.Key.Substring(Prefix.Length, slash - Prefix.Length);
                if (!result.TryGetValue(id, out var pack)) result[id] = pack = new UmmText();
                string source = pair.Key.Substring(slash + 1);
                pack._texts[source] = pair.Value;
                pack._hasTemplates |= source.Contains("{0}");
            }
            return result;
        }

        // TTT nests color and bold tags on the selected tab. Keep both wrappers intact.
        internal string Translate(string text, Action<string> missing = null)
        {
            if (string.IsNullOrWhiteSpace(text)) return text;
            if (_texts.TryGetValue(text, out var exact)) return exact;
            int start = 0, end = text.Length;
            while (start < end && text[start] == '<' && text[end - 1] == '>')
            {
                int close = text.IndexOf('>', start);
                int tail = text.LastIndexOf("</", end - 1, StringComparison.Ordinal);
                if (close < 0 || tail <= close) break;
                string tag = text.Substring(start + 1, close - start - 1).Split('=')[0];
                if (end - tail != tag.Length + 3 || string.CompareOrdinal(text, tail + 2, tag, 0, tag.Length) != 0) break;
                start = close + 1;
                end = tail;
            }
            string source = text.Substring(start, end - start);
            if (!_texts.TryGetValue(source, out var translated))
            {
                if (_hasTemplates && Numbers.IsMatch(source))
                {
                    var args = new List<string>();
                    string template = Numbers.Replace(source, m => { args.Add(m.Value); return "{" + (args.Count - 1) + "}"; });
                    if (_texts.TryGetValue(template, out var format))
                        translated = Placeholder.Replace(format, m =>
                            int.TryParse(m.Groups[1].Value, out int i) && i < args.Count ? args[i] : m.Value);
                }
                if (translated == null)
                {
                    missing?.Invoke(source);
                    return text;
                }
            }
            return text.Substring(0, start) + translated + text.Substring(end);
        }
    }
}
