using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Blueprints.JsonSystem;
using Kingmaker.Localization;
using Kingmaker.Localization.Shared;
using Kingmaker.Modding;
using Newtonsoft.Json;
using QuickLocalization.Core;
using QuickLocalization.UI;
using UnityEngine;
using UnityModManagerNet;
using static UnityModManagerNet.UnityModManager.ModEntry;

namespace QuickLocalization
{
    public static class Main
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly ConcurrentQueue<Action> MainThreadQueue = new ConcurrentQueue<Action>();
        private static readonly JsonSerializer SharedJsonSerializer = JsonSerializer.CreateDefault();

        public static bool Enabled;
        public static UnityModManager.ModEntry ModEntry;
        public static QuickLocalizationSettings Settings;
        public static string ModLocalizationDirectory;
        public static string TTTLocalizationDirectory;
        public static string AllModDirectory;
        public static ModLogger Logger;

        public static List<LocalizationException> Exceptions = new List<LocalizationException>();
        public static List<LocalizationWarning> Warnings = new List<LocalizationWarning>();

        // 仅保存当前语言最终文本（比保留 6 国语言对象节省 ~70% 内存，且支持二次零解析瞬间覆盖）
        public static Dictionary<string, string> LoadedTextsByKey =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private static Locale _cachedTextsLocale;
        private static bool _hasCachedTexts = false;

        public static int AllTextCount = 0;
        public static int SuccessLoadCount = 0;
        public static int SkippedMissingModCount = 0;
        public static bool Editable = false;

        public static LocalizationScanner Scanner;
        public static ScanResult LastScanResult;
        public static SelfUpdateInfo LastSelfUpdate;
        public static ModAuditSnapshot LastAudit;

        public static volatile bool IsCheckingUpdates = false;
        public static volatile bool IsAuditing = false;
        public static volatile bool IsBatchSyncing = false;
        public static string LastNoticeMessage = string.Empty;

        public static ConcurrentDictionary<DirectoryKey, DownloadProgress> DownloadProgressDict =
            new ConcurrentDictionary<DirectoryKey, DownloadProgress>();

        private static Harmony _harmony;
        private static bool _isGetTextPatched = false;
        private static MethodInfo _getTextTargetMethod;
        private static MethodInfo _getTextPostfixMethod;

        private static CancellationTokenSource _lifetimeCts;
        private static int _waitForInitExecuted = 0;
        private static int _blueprintsInitExecuted = 0;

        public class DownloadProgress
        {
            public bool IsDownloading { get; set; }
            public int CurrentFile { get; set; }
            public int TotalFiles { get; set; }
            public string Status { get; set; }
        }

        public static bool Load(UnityModManager.ModEntry modEntry)
        {
            try
            {
                ModEntry = modEntry;
                Logger = modEntry.Logger;
                Enabled = modEntry.Enabled;
                Settings = QuickLocalizationSettings.LoadSafe(modEntry);

                ModLocalizationDirectory = Path.Combine(modEntry.Path, "Localization");
                TTTLocalizationDirectory = Path.Combine(modEntry.Path, "TTTLocalization");
                AllModDirectory = Path.GetFullPath(Path.Combine(modEntry.Path, ".."));

                _lifetimeCts = new CancellationTokenSource();
                Scanner = new LocalizationScanner(modEntry, Settings);
                RuntimeStringTracker.Initialize(modEntry.Path, Settings.RecordUntranslatedFeedback);

                modEntry.OnToggle = OnToggle;
                modEntry.OnGUI = QuickLocalizationUI.OnGUI;
                modEntry.OnUpdate = OnUpdate;
                modEntry.OnSaveGUI = OnSaveGUI;

                _harmony = new Harmony(modEntry.Info.Id);
                _harmony.PatchAll();

                _getTextTargetMethod = AccessTools.Method(typeof(LocalizationPack), nameof(LocalizationPack.GetText));
                _getTextPostfixMethod = AccessTools.Method(typeof(Main), nameof(GetTextDynamicPostfix));
                SyncGetTextPatch(Enabled && Settings.RecordUntranslatedFeedback);

                Logger.Log($"QuickLocalization v{modEntry.Info.Version} 初始化完成。");
            }
            catch (Exception e)
            {
                Logger?.Error($"Failed to load QuickLocalization: {e}");
            }

            return true;
        }

