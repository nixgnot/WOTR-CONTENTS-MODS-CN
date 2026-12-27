using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using QuickLocalization.Core;
using UnityEngine;
using UnityModManagerNet;

namespace QuickLocalization.UI
{
    internal enum MainTab
    {
        Packs = 0,
        UntranslatedAudit = 1,
        SettingsAndLogs = 2,
        Translations = 3
    }

    internal enum PackFilterMode
    {
        All = 0,
        InstalledRelated = 1,
        HasUpdate = 2,
        NotDownloaded = 3,
        Latest = 4,
        NotRecorded = 5,
        Modified = 6
    }

    internal enum AuditFilterMode
    {
        NeedsAttention = 0,
        All = 1,
        UntranslatedOnly = 2,
        RepoAvailableOnly = 3,
        FullyLocalizedOnly = 4
    }

    internal sealed class PackRowModel
    {
        public DirectoryItem Item;
        public string DisplayNameRich;
        public string TypeLabel;
        public string StatusRich;
        public string FileCountLabel;
        public string DescRich;
    }

    internal sealed class AuditRowModel
    {
        public ModAuditReportItem Item;
        public string TitleRich;
        public string StatusRich;
        public string StatsLabel;
        public string ExpandButtonLabel;
        public List<string> SamplePreviewLines;
    }

    /// <summary>
    /// 缓存排序/过滤与行级显示字符串，避免 OnGUI 每帧产生分配，并确保全部按钮/标签不裁剪、不折行。
    /// </summary>
    public static class QuickLocalizationUI
    {
        private static MainTab _activeTab = MainTab.Packs;
        private static PackFilterMode _packFilter = PackFilterMode.All;
        private static AuditFilterMode _auditFilter = AuditFilterMode.NeedsAttention;

        private static string _packSearch = string.Empty;
        private static string _auditSearch = string.Empty;
        private static string _textSearch = string.Empty;
        private static readonly List<string> _matches = new List<string>();
        private static int _textCacheVersion = -1;
        private static int _page;
        private static Vector2 _textScroll;
        private static string _customMirrorsText = null;
        private static bool _customMirrorsDirty = false;

        private static Vector2 _packScroll;
        private static Vector2 _auditScroll;
        private static Vector2 _logScroll;

        private static readonly HashSet<string> _expandedMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static int _packCacheVersion = -1;
        private static List<PackRowModel> _cachedPackRows = new List<PackRowModel>();
        private static Dictionary<DirectoryKey, DirectoryItem> _packByKey = new Dictionary<DirectoryKey, DirectoryItem>();
        private static int _countLatest, _countUpdate, _countNotDownloaded, _countNotRecorded, _countModified;
        private static DirectoryItem _pendingOverwrite;
        private static bool _confirmClear;
        private static List<DirectoryItem> _installedMissingPacks = new List<DirectoryItem>();
        private static HashSet<DirectoryKey> _installedRelatedKeys = new HashSet<DirectoryKey>();

        private static int _auditCacheVersion = -1;
        private static List<AuditRowModel> _cachedAuditRows = new List<AuditRowModel>();
        private static List<string> _unattributedPreviews = new List<string>();
        private static int _auditUntranslated, _auditPartial, _auditRepoAvailable, _auditFully, _auditNoText;

        private static int _viewStateVersion = 0;

        // 缓存 UI 样式，避免 UMM DPI 缩放下文字折行或左右被切
        private static GUIStyle _singleLineLabelStyle;
        private static GUIStyle _noWrapButtonStyle;

        public static void InvalidateCache()
        {
            _viewStateVersion++;
        }

        private static void EnsureStyles()
        {
            if (_singleLineLabelStyle == null)
            {
                _singleLineLabelStyle = new GUIStyle(GUI.skin.label)
                {
                    wordWrap = false,
                    clipping = TextClipping.Clip,
                    richText = true
                };
            }

            if (_noWrapButtonStyle == null)
            {
                _noWrapButtonStyle = new GUIStyle(GUI.skin.button)
                {
                    wordWrap = false,
                    richText = true,
                    padding = new RectOffset(10, 10, 4, 4)
                };
            }
        }

