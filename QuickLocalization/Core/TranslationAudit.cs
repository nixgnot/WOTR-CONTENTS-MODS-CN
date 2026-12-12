using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace QuickLocalization.Core
{
    internal static class TranslationAudit
    {
        public static void Read(TextReader reader, bool isZhFile,
            Dictionary<string, (string SourceText, bool BuiltinZhCn)> output, bool allowFlatMap = false)
        {
            using var jr = new JsonTextReader(reader) { DateParseHandling = DateParseHandling.None };
            var root = JToken.ReadFrom(jr);
            void Merge(string key, string source, string zh)
            {
                if (string.IsNullOrWhiteSpace(key)) return;
                output.TryGetValue(key, out var existing);
                if (string.IsNullOrWhiteSpace(source)) source = existing.SourceText ?? zh;
                if (string.IsNullOrWhiteSpace(source)) return;
                output[key] = (source, existing.BuiltinZhCn || TextLanguageDetector.ContainsCjk(zh));
            }

            var obj = root as JObject;
            var entries = obj?["LocalizedStrings"] ?? obj?["strings"] ?? root;
            if (entries is JArray list)
            {
                foreach (var row in list.OfType<JObject>())
                {
                    var value = row["Value"]?.Type == JTokenType.String ? (string)row["Value"] : null;
                    Merge(row.Value<string>("Key"), row.Value<string>("enGB") ?? (isZhFile ? null : value),
                        row.Value<string>("zhCN") ?? (isZhFile ? value : null));
                }
            }
            else if (entries is JObject map && (entries != root || allowFlatMap))
            {
                foreach (var field in map.Properties().Where(f => f.Value.Type == JTokenType.String))
                {
                    var value = (string)field.Value;
                    Merge(field.Name, isZhFile ? null : value, isZhFile ? value : null);
                }
            }
        }

        public static ModAuditReportItem Evaluate(InstalledModDescriptor mod,
            Dictionary<string, (string SourceText, bool BuiltinZhCn)> keys,
            Dictionary<string, string> active, List<CapturedUntranslatedEntry> captures, RemotePackMatchInput pack)
        {
            var report = new ModAuditReportItem
            {
                Mod = mod,
                MatchedRepoTarget = pack?.TargetName ?? string.Empty,
                MatchedRepoType = pack?.Type,
                MatchedRepoStatus = pack?.Status
            };
            var captured = new Dictionary<string, string>(StringComparer.Ordinal);
            if (captures != null)
            {
                foreach (var entry in captures)
                {
                    captured[entry.Key] = entry.SourceText;
                    if (!keys.ContainsKey(entry.Key)) keys[entry.Key] = (entry.SourceText, false);
                }
            }

            foreach (var pair in keys)
            {
                var key = pair.Key;
                var (source, builtin) = pair.Value;
                report.HasBuiltinChinese |= builtin;
                active.TryGetValue(key, out var text);
                bool hasActive = !string.IsNullOrWhiteSpace(text);
                if (TextLanguageDetector.ContainsCjk(text) ||
                    (!hasActive && (builtin || TextLanguageDetector.ContainsCjk(source))))
                {
                    report.TranslatedEntries++;
                    continue;
                }

                bool seen = captured.TryGetValue(key, out var recorded);
                if (!hasActive) text = string.IsNullOrWhiteSpace(source) ? recorded : source;
                if (!TextLanguageDetector.IsLikelyUntranslatedEnglish(text)) continue;
                if (seen) report.RuntimeCapturedCount++;
                report.SampleUntranslated.Add(new CapturedUntranslatedEntry
                {
                    Key = key, SourceText = text, ModId = mod.Id,
                    ModDisplayName = mod.DisplayName, ModVersion = mod.Version
                });
            }

            report.UntranslatedEntries = report.SampleUntranslated.Count;
            report.TotalEntries = report.TranslatedEntries + report.UntranslatedEntries;
            report.Status = report.TranslatedEntries > 0
                ? (report.UntranslatedEntries == 0 ? ModLocalizationStatus.FullyLocalized : ModLocalizationStatus.PartiallyLocalized)
                : pack?.Status == DirectoryStatus.NotDownloaded ? ModLocalizationStatus.RepoPackAvailable
                : report.TotalEntries == 0 ? ModLocalizationStatus.NoGameText : ModLocalizationStatus.Untranslated;
            return report;
        }
    }
}