        public static bool OnToggle(UnityModManager.ModEntry modEntry, bool value)
        {
            Enabled = value;
            if (!value)
            {
                _lifetimeCts?.Cancel();
                _lifetimeCts?.Dispose();
                _lifetimeCts = null;

                Scanner?.Dispose();
                Scanner = null;
                DownloadProgressDict.Clear();
                SyncGetTextPatch(false);
                RuntimeStringTracker.FlushIfDirtyAsync(force: true);
            }
            else
            {
                _lifetimeCts ??= new CancellationTokenSource();
                Scanner ??= new LocalizationScanner(modEntry, Settings);
                RuntimeStringTracker.SetRecordingEnabled(Settings.RecordUntranslatedFeedback);
                SyncGetTextPatch(Settings.RecordUntranslatedFeedback);
                Reload(forceReparseFromDisk: true);
                ScanLocalOnlyAsync();
            }

            QuickLocalizationUI.InvalidateCache();
            return true;
        }

        /// <summary>
        /// 按需动态挂载/卸载 LocalizationPack.GetText Postfix：开关关闭时游戏热路径实现彻底 0 钩子损耗。
        /// </summary>
        public static void SyncGetTextPatch(bool shouldPatch)
        {
            if (_harmony == null || _getTextTargetMethod == null || _getTextPostfixMethod == null)
            {
                return;
            }

            try
            {
                if (shouldPatch && !_isGetTextPatched)
                {
                    _harmony.Patch(_getTextTargetMethod, postfix: new HarmonyMethod(_getTextPostfixMethod));
                    _isGetTextPatched = true;
                    Logger?.Log("已挂载运行时未汉化文本录制钩子。");
                }
                else if (!shouldPatch && _isGetTextPatched)
                {
                    _harmony.Unpatch(_getTextTargetMethod, _getTextPostfixMethod);
                    _isGetTextPatched = false;
                    Logger?.Log("已卸载运行时未汉化文本录制钩子（0开销模式）。");
                }
            }
            catch (Exception ex)
            {
                Logger?.Error($"动态切换 GetText 钩子失败: {ex.Message}");
            }
        }

        private static void GetTextDynamicPostfix(LocalizationPack __instance, string key, ref string __result)
        {
            RuntimeStringTracker.OnGetTextPostfix(__instance, key, __result);
        }

        private static void OnSaveGUI(UnityModManager.ModEntry modEntry)
        {
            Settings?.SaveSafe(modEntry);
            RuntimeStringTracker.FlushIfDirtyAsync(force: true);
        }

        private static void OnUpdate(UnityModManager.ModEntry modEntry, float dt)
        {
            if (!MainThreadQueue.IsEmpty)
            {
                while (MainThreadQueue.TryDequeue(out var action))
                {
                    try
                    {
                        action?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        Logger?.Error($"主线程回调执行失败: {ex}");
                    }
                }
            }

            RuntimeStringTracker.TickPeriodicFlush();
        }

        public static void EnqueueMainThread(Action action)
        {
            if (action != null)
            {
                MainThreadQueue.Enqueue(action);
            }
        }

        public static void RebuildScanner()
        {
            Scanner?.Dispose();
            Scanner = new LocalizationScanner(ModEntry, Settings);
            LastNoticeMessage = "已应用新镜像/超时配置";
            QuickLocalizationUI.InvalidateCache();
        }

