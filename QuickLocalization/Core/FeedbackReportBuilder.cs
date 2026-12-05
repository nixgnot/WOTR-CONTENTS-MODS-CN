using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace QuickLocalization.Core
{
    /// <summary>
    /// 运行时捕获的单条未汉化词条记录。
    /// </summary>
    public class CapturedUntranslatedEntry
    {
        public string Key { get; set; } = string.Empty;
        public string SourceText { get; set; } = string.Empty;
        public string ModId { get; set; } = string.Empty;
        public string ModDisplayName { get; set; } = string.Empty;
        public string ModVersion { get; set; } = string.Empty;
        public DateTime FirstSeenUtc { get; set; }
    }

    /// <summary>
    /// 单个 Mod 的汉化审计摘要（用于 UI 展示与反馈报告生成）。
    /// </summary>
    public class ModAuditReportItem
    {
        public InstalledModDescriptor Mod { get; set; } = new InstalledModDescriptor();
        public ModLocalizationStatus Status { get; set; }
        public bool HasBuiltinChinese { get; set; }
        public int TotalEntries { get; set; }
        public int TranslatedEntries { get; set; }
        public int UntranslatedEntries { get; set; }
        public int RuntimeCapturedCount { get; set; }
        public string MatchedRepoTarget { get; set; } = string.Empty;
        public DirectoryType? MatchedRepoType { get; set; }
        public DirectoryStatus? MatchedRepoStatus { get; set; }
        public List<CapturedUntranslatedEntry> SampleUntranslated { get; set; } = new List<CapturedUntranslatedEntry>();
    }

    /// <summary>
    /// 反馈报告生成器输入数据。
    /// </summary>
    public class FeedbackReportData
    {
        public DateTime GeneratedAtUtc { get; set; } = DateTime.UtcNow;
        public string GameVersion { get; set; } = string.Empty;
        public string QuickLocalizationVersion { get; set; } = string.Empty;
        public string CurrentLocale { get; set; } = string.Empty;
        public List<ModAuditReportItem> Mods { get; set; } = new List<ModAuditReportItem>();
        public List<CapturedUntranslatedEntry> UnattributedEntries { get; set; } = new List<CapturedUntranslatedEntry>();
    }

    /// <summary>
    /// 导出可提交给汉化组/社区的 Markdown 反馈摘要，以及可直接翻译的 MultiLocaleString JSON 模板。
    /// </summary>
    public static class FeedbackReportBuilder
    {
        public static string BuildMarkdownSummary(FeedbackReportData data, int maxSamplesPerMod = 5)
        {
            if (data == null)
            {
                return string.Empty;
            }

            var targetMods = data.Mods
                .Where(m => m.Status == ModLocalizationStatus.Untranslated ||
                            m.Status == ModLocalizationStatus.PartiallyLocalized ||
                            m.Status == ModLocalizationStatus.RepoPackAvailable ||
                            m.RuntimeCapturedCount > 0)
                .OrderBy(m => m.Status)
                .ThenByDescending(m => m.UntranslatedEntries + m.RuntimeCapturedCount)
                .ThenBy(m => m.Mod.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var sb = new StringBuilder();
            sb.AppendLine("# QuickLocalization 未汉化 Mod 反馈报告");
            sb.AppendLine();
            sb.AppendLine($"- 生成时间 (UTC)：`{data.GeneratedAtUtc:yyyy-MM-dd HH:mm:ss}Z`");
            if (!string.IsNullOrWhiteSpace(data.GameVersion))
                sb.AppendLine($"- 游戏版本：`{data.GameVersion}`");
            if (!string.IsNullOrWhiteSpace(data.QuickLocalizationVersion))
                sb.AppendLine($"- QuickLocalization 版本：`{data.QuickLocalizationVersion}`");
            if (!string.IsNullOrWhiteSpace(data.CurrentLocale))
                sb.AppendLine($"- 当前语言：`{data.CurrentLocale}`");
            sb.AppendLine($"- 需关注 Mod 数：`{targetMods.Count}`");
            sb.AppendLine();

            if (targetMods.Count > 0)
            {
                sb.AppendLine("## Mod 概览");
                sb.AppendLine();
                sb.AppendLine("| Mod 名称 (ID) | 类型 | 版本 | 状态 | 词条统计 (未译/总计) | 运行时捕获 | QL 仓库对应包 | 主页 |");
                sb.AppendLine("| :--- | :--- | :--- | :--- | ---: | ---: | :--- | :--- |");

                foreach (var item in targetMods)
                {
                    string display = string.IsNullOrWhiteSpace(item.Mod.DisplayName) ||
                                     string.Equals(item.Mod.DisplayName, item.Mod.Id, StringComparison.OrdinalIgnoreCase)
                        ? item.Mod.Id
                        : $"{item.Mod.DisplayName} (`{item.Mod.Id}`)";
                    string statusLabel = FormatStatusLabel(item.Status);
                    string counts = item.TotalEntries > 0
                        ? $"{item.UntranslatedEntries} / {item.TotalEntries}"
                        : "-";
                    string repo = string.IsNullOrEmpty(item.MatchedRepoTarget)
                        ? "无"
                        : $"{item.MatchedRepoTarget} ({item.MatchedRepoType})";
                    string home = string.IsNullOrWhiteSpace(item.Mod.HomePage) ? "-" : item.Mod.HomePage;

                    sb.AppendLine(
                        $"| {EscapeMarkdownCell(display)} | {item.Mod.Kind} | {EscapeMarkdownCell(item.Mod.Version)} | {statusLabel} | {counts} | {item.RuntimeCapturedCount} | {EscapeMarkdownCell(repo)} | {EscapeMarkdownCell(home)} |");
                }
                sb.AppendLine();

                var withSamples = targetMods.Where(m => m.SampleUntranslated != null && m.SampleUntranslated.Count > 0).ToList();
                if (withSamples.Count > 0 && maxSamplesPerMod > 0)
                {
                    sb.AppendLine("## 未汉化文本样例");
                    sb.AppendLine();
                    foreach (var item in withSamples)
                    {
                        sb.AppendLine($"### {item.Mod.DisplayName} (`{item.Mod.Id}` {item.Mod.Version})");
                        int taken = 0;
                        foreach (var sample in item.SampleUntranslated)
                        {
                            if (taken >= maxSamplesPerMod) break;
                            string textPreview = CollapseWhitespace(sample.SourceText);
                            if (textPreview.Length > 140)
                            {
                                textPreview = textPreview.Substring(0, 137) + "...";
                            }
                            sb.AppendLine($"- `{sample.Key}`: {textPreview}");
                            taken++;
                        }
                        sb.AppendLine();
                    }
                }
            }
            else
            {
                sb.AppendLine("当前未检测到需要反馈的未汉化 Mod。");
                sb.AppendLine();
            }

            if (data.UnattributedEntries != null && data.UnattributedEntries.Count > 0)
            {
                sb.AppendLine($"## 未归属来源的运行时英文词条 ({data.UnattributedEntries.Count} 条)");
                sb.AppendLine();
                int shown = 0;
                foreach (var entry in data.UnattributedEntries)
                {
                    if (shown >= 15) break;
                    string textPreview = CollapseWhitespace(entry.SourceText);
                    if (textPreview.Length > 140)
                    {
                        textPreview = textPreview.Substring(0, 137) + "...";
                    }
                    sb.AppendLine($"- `{entry.Key}`: {textPreview}");
                    shown++;
                }
                sb.AppendLine();
            }

            return sb.ToString();
        }

        /// <summary>
        /// 导出符合 QuickLocalization 常规目录格式（MultiLocaleString[]）的 UTF-8 JSON 模板，
        /// 便于直接交付翻译后放入 Localization/&lt;ModName&gt;/。
        /// </summary>
        public static string BuildMultiLocaleTemplateJson(IEnumerable<CapturedUntranslatedEntry> entries)
        {
            var list = (entries ?? Enumerable.Empty<CapturedUntranslatedEntry>())
                .Where(e => e != null && !string.IsNullOrEmpty(e.Key))
                .GroupBy(e => e.Key, StringComparer.Ordinal)
                .Select(g => g.First())
                .OrderBy(e => e.Key, StringComparer.Ordinal)
                .ToList();

            var sb = new StringBuilder();
            sb.AppendLine("[");
            for (int i = 0; i < list.Count; i++)
            {
                var item = list[i];
                sb.AppendLine("  {");
                sb.AppendLine($"    \"Key\": \"{EscapeJsonString(item.Key)}\",");
                sb.AppendLine("    \"ProcessTemplates\": false,");
                sb.AppendLine($"    \"enGB\": \"{EscapeJsonString(item.SourceText ?? string.Empty)}\",");
                sb.AppendLine("    \"zhCN\": \"\"");
                sb.Append(i < list.Count - 1 ? "  }," : "  }");
                sb.AppendLine();
            }
            sb.AppendLine("]");
            return sb.ToString();
        }

        public static string SanitizeFileName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return "Unknown";
            }

            var invalid = System.IO.Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            }
            return sb.ToString().Trim();
        }

        private static string FormatStatusLabel(ModLocalizationStatus status)
        {
            switch (status)
            {
                case ModLocalizationStatus.FullyLocalized: return "已汉化";
                case ModLocalizationStatus.PartiallyLocalized: return "部分未汉化";
                case ModLocalizationStatus.RepoPackAvailable: return "仓库已有汉化(未下载)";
                case ModLocalizationStatus.Untranslated: return "未汉化";
                case ModLocalizationStatus.NoGameText: return "纯功能(无文本)";
                default: return status.ToString();
            }
        }

        private static string CollapseWhitespace(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }
            return text.Replace("\r\n", " ").Replace("\n", " ").Replace("\r", " ").Trim();
        }

        private static string EscapeMarkdownCell(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return "-";
            }
            return CollapseWhitespace(text).Replace("|", "\\|");
        }

        private static string EscapeJsonString(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ')
                        {
                            sb.AppendFormat("\\u{0:X4}", (int)c);
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
