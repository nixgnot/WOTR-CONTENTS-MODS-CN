using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Kingmaker.Localization;
using Kingmaker.Localization.Shared;
using Kingmaker.Modding;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using QuickLocalization.Core;
using UnityModManagerNet;

namespace QuickLocalization
{
    public class ModAuditSnapshot
    {
        public DateTime AuditedAtUtc { get; set; }
        public List<ModAuditReportItem> Items { get; set; } = new List<ModAuditReportItem>();
        public List<CapturedUntranslatedEntry> UnattributedCaptured { get; set; } = new List<CapturedUntranslatedEntry>();
    }

    internal class InstalledModScanTarget
    {
        public InstalledModDescriptor Descriptor { get; set; }
        public string DirectoryPath { get; set; }
        public Assembly LoadedAssembly { get; set; }
        public Dictionary<string, (string SourceText, bool BuiltinZhCn)> StaticEntries { get; set; } =
            new Dictionary<string, (string SourceText, bool BuiltinZhCn)>(StringComparer.Ordinal);
    }

    /// <summary>
    /// 审计准备阶段产物：先由后台线程完成文件 IO 与静默解析，再回主线程用微查询只取出这些 Mod 涉及的文本，避免 13 万全表复制。
    /// </summary>
    public class PreparedAuditContext
    {
        internal List<InstalledModScanTarget> Targets { get; set; }
        internal HashSet<string> UniqueKeys { get; set; }
        internal Dictionary<string, List<string>> RuntimeKeysByMod { get; set; }
        internal List<CapturedUntranslatedEntry> CapturedList { get; set; }
    }

    /// <summary>
    /// 联合静态文件/嵌入资源扫描（带会话级静态缓存与流式读取）与运行时追踪，识别已安装 UMM / Owlcat Mod 的汉化状态。
    /// </summary>
    public static class ModLocalizationAuditor
    {
        private static readonly object StaticCacheLock = new object();
        private static readonly Dictionary<string, Dictionary<string, (string SourceText, bool BuiltinZhCn)>> StaticEntriesCache =
            new Dictionary<string, Dictionary<string, (string SourceText, bool BuiltinZhCn)>>(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> NonLocalizationFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Info.json", "Repository.json", "OwlcatModificationManifest.json", "OwlcatModificationSettings.json",
            "settings.json", "AddedContent.json", "Blueprints.json", "Fixes.json", "PatchSettings.json",
            "LootList.json", "testdata.json", "config.json", "sync_state.json", "live_capture.json"
        };

        /// <summary>
        /// 阶段 1（后台线程）：枚举已安装 Mod、流式扫描（命中缓存则零磁盘 IO）并归拢全部需要查表的 Key 集合。
        /// </summary>
        public static PreparedAuditContext PrepareAuditContext(bool forceRescanDisk = false)
        {
            if (forceRescanDisk)
            {
                lock (StaticCacheLock)
                {
                    StaticEntriesCache.Clear();
                }
            }

            var targets = CollectInstalledMods();
            var runtimeByMod = RuntimeStringTracker.GetTrackedKeysByModId();
            var uniqueKeys = new HashSet<string>(StringComparer.Ordinal);

            foreach (var target in targets)
            {
                string cacheKey = $"{target.Descriptor.Kind}|{target.Descriptor.Id}|{target.DirectoryPath}";
                Dictionary<string, (string SourceText, bool BuiltinZhCn)> cached = null;
                if (!forceRescanDisk)
                {
                    lock (StaticCacheLock)
                    {
                        StaticEntriesCache.TryGetValue(cacheKey, out cached);
                    }
                }

                if (cached == null)
                {
                    cached = new Dictionary<string, (string SourceText, bool BuiltinZhCn)>(StringComparer.Ordinal);
                    ScanModDiskStrings(target.DirectoryPath, cached);
                    ScanModEmbeddedStrings(target.LoadedAssembly, cached);
                    lock (StaticCacheLock)
                    {
                        StaticEntriesCache[cacheKey] = cached;
                    }
                }

                target.StaticEntries = cached;
                foreach (var k in cached.Keys)
                {
                    uniqueKeys.Add(k);
                }

                if (runtimeByMod.TryGetValue(target.Descriptor.Id, out var runtimeKeys))
                {
                    foreach (var rk in runtimeKeys)
                    {
                        uniqueKeys.Add(rk);
                    }
                }
            }

            return new PreparedAuditContext
            {
                Targets = targets,
                UniqueKeys = uniqueKeys,
                RuntimeKeysByMod = runtimeByMod,
                CapturedList = RuntimeStringTracker.GetCapturedSnapshot()
            };
        }

