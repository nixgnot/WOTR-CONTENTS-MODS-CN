using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace QuickLocalization.Core
{
    public enum InstalledModKind
    {
        UMM = 0,
        Owlcat = 1
    }

    public enum ModLocalizationStatus
    {
        /// <summary>检测到文本且全部已汉化。</summary>
        FullyLocalized = 0,
        /// <summary>有部分词条已汉化，但存在新增/缺失或运行时捕获的未汉化文本。</summary>
        PartiallyLocalized = 1,
        /// <summary>本地未汉化，但远程 QuickLocalization 仓库已有对应汉化包可下载。</summary>
        RepoPackAvailable = 2,
        /// <summary>检测到英文游戏词条，但未发现本地或仓库汉化。</summary>
        Untranslated = 3,
        /// <summary>纯功能/框架 Mod，未检测到带玩家文本的本地化词条。</summary>
        NoGameText = 4
    }

    /// <summary>
    /// 已安装 Mod 的基础描述信息（纯逻辑数据结构）。
    /// </summary>
    public class InstalledModDescriptor
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string Author { get; set; } = string.Empty;
        public string HomePage { get; set; } = string.Empty;
        public string FolderName { get; set; } = string.Empty;
        public InstalledModKind Kind { get; set; }
    }

    /// <summary>
    /// 用于匹配的远程/本地汉化包候选输入。
    /// </summary>
    public class RemotePackMatchInput
    {
        public DirectoryType Type { get; set; }
        public string TargetName { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public DirectoryStatus Status { get; set; }
        public List<string> ModIds { get; set; } = new List<string>();
    }

    /// <summary>
    /// 将已安装 Mod（UMM / Owlcat）与 QL 仓库目录名做精确映射的匹配引擎。
    /// </summary>
    public static class ModMatchingEngine
    {
        /// <summary>
        /// 已知 Mod Id / 文件夹名 -> QL 仓库目标目录名别名映射（覆盖历史命名不一致情况）。
        /// </summary>
        private static readonly Dictionary<string, string[]> KnownModAliases =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["VoidHeadWOTRNineSwords"] = new[] { "Nine Swords" },
                ["TabletopTweaks-Base"] = new[] { "TTT-Base(Fix)", "TabletopTweaks-Base" },
                ["TabletopTweaks-Reworks"] = new[] { "TTT-Rework(Fix)", "TabletopTweaks-Reworks" },
                ["TabletopTweaks-Flanking"] = new[] { "TabletopTweaks-Flanking" },
                ["DragonFixes"] = new[] { "DragonFix", "DragonFixes" },
                ["RespecWrath"] = new[] { "RespecMod", "RespecWrath" },
                ["CyniikalBrokenFeatures"] = new[] { "BrokenFeatures" },
                ["WOTR_PATH_OF_BLING"] = new[] { "WOTR_PATH_OF_XXX" },
                ["WOTR_PATH_OF_RAGE"] = new[] { "WOTR_PATH_OF_XXX" },
                ["WOTR_PATH_OF_HELL"] = new[] { "WOTR_PATH_OF_XXX" },
                ["ExpandedContent"] = new[] { "ExpandedContent(Fix)", "ExpandedContent" },
                ["CharacterOptionsPlus"] = new[] { "CharacterOptionsPlus(Fix)", "CharacterOptionsPlus" },
                ["HomebrewArchetypes"] = new[] { "HomebrewArchetypes(Fix)", "HomebrewArchetypes" },
                ["MythicArcanist"] = new[] { "MythicArcanist(Fix)", "MythicArcanist" },
                ["AddedFeats_Recompile"] = new[] { "AddedFeats" },
                ["CowboysAndDemons"] = new[] { "Cowboys&Demons" },
                ["TrainedMagusAndScion"] = new[] { "Trained Magus&Scion" },
                ["PathOfWar"] = new[] { "PathofWar" },
                ["EbonsContent"] = new[] { "EbonsContentMod" },
                ["WrathScaling"] = new[] { "WorldCrawl" }
            };

        public static string NormalizeModKey(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            string s = raw.Trim();
            s = s.Replace("(Fix)", string.Empty)
                 .Replace("(fix)", string.Empty)
                 .Replace("（Fix）", string.Empty)
                 .Replace("（fix）", string.Empty);

            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsLetterOrDigit(c))
                {
                    sb.Append(char.ToLowerInvariant(c));
                }
            }

            return sb.ToString();
        }

        public static RemotePackMatchInput FindMatchingPack(
            InstalledModDescriptor mod,
            IEnumerable<RemotePackMatchInput> packs)
        {
            if (mod == null || packs == null)
            {
                return null;
            }

            var packList = packs as IList<RemotePackMatchInput> ?? packs.ToList();
            if (packList.Count == 0)
            {
                return null;
            }

            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(mod.Id)) candidates.Add(mod.Id.Trim());
            if (!string.IsNullOrWhiteSpace(mod.FolderName)) candidates.Add(mod.FolderName.Trim());
            if (!string.IsNullOrWhiteSpace(mod.DisplayName)) candidates.Add(mod.DisplayName.Trim());

            // 1. 优先匹配显式申报的 modIds（来自 info.json 或 TTT ModPath 首段）
            foreach (var cand in candidates)
            {
                var exactModIdMatch = packList.FirstOrDefault(p =>
                    p.ModIds != null &&
                    p.ModIds.Any(id => string.Equals(id, cand, StringComparison.OrdinalIgnoreCase)));
                if (exactModIdMatch != null)
                {
                    return exactModIdMatch;
                }
            }

            // 2. 精确别名映射
            foreach (var cand in candidates)
            {
                if (KnownModAliases.TryGetValue(cand, out var aliasTargets))
                {
                    foreach (var target in aliasTargets)
                    {
                        var aliasMatch = packList.FirstOrDefault(p =>
                            string.Equals(p.TargetName, target, StringComparison.OrdinalIgnoreCase));
                        if (aliasMatch != null)
                        {
                            return aliasMatch;
                        }
                    }
                }
            }

            // 3. 精确目录名匹配
            foreach (var cand in candidates)
            {
                var directMatch = packList.FirstOrDefault(p =>
                    string.Equals(p.TargetName, cand, StringComparison.OrdinalIgnoreCase));
                if (directMatch != null)
                {
                    return directMatch;
                }
            }

            // 4. 归一化后匹配（忽略空格/-/_/(Fix)）
            var normalizedCandidates = candidates
                .Select(NormalizeModKey)
                .Where(k => !string.IsNullOrEmpty(k))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            foreach (var norm in normalizedCandidates)
            {
                var normMatch = packList.FirstOrDefault(p =>
                    string.Equals(NormalizeModKey(p.TargetName), norm, StringComparison.Ordinal) ||
                    (p.ModIds != null && p.ModIds.Any(id => string.Equals(NormalizeModKey(id), norm, StringComparison.Ordinal))));
                if (normMatch != null)
                {
                    return normMatch;
                }
            }

            return null;
        }
    }
}