        /// <summary>
        /// 加载/重注入汉化文本。forceReparseFromDisk=false 且缓存同语种已就绪时，仅执行 1-2ms 的纯内存覆盖，免除启动期重复磁盘 IO 与 LOH GC。
        /// </summary>
        public static void Reload(bool forceReparseFromDisk = true)
        {
            if (!Enabled || LocalizationManager.CurrentPack == null)
            {
                return;
            }

            var currentPack = LocalizationManager.CurrentPack;
            Locale activeLocale = currentPack.Locale;
            RuntimeStringTracker.UpdateCurrentLocale(activeLocale);

            RuntimeStringTracker.IsQuickLocalizationReloading = true;
            try
            {
                if (!forceReparseFromDisk && _hasCachedTexts && _cachedTextsLocale == activeLocale)
                {
                    currentPack.m_Strings ??= new Dictionary<string, LocalizationPack.StringEntry>();
                    foreach (var pair in LoadedTextsByKey)
                    {
                        currentPack.m_Strings[pair.Key] = new LocalizationPack.StringEntry { Text = pair.Value };
                    }
                    Logger?.Log($"内存快速重注入 {LoadedTextsByKey.Count} 条汉化文本。");
                    QuickLocalizationUI.InvalidateCache();
                    return;
                }

                AllTextCount = 0;
                SuccessLoadCount = 0;
                SkippedMissingModCount = 0;
                Exceptions.Clear();
                Warnings.Clear();
                LoadedTextsByKey.Clear();

                var combinedPack = new MultiLocalizationPack();

                if (Directory.Exists(ModLocalizationDirectory))
                {
                    var files = Directory.GetFiles(ModLocalizationDirectory, "*.json", SearchOption.AllDirectories);
                    Logger.Log("读取本地化目录：" + ModLocalizationDirectory);
                    foreach (var file in files)
                    {
                        AllTextCount++;
                        try
                        {
                            List<MultiLocaleString> list;
                            using (var sr = new StreamReader(file, Encoding.UTF8))
                            using (var jr = new JsonTextReader(sr))
                            {
                                list = SharedJsonSerializer.Deserialize<List<MultiLocaleString>>(jr);
                            }

                            var deduped = TttMergeEngine.DeduplicateStandard(list, out var warnList);
                            foreach (var w in warnList)
                            {
                                Warnings.Add(new LocalizationWarning(file, w));
                            }
                            combinedPack.AddStrings(deduped);
                            SuccessLoadCount++;
                        }
                        catch (Exception e)
                        {
                            Logger.Error($"加载本地化文件失败 {file}\n{e}");
                            Exceptions.Add(new LocalizationException($"加载本地化文件失败 {file}", e));
                        }
                    }
                }

                if (Directory.Exists(TTTLocalizationDirectory))
                {
                    var tttFiles = Directory.GetFiles(TTTLocalizationDirectory, "*.json", SearchOption.AllDirectories);
                    Logger.Log("读取TTT本地化目录：" + TTTLocalizationDirectory);
                    foreach (var file in tttFiles)
                    {
                        AllTextCount++;
                        try
                        {
                            TTTMultiLocalizationPack pack;
                            using (var sr = new StreamReader(file, Encoding.UTF8))
                            using (var jr = new JsonTextReader(sr))
                            {
                                pack = SharedJsonSerializer.Deserialize<TTTMultiLocalizationPack>(jr);
                            }
                            if (pack == null) continue;

                            pack.Strings = TttMergeEngine.DeduplicateTtt(pack.Strings, out var warnList);
                            foreach (var w in warnList)
                            {
                                Warnings.Add(new LocalizationWarning(file, w));
                            }

                            if (!string.IsNullOrEmpty(pack.ModPath))
                            {
                                var targetPath = Path.Combine(AllModDirectory, pack.ModPath);
                                if (!File.Exists(targetPath))
                                {
                                    SkippedMissingModCount++;
                                    if (Settings.WarnMissingTttTargetMod)
                                    {
                                        Warnings.Add(new LocalizationWarning(file, $"对应的原 Mod 语言文件不存在: {targetPath}"));
                                    }
                                    continue;
                                }

                                TTTMultiLocalizationPack rawPack;
                                using (var rawSr = new StreamReader(targetPath, Encoding.UTF8))
                                using (var rawJr = new JsonTextReader(rawSr))
                                {
                                    rawPack = SharedJsonSerializer.Deserialize<TTTMultiLocalizationPack>(rawJr);
                                }
                                pack.Strings = TttMergeEngine.RemapTttKeys(pack.Strings, rawPack?.Strings);
                            }

                            combinedPack.AddStrings(pack.GetMulStringList());
                            SuccessLoadCount++;
                        }
                        catch (Exception e)
                        {
                            Logger.Error($"加载TTT本地化文件 {file} 失败：{e}");
                            Exceptions.Add(new LocalizationException($"加载TTT本地化文件 {file} 失败", e));
                        }
                    }
                }

                combinedPack.WriteTo(currentPack, LoadedTextsByKey);
                _cachedTextsLocale = activeLocale;
                _hasCachedTexts = true;
                Logger.Log($"汉化重载完成: {SuccessLoadCount}/{AllTextCount} 文件成功, 共注入 {LoadedTextsByKey.Count} 条文本。");
            }
            finally
            {
                RuntimeStringTracker.IsQuickLocalizationReloading = false;
            }

            QuickLocalizationUI.InvalidateCache();
        }