        /// <summary>
        /// 阶段 2（主线程，< 1ms）：仅针对已安装 Mod 涉及的几千个 Key 做精准 TryGetValue 查询，绝不拷贝全游戏 130,000+ 条文本。
        /// </summary>
        public static Dictionary<string, string> QueryActiveTextsOnMainThread(IEnumerable<string> keys)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (keys == null) return result;

            var strings = LocalizationManager.CurrentPack?.m_Strings;
            foreach (var key in keys)
            {
                if (strings != null && strings.TryGetValue(key, out var entry))
                {
                    result[key] = entry.Text ?? string.Empty;
                }
                else if (Main.LoadedTextsByKey.TryGetValue(key, out var qlText))
                {
                    result[key] = qlText ?? string.Empty;
                }
            }

            return result;
        }

        /// <summary>
        /// 阶段 3（后台线程）：结合主线程查到的激活文本与远程仓库清单，计算各 Mod 汉化率及状态快照。
        /// </summary>
        public static ModAuditSnapshot FinalizeAudit(
            PreparedAuditContext context,
            Dictionary<string, string> queriedActiveTexts,
            ScanResult remoteScanResult)
        {
            var packInputs = BuildPackInputs(remoteScanResult);
            var capturedByMod = context.CapturedList
                .Where(c => !string.IsNullOrWhiteSpace(c.ModId))
                .GroupBy(c => c.ModId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var items = new List<ModAuditReportItem>(context.Targets.Count);
            var matchedCapturedModIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var target in context.Targets)
            {
                var mod = target.Descriptor;
                var matchedPack = ModMatchingEngine.FindMatchingPack(mod, packInputs);

                var allKeys = new Dictionary<string, (string SourceText, bool BuiltinZhCn)>(target.StaticEntries, StringComparer.Ordinal);
                if (context.RuntimeKeysByMod.TryGetValue(mod.Id, out var runtimeKeys))
                {
                    foreach (var rk in runtimeKeys)
                    {
                        if (!allKeys.ContainsKey(rk))
                        {
                            queriedActiveTexts.TryGetValue(rk, out var rtText);
                            allKeys[rk] = (rtText ?? string.Empty, TextLanguageDetector.ContainsCjk(rtText));
                        }
                    }
                }

                int total = allKeys.Count;
                int translated = 0;
                int untranslated = 0;
                bool hasBuiltinChinese = false;
                var sampleUntranslated = new List<CapturedUntranslatedEntry>();

                foreach (var pair in allKeys)
                {
                    string key = pair.Key;
                    var (srcText, builtinZh) = pair.Value;
                    if (builtinZh) hasBuiltinChinese = true;

                    bool isTranslated = false;
                    if (queriedActiveTexts.TryGetValue(key, out var activeText))
                    {
                        if (TextLanguageDetector.ContainsCjk(activeText) ||
                            !TextLanguageDetector.IsLikelyUntranslatedEnglish(activeText))
                        {
                            isTranslated = true;
                        }
                    }
                    else if (builtinZh)
                    {
                        isTranslated = true;
                    }
                    else if (!TextLanguageDetector.IsLikelyUntranslatedEnglish(srcText))
                    {
                        isTranslated = true;
                    }

                    if (isTranslated)
                    {
                        translated++;
                    }
                    else
                    {
                        untranslated++;
                        if (sampleUntranslated.Count < 30)
                        {
                            sampleUntranslated.Add(new CapturedUntranslatedEntry
                            {
                                Key = key,
                                SourceText = string.IsNullOrEmpty(srcText) ? (activeText ?? string.Empty) : srcText,
                                ModId = mod.Id,
                                ModDisplayName = mod.DisplayName,
                                ModVersion = mod.Version
                            });
                        }
                    }
                }

                capturedByMod.TryGetValue(mod.Id, out var modCaptures);
                int runtimeCapturedCount = modCaptures?.Count ?? 0;
                if (modCaptures != null)
                {
                    matchedCapturedModIds.Add(mod.Id);
                    var sampleKeys = new HashSet<string>(sampleUntranslated.Select(s => s.Key), StringComparer.Ordinal);
                    foreach (var cap in modCaptures)
                    {
                        if (sampleUntranslated.Count >= 30) break;
                        if (sampleKeys.Add(cap.Key))
                        {
                            sampleUntranslated.Add(cap);
                        }
                    }
                }

                ModLocalizationStatus status;
                if (total == 0 && runtimeCapturedCount == 0 && matchedPack == null)
                {
                    status = ModLocalizationStatus.NoGameText;
                }
                else if (matchedPack != null && matchedPack.Status == DirectoryStatus.NotDownloaded && translated == 0)
                {
                    status = ModLocalizationStatus.RepoPackAvailable;
                }
                else if (untranslated == 0 && runtimeCapturedCount == 0 && total > 0)
                {
                    status = ModLocalizationStatus.FullyLocalized;
                }
                else if (translated > 0)
                {
                    status = ModLocalizationStatus.PartiallyLocalized;
                }
                else if (matchedPack != null && matchedPack.Status == DirectoryStatus.NotDownloaded)
                {
                    status = ModLocalizationStatus.RepoPackAvailable;
                }
                else
                {
                    status = ModLocalizationStatus.Untranslated;
                }

                items.Add(new ModAuditReportItem
                {
                    Mod = mod,
                    Status = status,
                    HasBuiltinChinese = hasBuiltinChinese,
                    TotalEntries = total,
                    TranslatedEntries = translated,
                    UntranslatedEntries = untranslated,
                    RuntimeCapturedCount = runtimeCapturedCount,
                    MatchedRepoTarget = matchedPack?.TargetName ?? string.Empty,
                    MatchedRepoType = matchedPack?.Type,
                    MatchedRepoStatus = matchedPack?.Status,
                    SampleUntranslated = sampleUntranslated
                });
            }

            var unattributed = context.CapturedList
                .Where(c => string.IsNullOrWhiteSpace(c.ModId) || !matchedCapturedModIds.Contains(c.ModId))
                .ToList();

            return new ModAuditSnapshot
            {
                AuditedAtUtc = DateTime.UtcNow,
                Items = items,
                UnattributedCaptured = unattributed
            };
        }