        public static void OnGUI(UnityModManager.ModEntry modEntry)
        {
            EnsureStyles();
            var settings = Main.Settings;
            if (!Main.Enabled || settings == null) return;

            // 先确保缓存就绪，保证顶部按钮与分页标题徽标（如检测数量）即时同步不滞后
            EnsurePackCache();
            if (Main.LastAudit != null)
            {
                EnsureAuditCache();
            }

            if (Main.LastSelfUpdate != null && Main.LastSelfUpdate.HasUpdate)
            {
                GUILayout.BeginHorizontal("Box");
                GUILayout.Label(
                    $"<color=#00FF88><b>发现 QuickLocalization 新版本 v{Main.LastSelfUpdate.LatestVersion}</b>（当前 v{Main.LastSelfUpdate.CurrentVersion}），建议使用 ModFinder/UMM 更新或点击右侧前往下载。</color>");
                if (GUILayout.Button("打开发布页", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
                {
                    if (!string.IsNullOrEmpty(Main.LastSelfUpdate.ReleasePageUrl))
                    {
                        Application.OpenURL(Main.LastSelfUpdate.ReleasePageUrl);
                    }
                }
                GUILayout.EndHorizontal();
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label(
                $"<color=#00FFFF>QuickLocalization v{modEntry.Info.Version}</color>  " +
                $"| 已加载文件: <b>{Main.SuccessLoadCount}/{Main.AllTextCount}</b>  " +
                $"| 覆盖词条: <b>{Main.LoadedTextsByKey.Count}</b>" +
                (Main.SkippedMissingModCount > 0 ? $"  | 跳过未安装Mod的TTT包: {Main.SkippedMissingModCount}" : string.Empty),
                _singleLineLabelStyle,
                GUILayout.ExpandWidth(false));
            GUILayout.FlexibleSpace();

            bool prevRecord = settings.RecordUntranslatedFeedback;
            string recordLabel = prevRecord
                ? $"<color=#FFCC00>● 正在记录未汉化文本 ({RuntimeStringTracker.CapturedCount})</color>"
                : $"记录未汉化文本(反馈) ({RuntimeStringTracker.CapturedCount})";
            bool nextRecord = GUILayout.Toggle(prevRecord, recordLabel, _noWrapButtonStyle, GUILayout.ExpandWidth(false));
            if (nextRecord != prevRecord)
            {
                ToggleFeedbackRecording(modEntry, nextRecord);
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUI.enabled = !Main.IsSyncBusy;
            if (GUILayout.Button("重载汉化文本", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
            {
                Main.Reload(forceReparseFromDisk: true);
                Main.LastNoticeMessage = $"已重载 {Main.LoadedTextsByKey.Count} 条，跳过空白 {Main.SkippedBlankCount} 条，错误 {Main.Exceptions.Count} 个";
            }

            GUI.enabled = !Main.IsSyncBusy;
            if (GUILayout.Button(Main.IsCheckingUpdates ? "检查中..." : "检查更新", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
            {
                Main.CheckUpdatesAsync();
            }
            GUI.enabled = true;

            if (_countUpdate > 0)
            {
                var oldColor = GUI.backgroundColor;
                GUI.backgroundColor = Color.yellow;
                GUI.enabled = !Main.IsSyncBusy;
                if (GUILayout.Button(Main.IsBatchSyncing ? "批量更新中..." : $"一键更新全部 ({_countUpdate})", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
                {
                    Main.UpdateAllOutdatedAsync();
                }
                GUI.enabled = true;
                GUI.backgroundColor = oldColor;
            }

            if (Main.LastAudit == null)
            {
                GUI.enabled = !Main.IsAuditing;
                if (GUILayout.Button(Main.IsAuditing ? "检测中..." : "检测已装Mod汉化", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
                {
                    Main.RunModAuditAsync(forceRescanDisk: false);
                }
                GUI.enabled = true;
            }
            else if (_installedMissingPacks.Count > 0)
            {
                var oldColor = GUI.backgroundColor;
                GUI.backgroundColor = Color.green;
                GUI.enabled = !Main.IsSyncBusy;
                if (GUILayout.Button($"一键补全已装Mod汉化 ({_installedMissingPacks.Count})", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
                {
                    Main.DownloadDirectoriesBatchAsync(_installedMissingPacks);
                }
                GUI.enabled = true;
                GUI.backgroundColor = oldColor;
            }

            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(Main.LastNoticeMessage))
                GUILayout.Label($"<color=#CCCCCC>{Main.LastNoticeMessage}</color>");

            if (_pendingOverwrite != null)
            {
                if (Main.IsSyncBusy || !_packByKey.TryGetValue(_pendingOverwrite.Key, out var item) || item != _pendingOverwrite)
                    _pendingOverwrite = null;
                else
                {
                    GUILayout.BeginHorizontal("Box");
                    GUILayout.Label($"<color=#FFCC66>将覆盖 {item.Name} 的同名仓库文件。清单外自制文件会保留。</color>");
                    if (GUILayout.Button("确认覆盖", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
                    {
                        _pendingOverwrite = null;
                        Main.PerformDirectoryActionAsync(item, confirmed: true);
                    }
                    if (GUILayout.Button("取消", _noWrapButtonStyle, GUILayout.ExpandWidth(false))) _pendingOverwrite = null;
                    GUILayout.EndHorizontal();
                }
            }

            GUILayout.Space(4f);

            GUILayout.BeginHorizontal();
            DrawTabButton(MainTab.Packs, "汉化包管理");
            DrawTabButton(MainTab.Translations, "生效译文");
            string auditTabTitle;
            if (Main.LastAudit != null)
            {
                auditTabTitle = $"未汉化Mod检测与反馈 ({_auditUntranslated + _auditPartial + _auditRepoAvailable})";
            }
            else if (RuntimeStringTracker.CapturedCount > 0)
            {
                auditTabTitle = $"未汉化Mod检测与反馈 (已捕获 {RuntimeStringTracker.CapturedCount})";
            }
            else
            {
                auditTabTitle = "未汉化Mod检测与反馈";
            }
            DrawTabButton(MainTab.UntranslatedAudit, auditTabTitle);

            int logIssues = Main.Exceptions.Count + Main.Warnings.Count;
            DrawTabButton(MainTab.SettingsAndLogs,
                logIssues > 0 ? $"设置与日志 ({logIssues})" : "设置与日志");
            GUILayout.EndHorizontal();

            GUILayout.Box(string.Empty, GUILayout.ExpandWidth(true), GUILayout.Height(1f));

            switch (_activeTab)
            {
                case MainTab.Packs:
                    DrawPacksTab();
                    break;
                case MainTab.Translations:
                    DrawTranslations();
                    break;
                case MainTab.UntranslatedAudit:
                    DrawAuditTab(modEntry);
                    break;
                case MainTab.SettingsAndLogs:
                    DrawSettingsAndLogsTab(modEntry);
                    break;
            }
        }

        private static void ToggleFeedbackRecording(UnityModManager.ModEntry modEntry, bool enabled)
        {
            Main.Settings.RecordUntranslatedFeedback = enabled;
            RuntimeStringTracker.SetRecordingEnabled(enabled);
            Main.SyncGetTextPatch(Main.Enabled && enabled);
            if (enabled) Main.ReloadUmm();
            Main.Settings.SaveSafe(modEntry);
            Main.LastNoticeMessage = enabled ? "已开启未汉化文本实时记录" : "已关闭实时记录";
            InvalidateCache();
        }

        private static void DrawTabButton(MainTab tab, string title)
        {
            bool selected = _activeTab == tab;
            var prev = GUI.backgroundColor;
            if (selected)
            {
                GUI.backgroundColor = new Color(0.35f, 0.7f, 1f);
            }
            if (GUILayout.Button(selected ? $"<b>{title}</b>" : title, _noWrapButtonStyle, GUILayout.Height(24f)))
            {
                _activeTab = tab;
                _pendingOverwrite = null;
                _confirmClear = false;
                if (tab == MainTab.UntranslatedAudit && Main.LastAudit == null && !Main.IsAuditing)
                {
                    Main.RunModAuditAsync(forceRescanDisk: false);
                }
            }
            GUI.backgroundColor = prev;
        }

        private static void OpenFolder(string directory)
        {
            try
            {
                Directory.CreateDirectory(directory);
                Process.Start(new ProcessStartInfo { FileName = directory, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Main.LastNoticeMessage = $"打开目录失败：{ex.Message}";
            }
        }

        private static void DrawTranslations()
        {
            const int pageSize = 20;
            GUILayout.BeginHorizontal();
            GUILayout.Label("搜索键、译文或来源文件", GUILayout.ExpandWidth(false));
            string search = GUILayout.TextField(_textSearch);
            if (GUILayout.Button("打开自制译文目录", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
                OpenFolder(Main.CustomLocalizationDirectory);
            GUILayout.EndHorizontal();
            GUILayout.Label("将填好 zhCN 的标准数组模板放入 Custom 后重载。自制译文最后生效，空白项保留已有文本。");

            if (search != _textSearch || _textCacheVersion != _viewStateVersion)
            {
                _textSearch = search;
                _textCacheVersion = _viewStateVersion;
                _matches.Clear();
                foreach (var pair in Main.LoadedTextsByKey)
                {
                    if (pair.Key.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        pair.Value.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        Main.LoadedSourcesByKey[pair.Key].IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)
                        _matches.Add(pair.Key);
                }
                _page = 0;
                _textScroll = Vector2.zero;
            }

            int pages = Math.Max(1, (_matches.Count + pageSize - 1) / pageSize);
            GUILayout.BeginHorizontal();
            GUILayout.Label($"共 {_matches.Count} 条  ·  第 {_page + 1}/{pages} 页");
            int oldPage = _page;
            GUI.enabled = _page > 0;
            if (GUILayout.Button("上一页", GUILayout.ExpandWidth(false))) _page--;
            GUI.enabled = _page + 1 < pages;
            if (GUILayout.Button("下一页", GUILayout.ExpandWidth(false))) _page++;
            GUI.enabled = true;
            if (oldPage != _page) _textScroll = Vector2.zero;
            GUILayout.EndHorizontal();

            _textScroll = GUILayout.BeginScrollView(_textScroll, GUILayout.Height(360f));
            for (int i = _page * pageSize; i < Math.Min(_matches.Count, (_page + 1) * pageSize); i++)
            {
                string key = _matches[i];
                string text = Main.LoadedTextsByKey[key];
                GUILayout.BeginVertical("Box");
                GUILayout.BeginHorizontal();
                GUILayout.Label(key);
                if (GUILayout.Button("复制键", GUILayout.ExpandWidth(false))) GUIUtility.systemCopyBuffer = key;
                if (GUILayout.Button("复制译文", GUILayout.ExpandWidth(false))) GUIUtility.systemCopyBuffer = text;
                GUILayout.EndHorizontal();
                GUILayout.Label(text);
                GUILayout.Label(Main.LoadedSourcesByKey[key]);
                GUILayout.EndVertical();
            }
            GUILayout.EndScrollView();
        }

        private static void DrawPacksTab()
        {
            var scan = Main.LastScanResult;
            if (scan == null)
            {
                GUILayout.Label("<color=#FFFF00>正在扫描本地目录...</color>");
                return;
            }

            if (!scan.RemoteInfoAvailable && !string.IsNullOrEmpty(scan.RemoteInfoError))
            {
                GUILayout.Label($"<color=#FF6666>无法获取远程更新信息: {scan.RemoteInfoError}</color>");
            }
            else if (scan.RemoteInfoAvailable && !string.IsNullOrEmpty(scan.ActiveBaseUrl))
            {
                GUILayout.Label($"<color=#88FF88>远程镜像可用: {scan.ActiveBaseUrl}</color>");
            }

            else if (!scan.RemoteInfoAvailable)
                GUILayout.Label("本地模式。点击「检查更新」可获取可下载的汉化包。");
            if (_countModified > 0)
                GUILayout.Label("<color=#FFCC66>本地修改或来源未知的文件不会自动覆盖。手动确认覆盖后，原件以 .bak 备份在同目录。</color>");

            GUILayout.BeginHorizontal();
            GUILayout.Label("搜索:", _singleLineLabelStyle, GUILayout.ExpandWidth(false));
            string nextSearch = GUILayout.TextField(_packSearch ?? string.Empty, GUILayout.Width(190f));
            if (!string.Equals(nextSearch, _packSearch, StringComparison.Ordinal))
            {
                _packSearch = nextSearch;
                InvalidateCache();
            }

            DrawPackFilterButton(PackFilterMode.All, $"全部 ({scan.AllDirectories.Count})");
            DrawPackFilterButton(PackFilterMode.InstalledRelated, $"已装Mod相关 ({_installedRelatedKeys.Count})");
            DrawPackFilterButton(PackFilterMode.HasUpdate, $"有更新 ({_countUpdate})");
            DrawPackFilterButton(PackFilterMode.NotDownloaded, $"未下载 ({_countNotDownloaded})");
            if (_countModified > 0) DrawPackFilterButton(PackFilterMode.Modified, $"本地修改 ({_countModified})");
            DrawPackFilterButton(PackFilterMode.Latest, $"最新 ({_countLatest})");
            DrawPackFilterButton(PackFilterMode.NotRecorded, $"未记录 ({_countNotRecorded})");
            GUILayout.EndHorizontal();

            EnsurePackCache();

            GUILayout.BeginVertical("Box");
            GUILayout.BeginHorizontal();
            GUILayout.Label("<color=#00FF00>目录名称</color>", _singleLineLabelStyle, GUILayout.Width(225f));
            GUILayout.Label("<color=#00FF00>类型</color>", _singleLineLabelStyle, GUILayout.Width(50f));
            GUILayout.Label("<color=#00FF00>状态</color>", _singleLineLabelStyle, GUILayout.Width(65f));
            GUILayout.Label("<color=#00FF00>本地/远程</color>", _singleLineLabelStyle, GUILayout.Width(80f));
            GUILayout.Label("<color=#00FF00>操作</color>", _singleLineLabelStyle, GUILayout.Width(85f));
            GUILayout.Label("<color=#00FF00>简介</color>", _singleLineLabelStyle);
            GUILayout.EndHorizontal();
            GUILayout.Box(string.Empty, GUILayout.ExpandWidth(true), GUILayout.Height(1f));

            _packScroll = GUILayout.BeginScrollView(_packScroll, GUILayout.Height(420f));
            foreach (var row in _cachedPackRows)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(row.DisplayNameRich, _singleLineLabelStyle, GUILayout.Width(225f));
                GUILayout.Label(row.TypeLabel, _singleLineLabelStyle, GUILayout.Width(50f));
                GUILayout.Label(row.StatusRich, _singleLineLabelStyle, GUILayout.Width(65f));
                GUILayout.Label(row.FileCountLabel, _singleLineLabelStyle, GUILayout.Width(80f));

                DrawPackActionControl(row.Item, 85f);

                GUILayout.Label(row.DescRich, _singleLineLabelStyle);
                GUILayout.EndHorizontal();
            }
            GUILayout.EndScrollView();
            GUILayout.EndVertical();
        }

        private static void DrawPackActionControl(DirectoryItem dir, float width)
        {
            if (Main.DownloadProgressDict.TryGetValue(dir.Key, out var progress))
            {
                var orig = GUI.backgroundColor;
                if (progress.IsDownloading)
                {
                    GUI.backgroundColor = Color.cyan;
                    string txt = progress.TotalFiles > 0 ? $"{progress.CurrentFile}/{progress.TotalFiles}" : "准备中";
                    GUILayout.Label(txt, _noWrapButtonStyle, GUILayout.Width(width));
                }
                else
                {
                    GUI.backgroundColor = progress.Status == "完成" ? Color.green : Color.red;
                    GUILayout.Label(progress.Status, _noWrapButtonStyle, GUILayout.Width(width));
                }
                GUI.backgroundColor = orig;
                return;
            }

            if (!dir.ShouldShowActionButton)
            {
                GUILayout.Space(width);
                return;
            }

            var prev = GUI.backgroundColor;
            GUI.backgroundColor = dir.Status switch
            {
                DirectoryStatus.Latest => Color.gray,
                DirectoryStatus.HasUpdate => Color.yellow,
                DirectoryStatus.NotDownloaded => Color.green,
                _ => Color.white
            };
            GUI.enabled = !Main.IsSyncBusy;
            if (GUILayout.Button(dir.GetActionText(), _noWrapButtonStyle, GUILayout.Width(width)))
            {
                if (dir.HasLocalChanges || dir.Status == DirectoryStatus.Latest) _pendingOverwrite = dir;
                else Main.PerformDirectoryActionAsync(dir);
            }
            GUI.enabled = true;
            GUI.backgroundColor = prev;
        }

        private static void DrawPackFilterButton(PackFilterMode mode, string label)
        {
            bool active = _packFilter == mode;
            var prev = GUI.backgroundColor;
            if (active) GUI.backgroundColor = new Color(0.4f, 0.75f, 1f);
            if (GUILayout.Button(label, _noWrapButtonStyle))
            {
                _packFilter = mode;
                InvalidateCache();
            }
            GUI.backgroundColor = prev;
        }

        private static void DrawAuditTab(UnityModManager.ModEntry modEntry)
        {
            var settings = Main.Settings;

            GUILayout.BeginVertical("Box");
            GUILayout.BeginHorizontal();
            bool prevRecord = settings.RecordUntranslatedFeedback;
            bool nextRecord = GUILayout.Toggle(
                prevRecord,
                "开启运行时未汉化文本记录（仅在简体中文下生效，关闭后停止监听文本读取）");
            if (nextRecord != prevRecord)
            {
                ToggleFeedbackRecording(modEntry, nextRecord);
            }
            GUILayout.FlexibleSpace();
            GUILayout.Label($"已捕获未译词条: <b>{RuntimeStringTracker.CapturedCount}</b>", _singleLineLabelStyle, GUILayout.ExpandWidth(false));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUI.enabled = !Main.IsAuditing;
            if (GUILayout.Button(Main.IsAuditing ? "扫描中..." : "重新检测已装Mod", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
            {
                Main.RunModAuditAsync(forceRescanDisk: true);
            }
            GUI.enabled = !Main.IsAuditing && Main.LastAudit != null;

            if (GUILayout.Button("复制反馈摘要(Markdown)", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
            {
                Main.CopyFeedbackMarkdown();
            }
            if (GUILayout.Button("导出反馈包(MD+JSON模板)", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
            {
                Main.ExportFeedbackPackage();
            }
            GUI.enabled = true;
            if (GUILayout.Button("打开Feedback目录", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
            {
                OpenFolder(Path.Combine(modEntry.Path, "Feedback"));
            }
            if (GUILayout.Button(_confirmClear ? "确认清空记录" : "清空捕获记录", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
            {
                if (_confirmClear)
                {
                    RuntimeStringTracker.ClearCaptures();
                    Main.RunModAuditAsync();
                }
                _confirmClear = !_confirmClear;
            }
            if (_confirmClear && GUILayout.Button("取消", _noWrapButtonStyle, GUILayout.ExpandWidth(false))) _confirmClear = false;
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            if (!RuntimeStringTracker.IsZhCnLocale)
                GUILayout.Label("当前语言不是简体中文。检测仅参考语言文件，切换至简体中文后可核对实际显示。");
            if (Main.LastAudit == null)
            {
                GUILayout.Label(Main.IsAuditing
                    ? "<color=#FFFF00>正在后台扫描已安装 Mod 的语言文件...</color>"
                    : "<color=#FFFF00>尚未执行 Mod 汉化检测，点击上方「重新检测已装Mod」开始扫描。</color>");
                return;
            }

            EnsureAuditCache();

            GUILayout.BeginHorizontal();
            GUILayout.Label("搜索:", _singleLineLabelStyle, GUILayout.ExpandWidth(false));
            string nextSearch = GUILayout.TextField(_auditSearch ?? string.Empty, GUILayout.Width(170f));
            if (!string.Equals(nextSearch, _auditSearch, StringComparison.Ordinal))
            {
                _auditSearch = nextSearch;
                InvalidateCache();
            }

            DrawAuditFilterButton(AuditFilterMode.NeedsAttention,
                $"需关注 ({_auditUntranslated + _auditPartial + _auditRepoAvailable})");
            DrawAuditFilterButton(AuditFilterMode.UntranslatedOnly, $"未汉化 ({_auditUntranslated})");
            DrawAuditFilterButton(AuditFilterMode.RepoAvailableOnly, $"仓库已有汉化 ({_auditRepoAvailable})");
            DrawAuditFilterButton(AuditFilterMode.FullyLocalizedOnly, $"已汉化 ({_auditFully})");
            DrawAuditFilterButton(AuditFilterMode.All, $"全部 ({Main.LastAudit.Items.Count})");

            bool prevShowNoText = settings.ShowNoTextModsInAudit;
            bool nextShowNoText = GUILayout.Toggle(prevShowNoText, $"显示无文本 Mod ({_auditNoText})");
            if (nextShowNoText != prevShowNoText)
            {
                settings.ShowNoTextModsInAudit = nextShowNoText;
                settings.SaveSafe(modEntry);
                InvalidateCache();
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginVertical("Box");
            _auditScroll = GUILayout.BeginScrollView(_auditScroll, GUILayout.Height(390f));
            foreach (var row in _cachedAuditRows)
            {
                DrawAuditItemRow(row);
            }

            if (_unattributedPreviews.Count > 0)
            {
                GUILayout.Space(8f);
                GUILayout.Label(
                    $"<color=#FFCC66>未归属来源的运行时英文词条: {Main.LastAudit.UnattributedCaptured.Count} 条（会在导出报告中一并列出）</color>");
                foreach (var preview in _unattributedPreviews)
                {
                    GUILayout.Label(preview);
                }
            }

            GUILayout.EndScrollView();
            GUILayout.EndVertical();
        }

        private static void DrawAuditItemRow(AuditRowModel row)
        {
            var item = row.Item;
            var mod = item.Mod;

            GUILayout.BeginVertical("Box");
            GUILayout.BeginHorizontal();

            GUILayout.Label(row.TitleRich, _singleLineLabelStyle, GUILayout.Width(320f));
            GUILayout.Label(row.StatusRich, _singleLineLabelStyle, GUILayout.Width(130f));
            GUILayout.Label(row.StatsLabel, _singleLineLabelStyle, GUILayout.Width(240f));

            GUILayout.FlexibleSpace();

            if (item.MatchedRepoType.HasValue && !string.IsNullOrEmpty(item.MatchedRepoTarget))
            {
                var key = new DirectoryKey(item.MatchedRepoType.Value, item.MatchedRepoTarget);
                if (_packByKey.TryGetValue(key, out var packItem) && packItem.ShouldShowActionButton)
                {
                    DrawPackActionControl(packItem, 85f);
                }
            }

            if (row.SamplePreviewLines.Count > 0)
            {
                bool expanded = _expandedMods.Contains(mod.Id);
                if (GUILayout.Button(expanded ? "收起" : row.ExpandButtonLabel, _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
                {
                    if (expanded) _expandedMods.Remove(mod.Id);
                    else _expandedMods.Add(mod.Id);
                }
            }

            GUILayout.EndHorizontal();

            if (_expandedMods.Contains(mod.Id) && row.SamplePreviewLines.Count > 0)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Space(16f);
                GUILayout.BeginVertical();
                foreach (var line in row.SamplePreviewLines)
                {
                    GUILayout.Label(line);
                }
                GUI.enabled = !Main.IsAuditing;
                if (GUILayout.Button("导出此 Mod 的全部待译词条", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
                {
                    Main.ExportLatestTemplate(mod);
                }
                GUI.enabled = true;
                GUILayout.EndVertical();
                GUILayout.EndHorizontal();
            }

            GUILayout.EndVertical();
        }

        private static void DrawAuditFilterButton(AuditFilterMode mode, string label)
        {
            bool active = _auditFilter == mode;
            var prev = GUI.backgroundColor;
            if (active) GUI.backgroundColor = new Color(0.4f, 0.75f, 1f);
            if (GUILayout.Button(label, _noWrapButtonStyle))
            {
                _auditFilter = mode;
                InvalidateCache();
            }
            GUI.backgroundColor = prev;
        }

        private static void DrawSettingsAndLogsTab(UnityModManager.ModEntry modEntry)
        {
            var settings = Main.Settings;

            GUILayout.BeginVertical("Box");
            GUILayout.Label("<b>更新与启动设置（保存在 Settings.xml，更新 Mod 不丢失）</b>");

            bool changed = false;
            bool v1 = GUILayout.Toggle(settings.AutoCheckUpdatesOnStartup, "启动时自动检查汉化包更新（仅提示并可一键更新）");
            if (v1 != settings.AutoCheckUpdatesOnStartup) { settings.AutoCheckUpdatesOnStartup = v1; changed = true; }

            bool v2 = GUILayout.Toggle(settings.AutoUpdatePacksOnStartup, "启动检查发现更新时，自动静默下载已下载的汉化包并重载");
            if (v2 != settings.AutoUpdatePacksOnStartup) { settings.AutoUpdatePacksOnStartup = v2; changed = true; }

            bool v3 = GUILayout.Toggle(settings.CheckSelfUpdateOnStartup, "启动时自动检查 QuickLocalization 本体新版本");
            if (v3 != settings.CheckSelfUpdateOnStartup) { settings.CheckSelfUpdateOnStartup = v3; changed = true; }

            bool v4 = GUILayout.Toggle(settings.WarnMissingTttTargetMod, "将“未安装原Mod的TTT汉化文件”记为黄色警告（默认静默跳过）");
            if (v4 != settings.WarnMissingTttTargetMod) { settings.WarnMissingTttTargetMod = v4; changed = true; }

            GUILayout.BeginHorizontal();
            GUILayout.Label($"HTTP 单次请求超时: <b>{settings.HttpTimeoutSeconds} 秒</b>", _singleLineLabelStyle, GUILayout.ExpandWidth(false));
            GUILayout.Space(8f);
            if (GUILayout.Button(" -2s ", _noWrapButtonStyle, GUILayout.ExpandWidth(false)) && settings.HttpTimeoutSeconds > 5)
            {
                settings.HttpTimeoutSeconds = Math.Max(5, settings.HttpTimeoutSeconds - 2);
                _customMirrorsDirty = true;
                changed = true;
            }
            if (GUILayout.Button(" +2s ", _noWrapButtonStyle, GUILayout.ExpandWidth(false)) && settings.HttpTimeoutSeconds < 60)
            {
                settings.HttpTimeoutSeconds = Math.Min(60, settings.HttpTimeoutSeconds + 2);
                _customMirrorsDirty = true;
                changed = true;
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            if (changed)
            {
                settings.SaveSafe(modEntry);
            }

            GUILayout.Space(6f);
            GUILayout.Label("自定义优先镜像源（每行一个 URL，优先于 config.json 尝试；修改后点保存并应用）：");
            if (_customMirrorsText == null)
            {
                _customMirrorsText = string.Join("\n", settings.CustomBaseUrls ?? new List<string>());
            }
            string nextMirrors = GUILayout.TextArea(_customMirrorsText, GUILayout.Height(55f));
            if (!string.Equals(nextMirrors, _customMirrorsText, StringComparison.Ordinal))
            {
                _customMirrorsText = nextMirrors;
                _customMirrorsDirty = true;
            }
            if (_customMirrorsDirty && !Main.IsSyncBusy && GUILayout.Button("应用镜像与超时设置", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
            {
                settings.CustomBaseUrls = (_customMirrorsText ?? string.Empty)
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim())
                    .Where(s => !string.IsNullOrEmpty(s))
                    .ToList();
                settings.SaveSafe(modEntry);
                _customMirrorsDirty = false;
                Main.RebuildScanner();
            }
            GUILayout.EndVertical();

            if (Main.Exceptions.Count > 0 || Main.Warnings.Count > 0)
            {
                GUILayout.BeginHorizontal();
                Main.Editable = GUILayout.Toggle(Main.Editable, "日志文本可复制编辑");
                GUILayout.FlexibleSpace();
                if (Main.Exceptions.Count > 0 && GUILayout.Button("清空错误", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
                {
                    Main.Exceptions.Clear();
                }
                if (Main.Warnings.Count > 0 && GUILayout.Button("清空警告", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
                {
                    Main.Warnings.Clear();
                }
                GUILayout.EndHorizontal();

                _logScroll = GUILayout.BeginScrollView(_logScroll, GUILayout.Height(220f));
                foreach (var ex in Main.Exceptions)
                {
                    GUILayout.BeginHorizontal("Box");
                    MessageLabel($"<color=#FF6666>{ex.Message}\n{ex.InnerException?.Message}</color>");
                    if (GUILayout.Button("复制", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
                    {
                        GUIUtility.systemCopyBuffer = $"{ex.Message}\n{ex.InnerException}";
                    }
                    GUILayout.EndHorizontal();
                }
                foreach (var w in Main.Warnings)
                {
                    GUILayout.BeginHorizontal("Box");
                    MessageLabel($"<color=#FFFF66>{w.FileName}: {w.Warning}</color>");
                    if (GUILayout.Button("复制", _noWrapButtonStyle, GUILayout.ExpandWidth(false)))
                    {
                        GUIUtility.systemCopyBuffer = $"{w.FileName}\n{w.Warning}";
                    }
                    GUILayout.EndHorizontal();
                }
                GUILayout.EndScrollView();
            }
            else
            {
                GUILayout.Label("<color=#88FF88>当前无错误或警告。</color>");
            }
        }

        private static void MessageLabel(string message)
        {
            if (!Main.Editable)
            {
                GUILayout.Label(message);
            }
            else
            {
                GUILayout.TextArea(message, GUI.skin.label);
            }
        }

        private static void EnsurePackCache()
        {
            if (_packCacheVersion == _viewStateVersion) return;
            _packCacheVersion = _viewStateVersion;

            var all = Main.LastScanResult?.AllDirectories ?? new List<DirectoryItem>();
            _packByKey = new Dictionary<DirectoryKey, DirectoryItem>(all.Count);

            _countLatest = 0;
            _countUpdate = 0;
            _countModified = 0;
            _countNotDownloaded = 0;
            _countNotRecorded = 0;
            foreach (var d in all)
            {
                _packByKey[d.Key] = d;
                if (d.HasLocalChanges) { _countModified++; continue; }
                switch (d.Status)
                {
                    case DirectoryStatus.Latest: _countLatest++; break;
                    case DirectoryStatus.HasUpdate: _countUpdate++; break;
                    case DirectoryStatus.NotDownloaded: _countNotDownloaded++; break;
                    case DirectoryStatus.NotRecorded: _countNotRecorded++; break;
                }
            }

            _installedRelatedKeys.Clear();
            _installedMissingPacks.Clear();
            if (Main.LastAudit?.Items != null)
            {
                foreach (var m in Main.LastAudit.Items)
                {
                    if (!m.MatchedRepoType.HasValue || string.IsNullOrEmpty(m.MatchedRepoTarget)) continue;
                    var key = new DirectoryKey(m.MatchedRepoType.Value, m.MatchedRepoTarget);
                    if (!_installedRelatedKeys.Add(key)) continue;
                    if (_packByKey.TryGetValue(key, out var item) && item.Status == DirectoryStatus.NotDownloaded)
                    {
                        _installedMissingPacks.Add(item);
                    }
                }
            }

            IEnumerable<DirectoryItem> query = all;
            if (!string.IsNullOrWhiteSpace(_packSearch))
            {
                string kw = _packSearch.Trim();
                query = query.Where(d =>
                    d.Name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (!string.IsNullOrEmpty(d.Description) && d.Description.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0));
            }

            query = _packFilter switch
            {
                PackFilterMode.InstalledRelated => query.Where(d => _installedRelatedKeys.Contains(d.Key)),
                PackFilterMode.HasUpdate => query.Where(d => d.Status == DirectoryStatus.HasUpdate && !d.HasLocalChanges),
                PackFilterMode.Modified => query.Where(d => d.HasLocalChanges),
                PackFilterMode.NotDownloaded => query.Where(d => d.Status == DirectoryStatus.NotDownloaded),
                PackFilterMode.Latest => query.Where(d => d.Status == DirectoryStatus.Latest),
                PackFilterMode.NotRecorded => query.Where(d => d.Status == DirectoryStatus.NotRecorded),
                _ => query
            };

            _cachedPackRows = query
                .OrderBy(d => d.Status == DirectoryStatus.HasUpdate ? 0 : d.Status == DirectoryStatus.NotDownloaded ? 1 : 2)
                .ThenBy(d => d.Type)
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .Select(d =>
                {
                    string color = GetStatusColorHex(d.Status);
                    string shortName = d.Name.Length > 23 ? d.Name.Substring(0, 20) + "..." : d.Name;
                    string desc = d.Description ?? string.Empty;
                    if (desc.Length > 72) desc = desc.Substring(0, 69) + "...";

                    return new PackRowModel
                    {
                        Item = d,
                        DisplayNameRich = $"<color={color}>{shortName}</color>",
                        TypeLabel = d.Type == DirectoryType.Localization ? "常规" : "TTT",
                        StatusRich = $"<color={color}>{d.GetStatusText()}</color>",
                        FileCountLabel = $"{d.LocalFiles.Count}/{d.RemoteFiles.Count}",
                        DescRich = $"<color=#CCCCCC>{desc}</color>"
                    };
                })
                .ToList();
        }

        private static void EnsureAuditCache()
        {
            if (_auditCacheVersion == _viewStateVersion) return;
            _auditCacheVersion = _viewStateVersion;

            var items = Main.LastAudit?.Items ?? new List<ModAuditReportItem>();
            _auditUntranslated = 0;
            _auditPartial = 0;
            _auditRepoAvailable = 0;
            _auditFully = 0;
            _auditNoText = 0;

            foreach (var item in items)
            {
                switch (item.Status)
                {
                    case ModLocalizationStatus.Untranslated: _auditUntranslated++; break;
                    case ModLocalizationStatus.PartiallyLocalized: _auditPartial++; break;
                    case ModLocalizationStatus.RepoPackAvailable: _auditRepoAvailable++; break;
                    case ModLocalizationStatus.FullyLocalized: _auditFully++; break;
                    case ModLocalizationStatus.NoGameText: _auditNoText++; break;
                }
            }

            IEnumerable<ModAuditReportItem> query = items;
            if (!Main.Settings.ShowNoTextModsInAudit)
            {
                query = query.Where(m => m.Status != ModLocalizationStatus.NoGameText);
            }

            if (!string.IsNullOrWhiteSpace(_auditSearch))
            {
                string kw = _auditSearch.Trim();
                query = query.Where(m =>
                    m.Mod.Id.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    m.Mod.DisplayName.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            query = _auditFilter switch
            {
                AuditFilterMode.NeedsAttention => query.Where(m =>
                    m.Status == ModLocalizationStatus.Untranslated ||
                    m.Status == ModLocalizationStatus.PartiallyLocalized ||
                    m.Status == ModLocalizationStatus.RepoPackAvailable),
                AuditFilterMode.UntranslatedOnly => query.Where(m => m.Status == ModLocalizationStatus.Untranslated),
                AuditFilterMode.RepoAvailableOnly => query.Where(m => m.Status == ModLocalizationStatus.RepoPackAvailable),
                AuditFilterMode.FullyLocalizedOnly => query.Where(m => m.Status == ModLocalizationStatus.FullyLocalized),
                _ => query
            };

            _cachedAuditRows = query
                .OrderBy(m => m.Status == ModLocalizationStatus.Untranslated ? 0 :
                             m.Status == ModLocalizationStatus.RepoPackAvailable ? 1 :
                             m.Status == ModLocalizationStatus.PartiallyLocalized ? 2 :
                             m.Status == ModLocalizationStatus.FullyLocalized ? 3 : 4)
                .ThenByDescending(m => m.UntranslatedEntries + m.RuntimeCapturedCount)
                .ThenBy(m => m.Mod.DisplayName, StringComparer.OrdinalIgnoreCase)
                .Select(m =>
                {
                    var mod = m.Mod;
                    string title = string.Equals(mod.DisplayName, mod.Id, StringComparison.OrdinalIgnoreCase)
                        ? mod.Id
                        : $"{mod.DisplayName} ({mod.Id})";
                    if (title.Length > 34) title = title.Substring(0, 31) + "...";

                    string statusColor = m.Status switch
                    {
                        ModLocalizationStatus.FullyLocalized => "#00FF88",
                        ModLocalizationStatus.PartiallyLocalized => "#FFFF00",
                        ModLocalizationStatus.RepoPackAvailable => "#66CCFF",
                        ModLocalizationStatus.Untranslated => "#FF6666",
                        _ => "#999999"
                    };
                    string statusLabel = m.Status switch
                    {
                        ModLocalizationStatus.FullyLocalized => "已汉化",
                        ModLocalizationStatus.PartiallyLocalized => "部分未汉化",
                        ModLocalizationStatus.RepoPackAvailable => "仓库有汉化未下载",
                        ModLocalizationStatus.Untranslated => "未汉化",
                        _ => "未检测到文本"
                    };
                    string stats = m.TotalEntries > 0
                        ? $"已译 {m.TranslatedEntries}/{m.TotalEntries} (未译 {m.UntranslatedEntries})"
                        : "静态无词条";
                    if (m.RuntimeCapturedCount > 0)
                    {
                        stats += $" | 捕获 {m.RuntimeCapturedCount}";
                    }

                    var previews = new List<string>();
                    if (m.SampleUntranslated != null)
                    {
                        foreach (var s in m.SampleUntranslated.Take(10))
                        {
                            string p = (s.SourceText ?? string.Empty).Replace("\r\n", " ").Replace("\n", " ");
                            if (p.Length > 110) p = p.Substring(0, 107) + "...";
                            previews.Add($"<color=#AAAAAA>• {s.Key}:</color> {p}");
                        }
                    }

                    return new AuditRowModel
                    {
                        Item = m,
                        TitleRich = $"<b>{title}</b> <color=#AAAAAA>[{mod.Kind} v{mod.Version}]</color>",
                        StatusRich = $"<color={statusColor}>{statusLabel}</color>",
                        StatsLabel = stats,
                        ExpandButtonLabel = $"预览 {previews.Count} 条",
                        SamplePreviewLines = previews
                    };
                })
                .ToList();

            _unattributedPreviews = (Main.LastAudit?.UnattributedCaptured ?? Enumerable.Empty<CapturedUntranslatedEntry>())
                .Take(8)
                .Select(u =>
                {
                    string preview = (u.SourceText ?? string.Empty).Replace("\n", " ");
                    if (preview.Length > 90) preview = preview.Substring(0, 87) + "...";
                    return $"  <color=#AAAAAA>[{u.Key}]</color> {preview}";
                })
                .ToList();
        }

        private static string GetStatusColorHex(DirectoryStatus status)
        {
            return status switch
            {
                DirectoryStatus.Latest => "#00FF88",
                DirectoryStatus.HasUpdate => "#FFFF00",
                DirectoryStatus.NotDownloaded => "#FF9933",
                DirectoryStatus.NotRecorded => "#FF5555",
                _ => "#FFFFFF"
            };
        }
    }
}