        public static async void ScanLocalOnlyAsync()
        {
            if (Scanner == null) return;
            try
            {
                var result = await Scanner.ScanLocalOnlyAsync(ModLocalizationDirectory, TTTLocalizationDirectory)
                    .ConfigureAwait(false);
                EnqueueMainThread(() =>
                {
                    LastScanResult = result;
                    QuickLocalizationUI.InvalidateCache();
                });
            }
            catch (Exception ex)
            {
                Logger?.Error($"本地目录扫描失败: {ex.Message}");
            }
        }

        public static async void CheckUpdatesAsync(bool allowAutoApplyPacks = false)
        {
            if (Scanner == null || IsCheckingUpdates) return;
            IsCheckingUpdates = true;
            var token = _lifetimeCts?.Token ?? CancellationToken.None;

            try
            {
                var result = await Scanner.ScanAndCheckUpdatesAsync(
                    ModLocalizationDirectory,
                    TTTLocalizationDirectory,
                    token).ConfigureAwait(false);

                SelfUpdateInfo selfUpdate = null;
                if (Settings.CheckSelfUpdateOnStartup && ModEntry != null)
                {
                    selfUpdate = await Scanner.CheckSelfUpdateAsync(ModEntry.Info.Version, token)
                        .ConfigureAwait(false);
                }

                var outdated = result.RemoteInfoAvailable
                    ? result.AllDirectories.Where(d => d.Status == DirectoryStatus.HasUpdate).ToList()
                    : new List<DirectoryItem>();

                EnqueueMainThread(() =>
                {
                    LastScanResult = result;
                    if (selfUpdate != null) LastSelfUpdate = selfUpdate;
                    LastNoticeMessage = result.RemoteInfoAvailable
                        ? (outdated.Count > 0 ? $"发现 {outdated.Count} 个汉化包可更新" : "全部本地汉化包均为最新")
                        : "远程信息暂时不可用";
                    QuickLocalizationUI.InvalidateCache();

                    if (allowAutoApplyPacks && Settings.AutoUpdatePacksOnStartup && outdated.Count > 0)
                    {
                        DownloadDirectoriesBatchAsync(outdated);
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // 正常取消
            }
            catch (Exception ex)
            {
                Logger?.Error($"检查更新失败: {ex}");
                EnqueueMainThread(() =>
                {
                    Exceptions.Add(new LocalizationException("检查更新失败", ex));
                });
            }
            finally
            {
                IsCheckingUpdates = false;
            }
        }

        public static async void PerformDirectoryActionAsync(DirectoryItem directory)
        {
            if (Scanner == null || directory == null || !Enabled) return;
            var key = directory.Key;
            var token = _lifetimeCts?.Token ?? CancellationToken.None;

            try
            {
                DownloadProgressDict[key] = new DownloadProgress
                {
                    IsDownloading = true,
                    CurrentFile = 0,
                    TotalFiles = directory.RemoteFiles?.Count ?? 0,
                    Status = "下载中"
                };

                string targetBasePath = directory.Type == DirectoryType.Localization
                    ? ModLocalizationDirectory
                    : TTTLocalizationDirectory;

                bool forceOverwrite = directory.Status == DirectoryStatus.Latest ||
                                      directory.Status == DirectoryStatus.NotRecorded;

                bool success = await Scanner.SyncDirectoryAsync(
                    directory,
                    targetBasePath,
                    forceOverwrite,
                    (curr, total) =>
                    {
                        if (DownloadProgressDict.TryGetValue(key, out var p))
                        {
                            p.CurrentFile = curr;
                            p.TotalFiles = total;
                        }
                    },
                    token).ConfigureAwait(false);

                if (DownloadProgressDict.TryGetValue(key, out var pEnd))
                {
                    pEnd.IsDownloading = false;
                    pEnd.Status = success ? "完成" : "失败";
                }

                if (success)
                {
                    EnqueueMainThread(() =>
                    {
                        Reload(forceReparseFromDisk: true);
                        LastNoticeMessage = $"{directory.Name} 同步成功";
                    });

                    // 直接基于内存缓存的 info.json 刷新本地状态，免重复网络请求
                    var refreshed = await Scanner.RefreshLocalAgainstCachedRemoteAsync(
                        ModLocalizationDirectory,
                        TTTLocalizationDirectory,
                        token).ConfigureAwait(false);

                    EnqueueMainThread(() =>
                    {
                        LastScanResult = refreshed;
                        DownloadProgressDict.TryRemove(key, out _);
                        QuickLocalizationUI.InvalidateCache();
                        if (LastAudit != null) RunModAuditAsync(forceRescanDisk: false);
                    });
                }
                else
                {
                    await Task.Delay(2500, token).ConfigureAwait(false);
                    DownloadProgressDict.TryRemove(key, out _);
                }
            }
            catch (OperationCanceledException)
            {
                DownloadProgressDict.TryRemove(key, out _);
            }
            catch (Exception ex)
            {
                Logger?.Error($"目录操作失败 ({directory.Name}): {ex}");
                DownloadProgressDict.TryRemove(key, out _);
            }
        }

        public static void UpdateAllOutdatedAsync()
        {
            if (LastScanResult == null) return;
            var outdated = LastScanResult.AllDirectories
                .Where(d => d.Status == DirectoryStatus.HasUpdate)
                .ToList();
            if (outdated.Count > 0)
            {
                DownloadDirectoriesBatchAsync(outdated);
            }
        }

        public static async void DownloadDirectoriesBatchAsync(List<DirectoryItem> directories)
        {
            if (Scanner == null || directories == null || directories.Count == 0 || IsBatchSyncing) return;
            IsBatchSyncing = true;
            var token = _lifetimeCts?.Token ?? CancellationToken.None;

            try
            {
                foreach (var d in directories)
                {
                    DownloadProgressDict[d.Key] = new DownloadProgress
                    {
                        IsDownloading = true,
                        CurrentFile = 0,
                        TotalFiles = d.ChangedFiles?.Count > 0 ? d.ChangedFiles.Count : (d.RemoteFiles?.Count ?? 0),
                        Status = "队列中"
                    };
                }

                var (ok, fail) = await Scanner.SyncDirectoriesBatchAsync(
                    directories,
                    ModLocalizationDirectory,
                    TTTLocalizationDirectory,
                    (dir, curr, total) =>
                    {
                        if (DownloadProgressDict.TryGetValue(dir.Key, out var p))
                        {
                            p.IsDownloading = true;
                            p.CurrentFile = curr;
                            p.TotalFiles = total;
                            p.Status = "下载中";
                        }
                    },
                    token).ConfigureAwait(false);

                foreach (var d in directories)
                {
                    DownloadProgressDict.TryRemove(d.Key, out _);
                }

                var refreshed = await Scanner.RefreshLocalAgainstCachedRemoteAsync(
                    ModLocalizationDirectory,
                    TTTLocalizationDirectory,
                    token).ConfigureAwait(false);

                EnqueueMainThread(() =>
                {
                    if (ok > 0) Reload(forceReparseFromDisk: true);
                    LastScanResult = refreshed;
                    LastNoticeMessage = $"批量同步完成: 成功 {ok} 个，失败 {fail} 个";
                    QuickLocalizationUI.InvalidateCache();
                    if (LastAudit != null) RunModAuditAsync(forceRescanDisk: false);
                });
            }
            catch (OperationCanceledException)
            {
                foreach (var d in directories) DownloadProgressDict.TryRemove(d.Key, out _);
            }
            catch (Exception ex)
            {
                Logger?.Error($"批量同步出错: {ex}");
            }
            finally
            {
                IsBatchSyncing = false;
            }
        }

        /// <summary>
        /// 按需三阶段审计：后台扫描/读取静态缓存 -> 主线程 <1ms 微查询涉及的 Key -> 后台算完写回 UI。
        /// </summary>
        public static async void RunModAuditAsync(bool forceRescanDisk = false)
        {
            if (IsAuditing || !Enabled) return;
            IsAuditing = true;
            var scanSnapshot = LastScanResult;

            try
            {
                RuntimeStringTracker.RefreshAssemblyMap();
                var prepared = await Task.Run(() => ModLocalizationAuditor.PrepareAuditContext(forceRescanDisk)).ConfigureAwait(false);

                var tcs = new TaskCompletionSource<Dictionary<string, string>>();
                EnqueueMainThread(() =>
                {
                    try
                    {
                        tcs.TrySetResult(ModLocalizationAuditor.QueryActiveTextsOnMainThread(prepared.UniqueKeys));
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                });

                var activeTexts = await tcs.Task.ConfigureAwait(false);
                var audit = await Task.Run(() => ModLocalizationAuditor.FinalizeAudit(prepared, activeTexts, scanSnapshot)).ConfigureAwait(false);

                EnqueueMainThread(() =>
                {
                    LastAudit = audit;
                    QuickLocalizationUI.InvalidateCache();
                });
            }
            catch (Exception ex)
            {
                Logger?.Error($"Mod 汉化状态扫描失败: {ex}");
            }
            finally
            {
                IsAuditing = false;
            }
        }

        public static void CopyFeedbackMarkdown()
        {
            try
            {
                var report = BuildCurrentFeedbackReportData();
                string md = FeedbackReportBuilder.BuildMarkdownSummary(report);
                GUIUtility.systemCopyBuffer = md;
                LastNoticeMessage = "已将 Markdown 反馈摘要复制到剪贴板！";
            }
            catch (Exception ex)
            {
                Logger?.Error($"复制反馈摘要失败: {ex}");
            }
        }

        public static void ExportFeedbackPackage()
        {
            try
            {
                RuntimeStringTracker.FlushIfDirtyAsync(force: true);
                var report = BuildCurrentFeedbackReportData();
                string feedbackDir = Path.Combine(ModEntry.Path, "Feedback");
                Directory.CreateDirectory(feedbackDir);

                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string reportPath = Path.Combine(feedbackDir, $"report_{stamp}.md");
                File.WriteAllText(reportPath, FeedbackReportBuilder.BuildMarkdownSummary(report, maxSamplesPerMod: 15), Utf8NoBom);

                int exportedMods = 0;
                foreach (var item in report.Mods)
                {
                    if (item.SampleUntranslated == null || item.SampleUntranslated.Count == 0) continue;
                    string safeName = FeedbackReportBuilder.SanitizeFileName(item.Mod.Id);
                    string modJsonPath = Path.Combine(feedbackDir, $"{safeName}_untranslated.json");
                    File.WriteAllText(modJsonPath, FeedbackReportBuilder.BuildMultiLocaleTemplateJson(item.SampleUntranslated), Utf8NoBom);
                    exportedMods++;
                }

                if (report.UnattributedEntries.Count > 0)
                {
                    string unkPath = Path.Combine(feedbackDir, "Unattributed_untranslated.json");
                    File.WriteAllText(unkPath, FeedbackReportBuilder.BuildMultiLocaleTemplateJson(report.UnattributedEntries), Utf8NoBom);
                }

                LastNoticeMessage = $"已导出报告 report_{stamp}.md 与 {exportedMods} 份待翻译 JSON 模板";
                Logger.Log($"反馈包已导出至: {feedbackDir}");
            }
            catch (Exception ex)
            {
                Logger?.Error($"导出反馈包失败: {ex}");
                Exceptions.Add(new LocalizationException("导出反馈包失败", ex));
            }
        }

        public static void ExportSingleModTemplate(ModAuditReportItem item)
        {
            if (item == null || item.SampleUntranslated == null || item.SampleUntranslated.Count == 0) return;
            try
            {
                string feedbackDir = Path.Combine(ModEntry.Path, "Feedback");
                Directory.CreateDirectory(feedbackDir);
                string safeName = FeedbackReportBuilder.SanitizeFileName(item.Mod.Id);
                string path = Path.Combine(feedbackDir, $"{safeName}_untranslated.json");
                File.WriteAllText(path, FeedbackReportBuilder.BuildMultiLocaleTemplateJson(item.SampleUntranslated), Utf8NoBom);
                LastNoticeMessage = $"已导出 {safeName}_untranslated.json";
            }
            catch (Exception ex)
            {
                Logger?.Error($"导出 Mod 模板失败: {ex}");
            }
        }

        private static FeedbackReportData BuildCurrentFeedbackReportData()
        {
            if (LastAudit == null)
            {
                RuntimeStringTracker.RefreshAssemblyMap();
                LastAudit = ModLocalizationAuditor.RunAuditSynchronous(LastScanResult);
                QuickLocalizationUI.InvalidateCache();
            }

            string gameVer = string.Empty;
            try { gameVer = GameVersion.GetVersion(); } catch { }

            return new FeedbackReportData
            {
                GeneratedAtUtc = DateTime.UtcNow,
                GameVersion = gameVer,
                QuickLocalizationVersion = ModEntry?.Info?.Version ?? string.Empty,
                CurrentLocale = LocalizationManager.CurrentLocale.ToString(),
                Mods = LastAudit?.Items ?? new List<ModAuditReportItem>(),
                UnattributedEntries = LastAudit?.UnattributedCaptured ?? new List<CapturedUntranslatedEntry>()
            };
        }

        #region Harmony Patches

        [HarmonyPatch(typeof(LocalizationManager), nameof(LocalizationManager.WaitForInit))]
        internal static class LocalizationWaitForInitPatch
        {
            [HarmonyPostfix]
            private static void Postfix()
            {
                if (!Enabled) return;
                if (Interlocked.CompareExchange(ref _waitForInitExecuted, 1, 0) != 0)
                {
                    return;
                }

                Logger.Log("游戏本地化初始化完成，抓取非汉字原版基线并加载汉化文本...");
                RuntimeStringTracker.CaptureVanillaSnapshot();
                Reload(forceReparseFromDisk: false);

                if (Settings.AutoCheckUpdatesOnStartup)
                {
                    CheckUpdatesAsync(allowAutoApplyPacks: true);
                }
                else
                {
                    ScanLocalOnlyAsync();
                }
            }
        }

        [HarmonyPatch(typeof(BlueprintsCache), nameof(BlueprintsCache.Init))]
        internal static class BlueprintsCacheInitPatch
        {
            [HarmonyPostfix]
            [HarmonyPriority(Priority.Last)]
            private static void Postfix()
            {
                if (!Enabled) return;
                if (Interlocked.CompareExchange(ref _blueprintsInitExecuted, 1, 0) != 0)
                {
                    return;
                }

                Logger.Log("BlueprintsCache.Init 完成，快速内存重注入汉化文本（跳过重复读盘）。");
                RuntimeStringTracker.RefreshAssemblyMap();
                Reload(forceReparseFromDisk: false);
            }
        }

        [HarmonyPatch(typeof(LocalizationManager), nameof(LocalizationManager.OnLocaleChanged))]
        internal static class LocalizationOnLocaleChangedPatch
        {
            [HarmonyPostfix]
            private static void Postfix()
            {
                if (!Enabled) return;
                RuntimeStringTracker.UpdateCurrentLocale(LocalizationManager.CurrentLocale);
                Logger.Log($"检测到语言切换为 {LocalizationManager.CurrentLocale}，重注入 QuickLocalization 文本...");
                Reload(forceReparseFromDisk: false);
            }
        }

        [HarmonyPatch(typeof(OwlcatModification), nameof(OwlcatModification.ApplyLocalization))]
        internal static class OwlcatApplyLocalizationPatch
        {
            [HarmonyPrefix]
            private static void Prefix(OwlcatModification __instance)
            {
                RuntimeStringTracker.PushOwlcatContext(__instance);
            }

            [HarmonyFinalizer]
            private static void Finalizer()
            {
                RuntimeStringTracker.PopOwlcatContext();
            }
        }

        [HarmonyPatch(typeof(LocalizationPack), nameof(LocalizationPack.AddStrings))]
        internal static class LocalizationPackAddStringsPatch
        {
            [HarmonyPostfix]
            private static void Postfix(LocalizationPack __instance, LocalizationPack pack)
            {
                RuntimeStringTracker.RecordPackAdded(pack);

                // 防止其他 Mod 在后置阶段 AddStrings 覆盖 QuickLocalization 已注入的汉化
                if (!RuntimeStringTracker.IsQuickLocalizationReloading &&
                    Enabled &&
                    __instance != null &&
                    ReferenceEquals(__instance, LocalizationManager.CurrentPack) &&
                    pack?.m_Strings != null &&
                    LoadedTextsByKey.Count > 0)
                {
                    foreach (var k in pack.m_Strings.Keys)
                    {
                        if (LoadedTextsByKey.TryGetValue(k, out var qlText) && !string.IsNullOrEmpty(qlText))
                        {
                            __instance.m_Strings[k] = new LocalizationPack.StringEntry { Text = qlText };
                        }
                    }
                }
            }
        }

        [HarmonyPatch(typeof(LocalizationPack), nameof(LocalizationPack.PutString))]
        internal static class LocalizationPackPutStringPatch
        {
            [HarmonyPrefix]
            private static void Prefix(LocalizationPack __instance, string key, ref string val)
            {
                // 防止 RespecMod 等在运行时延迟 PutString 把已汉化好的词条覆写回英文
                if (!RuntimeStringTracker.IsQuickLocalizationReloading &&
                    Enabled &&
                    __instance != null &&
                    ReferenceEquals(__instance, LocalizationManager.CurrentPack) &&
                    !string.IsNullOrEmpty(key) &&
                    LoadedTextsByKey.TryGetValue(key, out var qlText) &&
                    !string.IsNullOrEmpty(qlText))
                {
                    val = qlText;
                }
            }

            [HarmonyPostfix]
            private static void Postfix(string key)
            {
                RuntimeStringTracker.RecordStringPut(key);
            }
        }

        #endregion
    }
}