        /// <summary>
        /// 同步一步执行（仅用于首次按需导出前主线程补跑兜底）。
        /// </summary>
        public static ModAuditSnapshot RunAuditSynchronous(ScanResult remoteScanResult, bool forceRescanDisk = false)
        {
            var ctx = PrepareAuditContext(forceRescanDisk);
            var queried = QueryActiveTextsOnMainThread(ctx.UniqueKeys);
            return FinalizeAudit(ctx, queried, remoteScanResult);
        }

        private static List<RemotePackMatchInput> BuildPackInputs(ScanResult remoteScanResult)
        {
            var list = new List<RemotePackMatchInput>();
            if (remoteScanResult?.AllDirectories == null) return list;

            foreach (var dir in remoteScanResult.AllDirectories)
            {
                list.Add(new RemotePackMatchInput
                {
                    Type = dir.Type,
                    TargetName = dir.Name,
                    Description = dir.Description,
                    Status = dir.Status,
                    ModIds = dir.ModIds ?? new List<string>()
                });
            }
            return list;
        }

        private static List<InstalledModScanTarget> CollectInstalledMods()
        {
            var result = new List<InstalledModScanTarget>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (UnityModManager.modEntries != null)
            {
                foreach (var entry in UnityModManager.modEntries)
                {
                    if (entry?.Info == null) continue;
                    string id = entry.Info.Id ?? string.Empty;
                    if (string.Equals(id, "QuickLocalization", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!entry.Enabled && !entry.Loaded) continue;

                    string folderName = string.Empty;
                    if (!string.IsNullOrEmpty(entry.Path))
                    {
                        folderName = Path.GetFileName(entry.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    }

                    seenIds.Add(id);
                    result.Add(new InstalledModScanTarget
                    {
                        Descriptor = new InstalledModDescriptor
                        {
                            Id = id,
                            DisplayName = string.IsNullOrWhiteSpace(entry.Info.DisplayName) ? id : entry.Info.DisplayName,
                            Version = entry.Info.Version ?? string.Empty,
                            Author = entry.Info.Author ?? string.Empty,
                            HomePage = entry.Info.HomePage ?? string.Empty,
                            FolderName = folderName ?? id,
                            Kind = InstalledModKind.UMM
                        },
                        DirectoryPath = entry.Path,
                        LoadedAssembly = entry.Assembly
                    });
                }
            }

            try
            {
                var applied = OwlcatModificationsManager.Instance?.AppliedModifications;
                if (applied != null)
                {
                    foreach (var mod in applied)
                    {
                        if (mod?.Manifest == null) continue;
                        string id = mod.Manifest.UniqueName ?? Path.GetFileName(mod.Path ?? string.Empty);
                        if (string.IsNullOrEmpty(id) || !seenIds.Add("owlcat:" + id)) continue;

                        result.Add(new InstalledModScanTarget
                        {
                            Descriptor = new InstalledModDescriptor
                            {
                                Id = id,
                                DisplayName = string.IsNullOrWhiteSpace(mod.Manifest.DisplayName) ? id : mod.Manifest.DisplayName,
                                Version = mod.Manifest.Version ?? string.Empty,
                                Author = mod.Manifest.Author ?? string.Empty,
                                HomePage = mod.Manifest.HomePage ?? string.Empty,
                                FolderName = Path.GetFileName((mod.Path ?? string.Empty).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? id,
                                Kind = InstalledModKind.Owlcat
                            },
                            DirectoryPath = mod.Path,
                            LoadedAssembly = mod.LoadedAssemblies?.FirstOrDefault()
                        });
                    }
                }
            }
            catch
            {
                // 忽略 Owlcat 管理器尚未实例化
            }

            return result;
        }

        private static void ScanModDiskStrings(
            string directoryPath,
            Dictionary<string, (string SourceText, bool BuiltinZhCn)> output)
        {
            if (string.IsNullOrEmpty(directoryPath) || !Directory.Exists(directoryPath))
            {
                return;
            }

            try
            {
                foreach (var file in Directory.GetFiles(directoryPath, "*.json", SearchOption.AllDirectories))
                {
                    string fileName = Path.GetFileName(file);
                    if (NonLocalizationFileNames.Contains(fileName)) continue;

                    string rel = file.Substring(directoryPath.Length);
                    if (rel.IndexOf("UserSettings", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        rel.IndexOf("UsedLists", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        rel.IndexOf("backup", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }

                    if (fileName.Equals("deDE.json", StringComparison.OrdinalIgnoreCase) ||
                        fileName.Equals("frFR.json", StringComparison.OrdinalIgnoreCase) ||
                        fileName.Equals("esES.json", StringComparison.OrdinalIgnoreCase) ||
                        fileName.Equals("ruRU.json", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    try
                    {
                        long len = new FileInfo(file).Length;
                        if (len == 0 || len > 15 * 1024 * 1024) continue;
                        bool isZhFile = fileName.IndexOf("zhCN", StringComparison.OrdinalIgnoreCase) >= 0;
                        using var sr = new StreamReader(file, Encoding.UTF8);
                        ParseLocalizationStream(sr, isZhFile, output);
                    }
                    catch
                    {
                        // 忽略非本地化结构
                    }
                }
            }
            catch
            {
                // 忽略目录访问异常
            }
        }

        private static void ScanModEmbeddedStrings(
            Assembly asm,
            Dictionary<string, (string SourceText, bool BuiltinZhCn)> output)
        {
            if (asm == null) return;

            try
            {
                foreach (var resName in asm.GetManifestResourceNames())
                {
                    if (!resName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                    bool looksLikeLoc =
                        resName.IndexOf("localiz", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        resName.IndexOf("engb", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        resName.IndexOf("zhcn", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        resName.IndexOf("strings", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!looksLikeLoc) continue;

                    using var stream = asm.GetManifestResourceStream(resName);
                    if (stream == null) continue;
                    using var sr = new StreamReader(stream, Encoding.UTF8);
                    bool isZhFile = resName.IndexOf("zhcn", StringComparison.OrdinalIgnoreCase) >= 0;
                    ParseLocalizationStream(sr, isZhFile, output);
                }
            }
            catch
            {
                // 忽略动态程序集资源读取异常
            }
        }

        private static void ParseLocalizationStream(
            TextReader reader,
            bool isZhFile,
            Dictionary<string, (string SourceText, bool BuiltinZhCn)> output)
        {
            JToken token;
            try
            {
                using var jr = new JsonTextReader(reader);
                token = JToken.ReadFrom(jr);
            }
            catch
            {
                return;
            }

            void MergeEntry(string key, string srcText, bool builtinZh)
            {
                if (string.IsNullOrEmpty(key)) return;
                if (output.TryGetValue(key, out var existing))
                {
                    output[key] = (
                        string.IsNullOrEmpty(existing.SourceText) ? (srcText ?? string.Empty) : existing.SourceText,
                        existing.BuiltinZhCn || builtinZh);
                }
                else
                {
                    output[key] = (srcText ?? string.Empty, builtinZh);
                }
            }

            if (token is JArray arr)
            {
                foreach (var item in arr.OfType<JObject>())
                {
                    string key = item.Value<string>("Key");
                    if (string.IsNullOrEmpty(key)) continue;

                    string zh = item.Value<string>("zhCN");
                    string en = item.Value<string>("enGB");
                    string valueText = item.Value<string>("Value");

                    if (!string.IsNullOrEmpty(zh) || !string.IsNullOrEmpty(en))
                    {
                        MergeEntry(key, en ?? zh ?? string.Empty, !string.IsNullOrEmpty(zh));
                    }
                    else if (!string.IsNullOrEmpty(valueText))
                    {
                        MergeEntry(key, valueText, isZhFile && TextLanguageDetector.ContainsCjk(valueText));
                    }
                }
                return;
            }

            if (token is JObject obj)
            {
                if (obj["LocalizedStrings"] is JArray tttArr)
                {
                    foreach (var item in tttArr.OfType<JObject>())
                    {
                        string key = item.Value<string>("Key");
                        if (string.IsNullOrEmpty(key)) continue;
                        string zh = item.Value<string>("zhCN");
                        string en = item.Value<string>("enGB");
                        MergeEntry(key, en ?? zh ?? string.Empty, !string.IsNullOrEmpty(zh));
                    }
                    return;
                }

                if (obj["strings"] is JArray stdArr)
                {
                    foreach (var item in stdArr.OfType<JObject>())
                    {
                        string key = item.Value<string>("Key");
                        if (string.IsNullOrEmpty(key)) continue;
                        string val = item.Value<string>("Value") ?? string.Empty;
                        MergeEntry(key, val, isZhFile && TextLanguageDetector.ContainsCjk(val));
                    }
                    return;
                }

                if (obj.Properties().All(p => p.Value.Type == JTokenType.String))
                {
                    foreach (var prop in obj.Properties())
                    {
                        string val = prop.Value.Value<string>() ?? string.Empty;
                        MergeEntry(prop.Name, val, isZhFile && TextLanguageDetector.ContainsCjk(val));
                    }
                }
            }
        }
    }
}
