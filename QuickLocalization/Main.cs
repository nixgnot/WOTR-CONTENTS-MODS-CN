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
        public static string CustomLocalizationDirectory;
        public static string AllModDirectory;
        public static ModLogger Logger;

        public static List<LocalizationException> Exceptions = new List<LocalizationException>();
        public static List<LocalizationWarning> Warnings = new List<LocalizationWarning>();

        // 只保留当前语言的最终文本和生效来源，切换语言时重新解析。
        public static Dictionary<string, string> LoadedTextsByKey =
            new Dictionary<string, string>(StringComparer.Ordinal);
        public static Dictionary<string, string> LoadedSourcesByKey =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private static Dictionary<string, List<(string English, string Text, string File)>> _conflicts = new();
        private static Locale _cachedTextsLocale;
        private static LocalizationPack _patchedPack;
        private static readonly Dictionary<string, LocalizationPack.StringEntry?> Originals =
            new Dictionary<string, LocalizationPack.StringEntry?>(StringComparer.Ordinal);
        public static int SkippedBlankCount;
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
        public static bool IsSyncBusy => IsCheckingUpdates || IsBatchSyncing;
        public static string LastNoticeMessage = string.Empty;

        public static ConcurrentDictionary<DirectoryKey, DownloadProgress> DownloadProgressDict =
            new ConcurrentDictionary<DirectoryKey, DownloadProgress>();

        private static Harmony _harmony;
        private static bool _isGetTextPatched = false;
        private static MethodInfo _getTextTargetMethod;
        private static MethodInfo _getTextPostfixMethod;

        private static CancellationTokenSource _lifetimeCts;
        private static bool _auditRequested;
        private static bool _startupCheckPending;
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
                CustomLocalizationDirectory = Path.Combine(modEntry.Path, "Custom");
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
                Logger?.Error($"QuickLocalization 初始化失败: {e}");
                Enabled = false;
                _harmony?.UnpatchAll(modEntry.Info.Id);
                Scanner?.Dispose();
                return false;
            }

            return true;
        }

        public static bool OnToggle(UnityModManager.ModEntry modEntry, bool value)
        {
            Enabled = value;
            if (!value)
            {
                RestoreOriginals();
                LoadedTextsByKey.Clear();
                LoadedSourcesByKey.Clear();
                _conflicts.Clear();
                _startupCheckPending = false;
                _hasCachedTexts = false;
                LastAudit = null;
                _auditRequested = false;
                _lifetimeCts?.Cancel();
                _lifetimeCts?.Dispose();
                _lifetimeCts = null;

                Scanner?.Dispose();
                Scanner = null;
                IsBatchSyncing = IsCheckingUpdates = IsAuditing = false;
                LastScanResult = null;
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

        internal static void ReloadUmm()
        {
            try { UmmLocalization.Reload(_harmony); }
            catch (Exception ex) { Logger?.Warning($"UMM 菜单汉化加载失败: {ex.Message}"); }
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
            if (IsSyncBusy || !Enabled) return;
            Scanner?.Dispose();
            Scanner = new LocalizationScanner(ModEntry, Settings);
            LastScanResult = null;
            ScanLocalOnlyAsync();
            LastNoticeMessage = "已应用新镜像/超时配置";
            QuickLocalizationUI.InvalidateCache();
        }

        private static void RestoreOriginals()
        {
            var pack = _patchedPack;
            if (pack != null)
            {
                lock (pack.m_Lock)
                {
                    foreach (var pair in Originals)
                    {
                        if (!pack.m_Strings.TryGetValue(pair.Key, out var now) || now.Offset != 0 ||
                            !LoadedTextsByKey.TryGetValue(pair.Key, out var ours) || now.Text != ours) continue;
                        if (pair.Value.HasValue) pack.m_Strings[pair.Key] = pair.Value.Value;
                        else pack.m_Strings.Remove(pair.Key);
                    }
                    Originals.Clear();
                    _patchedPack = null;
                }
            }
        }

        // 原版词条有时只保存二进制偏移量。连同偏移量保存，并在原 Mod 延迟注入时更新底稿。
        private static void ApplyTranslation(LocalizationPack pack, string key, string translation)
        {
            if (key.StartsWith(UmmText.Prefix, StringComparison.Ordinal)) return;
            Originals[key] = pack.m_Strings.TryGetValue(key, out var original) ? original : null;
            pack.m_Strings[key] = new LocalizationPack.StringEntry { Text = translation };
        }

        // 不同 Mod 有时复用同一 Key。能识别底稿时优先选对应原文，否则使用最后加载的版本。
        private static void ResolveConflict(LocalizationPack pack, string key)
        {
            if (!_conflicts.TryGetValue(key, out var choices)) return;
            pack.m_Strings.TryGetValue(key, out var original);
            var selected = choices[choices.Count - 1];
            if (!string.IsNullOrWhiteSpace(original.Text))
            {
                foreach (var choice in choices)
                    if (choice.English == original.Text) selected = choice;
            }
            if (LoadedSourcesByKey[key] == selected.File) return;
            LoadedTextsByKey[key] = selected.Text;
            LoadedSourcesByKey[key] = selected.File;
            QuickLocalizationUI.InvalidateCache();
        }

        private static void ReapplyLateWrite(LocalizationPack pack, string key)
        {
            if (!Enabled || pack == null || !ReferenceEquals(pack, _patchedPack) ||
                pack.Locale != _cachedTextsLocale || string.IsNullOrEmpty(key)) return;
            lock (pack.m_Lock)
            {
                if (!ReferenceEquals(pack, _patchedPack)) return;
                ResolveConflict(pack, key);
                if (LoadedTextsByKey.TryGetValue(key, out var text)) ApplyTranslation(pack, key, text);
            }
        }

        private static void ApplyTranslations(LocalizationPack pack)
        {
            lock (pack.m_Lock)
            {
                pack.m_Strings ??= new Dictionary<string, LocalizationPack.StringEntry>();
                _patchedPack = pack;
                foreach (string key in _conflicts.Keys) ResolveConflict(pack, key);
                foreach (var pair in LoadedTextsByKey) ApplyTranslation(pack, pair.Key, pair.Value);
            }
        }

        /// <summary>
        /// 缓存同语种已就绪时可以从内存重新注入，手动重载始终读盘。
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
                    RestoreOriginals();
                    ApplyTranslations(currentPack);
                    Logger?.Log($"内存快速重注入 {LoadedTextsByKey.Count} 条汉化文本。");
                    QuickLocalizationUI.InvalidateCache();
                    return;
                }

                AllTextCount = 0;
                SuccessLoadCount = 0;
                SkippedMissingModCount = 0;
                Exceptions.Clear();
                Warnings.Clear();
                SkippedBlankCount = 0;
                var next = new Dictionary<string, string>(StringComparer.Ordinal);
                var sources = new Dictionary<string, string>(StringComparer.Ordinal);
                var english = new Dictionary<string, string>(StringComparer.Ordinal);
                var conflicts = new Dictionary<string, List<(string English, string Text, string File)>>();
                void Merge(string file, List<MultiLocaleString> entries, bool custom = false)
                {
                    foreach (var entry in entries)
                    {
                        string text = entry.Translation(activeLocale);
                        if (custom) conflicts.Remove(entry.Key);
                        else if (next.TryGetValue(entry.Key, out var previous) && (text != previous || conflicts.ContainsKey(entry.Key)))
                        {
                            Warnings.Add(new LocalizationWarning(file, $"词条 {entry.Key} 与 {sources[entry.Key]} 存在不同译文，可在生效译文页查看来源"));
                            if (!conflicts.TryGetValue(entry.Key, out var choices))
                            {
                                choices = new List<(string, string, string)> { (english[entry.Key], previous, sources[entry.Key]) };
                                conflicts.Add(entry.Key, choices);
                            }
                            choices.Add((entry.enGB, text, file));
                        }
                        next[entry.Key] = text;
                        sources[entry.Key] = file;
                        english[entry.Key] = entry.enGB;
                    }
                }

                IEnumerable<string> JsonFiles(string directory)
                {
                    if (!Directory.Exists(directory)) return Array.Empty<string>();
                    try
                    {
                        return Directory.GetFiles(directory, "*.json", SearchOption.AllDirectories)
                            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
                    }
                    catch (Exception ex)
                    {
                        Exceptions.Add(new LocalizationException($"读取目录失败 {directory}", ex));
                        return Array.Empty<string>();
                    }
                }

                void LoadStandard(string directory)
                {
                    foreach (var file in JsonFiles(directory))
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

                            if (list == null) throw new InvalidDataException("缺少词条数组");
                            SkippedBlankCount += list.RemoveAll(e => e != null && string.IsNullOrWhiteSpace(e.Translation(activeLocale)));
                            var deduped = TttMergeEngine.DeduplicateStandard(list, out var warnList);
                            foreach (var w in warnList)
                            {
                                Warnings.Add(new LocalizationWarning(file, w));
                            }
                            Merge(file, deduped, directory == CustomLocalizationDirectory);
                            SuccessLoadCount++;
                        }
                        catch (Exception e)
                        {
                            Logger?.Error($"加载本地化文件失败 {file}\n{e}");
                            Exceptions.Add(new LocalizationException($"加载本地化文件失败 {file}", e));
                        }
                    }
                }

                LoadStandard(ModLocalizationDirectory);
                void LoadTtt()
                {
                    foreach (var file in JsonFiles(TTTLocalizationDirectory))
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
                            if (pack?.Strings == null) throw new InvalidDataException("缺少 LocalizedStrings");
                            SkippedBlankCount += pack.Strings.RemoveAll(e => e != null && string.IsNullOrWhiteSpace(e.Translation(activeLocale)));
                            pack.Strings = TttMergeEngine.DeduplicateTtt(pack.Strings, out var warnList,
                                remapByName: false, translation: e => e.Translation(activeLocale));
                            foreach (var w in warnList)
                            {
                                Warnings.Add(new LocalizationWarning(file, w));
                            }

                            if (!string.IsNullOrEmpty(pack.ModPath))
                            {
                                var targetPath = PackSync.ResolveJsonPath(AllModDirectory, pack.ModPath);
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
                                pack.Strings = TttMergeEngine.RemapTttKeys(pack.Strings, rawPack?.Strings, e => e.enGB);
                            }

                            Merge(file, pack.GetMulStringList());
                            SuccessLoadCount++;
                        }
                        catch (Exception e)
                        {
                            Logger?.Error($"加载TTT本地化文件 {file} 失败：{e}");
                            Exceptions.Add(new LocalizationException($"加载TTT本地化文件 {file} 失败", e));
                        }
                    }
                }

                LoadTtt();
                if (ModEntry != null) LoadStandard(Path.Combine(ModEntry.Path, "UMMLocalization"));
                LoadStandard(CustomLocalizationDirectory);
                RestoreOriginals();
                LoadedTextsByKey = next;
                ReloadUmm();
                LoadedSourcesByKey = sources;
                _conflicts = conflicts;
                _cachedTextsLocale = activeLocale;
                ApplyTranslations(currentPack);
                _hasCachedTexts = true;
                if (LastAudit != null || IsAuditing) RunModAuditAsync();
                Logger?.Log($"汉化重载完成: {SuccessLoadCount}/{AllTextCount} 文件成功, 共注入 {LoadedTextsByKey.Count} 条文本。");
            }
            catch (Exception e)
            {
                Logger?.Error($"读取汉化目录失败: {e}");
                Exceptions.Add(new LocalizationException("读取汉化目录失败", e));
            }
            finally
            {
                RuntimeStringTracker.IsQuickLocalizationReloading = false;
            }

            QuickLocalizationUI.InvalidateCache();
        }

        public static void ScanLocalOnlyAsync() => ScanAsync(false, false);

        public static void CheckUpdatesAsync(bool allowAutoApplyPacks = false) => ScanAsync(true, allowAutoApplyPacks);

        private static async void ScanAsync(bool online, bool allowAutoApplyPacks)
        {
            var scanner = Scanner;
            if (!Enabled || scanner == null) return;
            if (IsSyncBusy)
            {
                if (online && allowAutoApplyPacks) _startupCheckPending = true;
                return;
            }
            IsCheckingUpdates = true;
            var token = _lifetimeCts.Token;
            try
            {
                var result = online
                    ? await scanner.ScanAndCheckUpdatesAsync(ModLocalizationDirectory, TTTLocalizationDirectory, token).ConfigureAwait(false)
                    : await scanner.ScanLocalOnlyAsync(ModLocalizationDirectory, TTTLocalizationDirectory).ConfigureAwait(false);

                SelfUpdateInfo selfUpdate = null;
                if (online && Settings.CheckSelfUpdateOnStartup && !token.IsCancellationRequested)
                    selfUpdate = await scanner.CheckSelfUpdateAsync(ModEntry.Info.Version, token).ConfigureAwait(false);

                EnqueueMainThread(() =>
                {
                    if (token.IsCancellationRequested) return;
                    IsCheckingUpdates = false;
                    LastScanResult = result;
                    if (selfUpdate != null) LastSelfUpdate = selfUpdate;
                    if (online)
                    {
                        int count = result.AllDirectories.Count(d => d.Status == DirectoryStatus.HasUpdate && !d.HasLocalChanges);
                        int modified = result.AllDirectories.Count(d => d.HasLocalChanges);
                        LastNoticeMessage = result.RemoteInfoAvailable
                            ? $"可更新 {count} 个汉化包，保护本地修改 {modified} 个"
                            : "无法获取远程清单，可继续使用本地汉化";
                    }
                    QuickLocalizationUI.InvalidateCache();
                    if (LastAudit != null || IsAuditing) RunModAuditAsync();
                    if (allowAutoApplyPacks && Settings.AutoUpdatePacksOnStartup) UpdateAllOutdatedAsync();
                    ResumeStartupCheck();
                });
            }
            catch (Exception ex)
            {
                EnqueueMainThread(() =>
                {
                    if (token.IsCancellationRequested) return;
                    IsCheckingUpdates = false;
                    LastNoticeMessage = "扫描汉化目录失败，详见设置与日志";
                    Exceptions.Add(new LocalizationException("扫描汉化目录失败", ex));
                    Logger?.Error($"扫描汉化目录失败: {ex}");
                    ResumeStartupCheck();
                });
            }
        }

        private static void ResumeStartupCheck()
        {
            if (!_startupCheckPending || IsSyncBusy) return;
            _startupCheckPending = false;
            if (Settings.AutoCheckUpdatesOnStartup) CheckUpdatesAsync(allowAutoApplyPacks: true);
        }

        public static void PerformDirectoryActionAsync(DirectoryItem directory, bool confirmed = false)
        {
            if (directory == null || !directory.ShouldShowActionButton) return;
            bool overwrite = directory.HasLocalChanges || directory.Status == DirectoryStatus.Latest;
            if (overwrite && !confirmed) return;
            SyncAsync(new List<DirectoryItem> { directory }, overwrite);
        }

        public static void UpdateAllOutdatedAsync()
        {
            if (LastScanResult == null) return;
            DownloadDirectoriesBatchAsync(LastScanResult.AllDirectories.Where(d => d.Status == DirectoryStatus.HasUpdate).ToList());
        }

        public static void DownloadDirectoriesBatchAsync(List<DirectoryItem> directories)
        {
            if (directories == null) return;
            var pending = directories.Where(d => !d.HasLocalChanges &&
                (d.Status == DirectoryStatus.HasUpdate || d.Status == DirectoryStatus.NotDownloaded))
                .GroupBy(d => d.Key).Select(g => g.First()).ToList();
            SyncAsync(pending, false);
        }

        private static async void SyncAsync(List<DirectoryItem> directories, bool forceOverwrite)
        {
            var scanner = Scanner;
            if (!Enabled || scanner == null || IsSyncBusy || directories.Count == 0) return;
            IsBatchSyncing = true;
            var token = _lifetimeCts.Token;
            var failed = new List<string>();
            int completed = 0;
            ScanResult refreshed = null;

            try
            {
                foreach (var d in directories)
                    DownloadProgressDict[d.Key] = new DownloadProgress { IsDownloading = true, Status = "队列中" };

                foreach (var d in directories)
                {
                    token.ThrowIfCancellationRequested();
                    var progress = DownloadProgressDict[d.Key];
                    string path = d.Type == DirectoryType.Localization ? ModLocalizationDirectory : TTTLocalizationDirectory;
                    bool ok = await scanner.SyncDirectoryAsync(d, path, forceOverwrite, (curr, total) =>
                    {
                        progress.CurrentFile = curr;
                        progress.TotalFiles = total;
                    }, token).ConfigureAwait(false);
                    progress.Status = ok ? "完成" : "失败";
                    progress.IsDownloading = false;
                    if (ok) completed++;
                    else failed.Add(d.Name);
                }
                refreshed = await scanner.RefreshLocalAgainstCachedRemoteAsync(
                    ModLocalizationDirectory, TTTLocalizationDirectory, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Logger?.Error($"同步出错: {ex}");
                failed.Add(ex.Message);
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            finally
            {
                EnqueueMainThread(() =>
                {
                    if (token.IsCancellationRequested) return;
                    IsBatchSyncing = false;
                    DownloadProgressDict.Clear();
                    if (refreshed != null) LastScanResult = refreshed;
                    if (completed > 0) Reload();
                    ResumeStartupCheck();
                    LastNoticeMessage = $"已同步 {completed} 个汉化包" +
                        (failed.Count > 0 ? $"，失败 {failed.Count} 项（{string.Join("、", failed)}）" : "");
                    QuickLocalizationUI.InvalidateCache();
                });
            }
        }

        /// <summary>
        /// 后台读取静态文本，主线程查询当前词条，后台合并结果。
        /// </summary>
        public static async void RunModAuditAsync(bool forceRescanDisk = false)
        {
            if (!Enabled) return;
            if (IsAuditing)
            {
                _auditRequested = true;
                return;
            }
            IsAuditing = true;
            var token = _lifetimeCts.Token;
            var scanSnapshot = LastScanResult;

            try
            {
                RuntimeStringTracker.RefreshAssemblyMap();
                var targets = ModLocalizationAuditor.CollectInstalledMods();
                await RuntimeStringTracker.HistoryLoaded.ConfigureAwait(false);
                var prepared = await Task.Run(() => ModLocalizationAuditor.PrepareAuditContext(targets, forceRescanDisk), token).ConfigureAwait(false);

                var tcs = new TaskCompletionSource<Dictionary<string, string>>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var cancellation = token.Register(() => tcs.TrySetCanceled());
                EnqueueMainThread(() =>
                {
                    try
                    {
                        if (token.IsCancellationRequested) return;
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
                    if (token.IsCancellationRequested || _auditRequested) return;
                    LastAudit = audit;
                    QuickLocalizationUI.InvalidateCache();
                });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Logger?.Error($"Mod 汉化状态扫描失败: {ex}");
                EnqueueMainThread(() =>
                {
                    if (!token.IsCancellationRequested) LastNoticeMessage = $"检测失败：{ex.Message}";
                });
            }
            finally
            {
                EnqueueMainThread(() =>
                {
                    if (token.IsCancellationRequested) return;
                    IsAuditing = false;
                    if (!_auditRequested) return;
                    _auditRequested = false;
                    RunModAuditAsync();
                });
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
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
                string feedbackDir = Path.Combine(ModEntry.Path, "Feedback", stamp);
                Directory.CreateDirectory(feedbackDir);
                string reportPath = Path.Combine(feedbackDir, $"report_{stamp}.md");
                File.WriteAllText(reportPath, FeedbackReportBuilder.BuildMarkdownSummary(report, maxSamplesPerMod: 15), Utf8NoBom);

                int exportedMods = 0;
                foreach (var item in report.Mods)
                {
                    if (item.SampleUntranslated == null || item.SampleUntranslated.Count == 0) continue;
                    string safeName = FeedbackReportBuilder.SanitizeFileName(item.Mod.Id);
                    WriteTemplate(feedbackDir, safeName, item.SampleUntranslated);
                    exportedMods++;
                }

                if (report.UnattributedEntries.Count > 0)
                {
                    WriteTemplate(feedbackDir, "Unattributed", report.UnattributedEntries);
                    exportedMods++;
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

        public static void ExportLatestTemplate(InstalledModDescriptor mod)
        {
            try
            {
                RefreshAuditForExport();
                var item = LastAudit.Items.FirstOrDefault(i => i.Mod.Id == mod.Id && i.Mod.Kind == mod.Kind);
                if (item == null || item.SampleUntranslated.Count == 0)
                    LastNoticeMessage = "重新检测后没有待译词条";
                else ExportSingleModTemplate(item);
            }
            catch (Exception ex)
            {
                LastNoticeMessage = $"刷新待译词条失败：{ex.Message}";
                Logger?.Error(LastNoticeMessage);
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
                var name = WriteTemplate(feedbackDir, safeName, item.SampleUntranslated);
                LastNoticeMessage = $"已导出 {name}，共 {item.SampleUntranslated.Count} 条";
            }
            catch (Exception ex)
            {
                LastNoticeMessage = $"导出失败：{ex.Message}";
                Logger?.Error($"导出 Mod 模板失败: {ex}");
            }
        }

        private static string WriteTemplate(string directory, string name, List<CapturedUntranslatedEntry> rows)
        {
            string file = $"{name}_untranslated.json";
            for (int i = 2; File.Exists(Path.Combine(directory, file)); i++)
                file = $"{name}_untranslated_{i}.json";
            using var stream = new FileStream(Path.Combine(directory, file), FileMode.CreateNew);
            using var writer = new StreamWriter(stream, Utf8NoBom);
            writer.Write(FeedbackReportBuilder.BuildMultiLocaleTemplateJson(rows));
            return file;
        }

        private static void RefreshAuditForExport()
        {
            RuntimeStringTracker.RefreshAssemblyMap();
            LastAudit = ModLocalizationAuditor.RunAuditSynchronous(LastScanResult);
            QuickLocalizationUI.InvalidateCache();
        }

        private static FeedbackReportData BuildCurrentFeedbackReportData()
        {
            RefreshAuditForExport();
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
                if (!Enabled || pack?.m_Strings == null || ReferenceEquals(__instance, pack)) return;
                RuntimeStringTracker.RecordPackAdded(pack);
                if (!ReferenceEquals(__instance, _patchedPack)) return;
                foreach (string key in pack.m_Strings.Keys) ReapplyLateWrite(__instance, key);
            }
        }

        [HarmonyPatch(typeof(LocalizationPack), nameof(LocalizationPack.PutString))]
        internal static class LocalizationPackPutStringPatch
        {
            [HarmonyPostfix]
            private static void Postfix(LocalizationPack __instance, string key)
            {
                if (!Enabled) return;
                RuntimeStringTracker.RecordStringPut(key);
                ReapplyLateWrite(__instance, key);
            }
        }

        #endregion
    }
}
