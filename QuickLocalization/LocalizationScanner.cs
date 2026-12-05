using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using QuickLocalization.Core;
using UnityModManagerNet;

namespace QuickLocalization
{
    /// <summary>
    /// UMM Repository.json 远端结构（用于本体自检更新）。
    /// </summary>
    internal class RemoteRepositoryInfo
    {
        public List<RemoteReleaseEntry> Releases { get; set; } = new List<RemoteReleaseEntry>();
    }

    internal class RemoteReleaseEntry
    {
        public string Id { get; set; }
        public string Version { get; set; }
        public string DownloadUrl { get; set; }
    }

    /// <summary>
    /// 负责本地/远端汉化包双边扫描、SHA256 增量同步、原子写入及本体版本自检。
    /// </summary>
    public class LocalizationScanner : IDisposable
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private readonly HttpClient _httpClient;
        private readonly string _modRootPath;
        private readonly string _syncStatePath;
        private readonly QuickLocalizationSettings _settings;
        private readonly object _syncStateLock = new object();

        private DownloadConfig _config;
        private SyncState _syncState;
        private volatile string _preferredBaseUrl;
        private GitHubInfo _lastRemoteInfo;
        private string _lastActiveBaseUrl = string.Empty;

        public UnityModManager.ModEntry.ModLogger Logger { get; set; }

        public LocalizationScanner(UnityModManager.ModEntry modEntry, QuickLocalizationSettings settings = null)
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch
            {
                // 忽略不支持枚举值的旧运行时
            }

            _modRootPath = modEntry.Path;
            _syncStatePath = Path.Combine(_modRootPath, "sync_state.json");
            _settings = settings ?? new QuickLocalizationSettings();
            Logger = modEntry.Logger;

            int timeoutSec = Math.Max(5, Math.Min(60, _settings.HttpTimeoutSeconds));
            _httpClient = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(timeoutSec)
            };
            _httpClient.DefaultRequestHeaders.Add("User-Agent", $"QuickLocalization/{modEntry.Info.Version}");

            LoadConfig();
            LoadSyncState();
        }

        private void LoadConfig()
        {
            var configPath = Path.Combine(_modRootPath, "config.json");
            try
            {
                if (File.Exists(configPath))
                {
                    var json = File.ReadAllText(configPath, Encoding.UTF8);
                    _config = JsonConvert.DeserializeObject<DownloadConfig>(json);
                    if (_config != null)
                    {
                        _config.BaseUrls ??= new List<string>();
                        _config.RelativePaths ??= new RelativePaths();
                        if (_config.BaseUrls.Count == 0)
                        {
                            _config.BaseUrls = DownloadConfig.CreateDefault().BaseUrls;
                        }
                        Logger?.Log($"成功加载配置文件: {configPath}");
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger?.Error($"加载配置文件失败，将使用默认源: {ex.Message}");
            }

            _config = DownloadConfig.CreateDefault();
        }

        private void LoadSyncState()
        {
            lock (_syncStateLock)
            {
                try
                {
                    if (File.Exists(_syncStatePath))
                    {
                        var json = File.ReadAllText(_syncStatePath, Encoding.UTF8);
                        var parsed = JsonConvert.DeserializeObject<SyncState>(json);
                        if (parsed != null)
                        {
                            parsed.Directories ??= new Dictionary<string, DirectorySyncRecord>(StringComparer.OrdinalIgnoreCase);
                            parsed.FileHashCache ??= new Dictionary<string, FileHashCacheEntry>(StringComparer.OrdinalIgnoreCase);
                            _syncState = parsed;
                            return;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger?.Error($"读取 sync_state.json 失败，将重新建立同步记录: {ex.Message}");
                }

                _syncState = new SyncState();
            }
        }

        private void SaveSyncState()
        {
            lock (_syncStateLock)
            {
                try
                {
                    string json = JsonConvert.SerializeObject(_syncState, Formatting.Indented);
                    WriteAllTextAtomic(_syncStatePath, json);
                }
                catch (Exception ex)
                {
                    Logger?.Error($"保存 sync_state.json 失败: {ex.Message}");
                }
            }
        }

        private List<string> GetOrderedBaseUrls()
        {
            var ordered = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddUrl(string raw)
            {
                if (string.IsNullOrWhiteSpace(raw)) return;
                string cleaned = raw.Trim().TrimEnd('/');
                if (seen.Add(cleaned))
                {
                    ordered.Add(cleaned);
                }
            }

            if (!string.IsNullOrWhiteSpace(_preferredBaseUrl))
            {
                AddUrl(_preferredBaseUrl);
            }

            if (_settings?.CustomBaseUrls != null)
            {
                foreach (var u in _settings.CustomBaseUrls)
                {
                    AddUrl(u);
                }
            }

            if (_config?.BaseUrls != null)
            {
                foreach (var u in _config.BaseUrls)
                {
                    AddUrl(u);
                }
            }

            if (ordered.Count == 0)
            {
                foreach (var u in DownloadConfig.CreateDefault().BaseUrls)
                {
                    AddUrl(u);
                }
            }

            return ordered;
        }

        public async Task<(string Content, string BaseUrl)> DownloadFileWithFallbackAsync(
            string relativePath,
            CancellationToken cancellationToken = default)
        {
            Exception lastException = null;
            var urls = GetOrderedBaseUrls();

            foreach (var baseUrl in urls)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string fullUrl = UrlBuilder.BuildRawUrl(baseUrl, relativePath);
                try
                {
                    using var response = await _httpClient.GetAsync(fullUrl, cancellationToken).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    string content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    _preferredBaseUrl = baseUrl;
                    return (content, baseUrl);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Logger?.Log($"镜像 {baseUrl} 拉取 {relativePath} 失败: {ex.Message}");
                    lastException = ex;
                }
            }

            throw new Exception(
                $"无法从任何镜像下载 {relativePath}: {lastException?.Message}",
                lastException);
        }

        public Task<ScanResult> ScanLocalOnlyAsync(string modLocalizationDirectory, string tttLocalizationDirectory)
        {
            return Task.Run(() =>
            {
                var localDirectories = CollectLocalDirectories(modLocalizationDirectory, tttLocalizationDirectory);
                foreach (var item in localDirectories.Values)
                {
                    item.Status = DirectoryStatus.NotRecorded;
                }

                return new ScanResult
                {
                    AllDirectories = localDirectories.Values.ToList(),
                    RemoteInfoAvailable = false,
                    ScanCompletedUtc = DateTime.UtcNow
                };
            });
        }

        public async Task<ScanResult> ScanAndCheckUpdatesAsync(
            string modLocalizationDirectory,
            string tttLocalizationDirectory,
            CancellationToken cancellationToken = default)
        {
            var localDirectories = await Task.Run(
                () => CollectLocalDirectories(modLocalizationDirectory, tttLocalizationDirectory),
                cancellationToken).ConfigureAwait(false);

            GitHubInfo gitHubInfo = null;
            bool remoteAvailable = false;
            string remoteError = string.Empty;
            string activeBaseUrl = string.Empty;

            try
            {
                string infoRelPath = string.IsNullOrWhiteSpace(_config?.RelativePaths?.Info)
                    ? "info.json"
                    : _config.RelativePaths.Info;

                var (infoContent, usedBaseUrl) = await DownloadFileWithFallbackAsync(infoRelPath, cancellationToken)
                    .ConfigureAwait(false);
                gitHubInfo = JsonConvert.DeserializeObject<GitHubInfo>(infoContent);
                if (gitHubInfo == null)
                {
                    throw new InvalidDataException("info.json 反序列化结果为 null");
                }
                gitHubInfo.LocalizationList ??= new List<GitHubInfoItem>();
                gitHubInfo.TTTLocalizationList ??= new List<GitHubInfoItem>();
                remoteAvailable = true;
                activeBaseUrl = usedBaseUrl;
                _lastRemoteInfo = gitHubInfo;
                _lastActiveBaseUrl = usedBaseUrl;
                Logger?.Log(
                    $"获取远程 info.json 成功 (源: {usedBaseUrl}): 常规 {gitHubInfo.LocalizationList.Count} 条, TTT {gitHubInfo.TTTLocalizationList.Count} 条");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                remoteAvailable = false;
                remoteError = ex.Message;
                Logger?.Error($"获取远程 info.json 失败: {ex.Message}");
            }

            return BuildScanResult(localDirectories, gitHubInfo, remoteAvailable, remoteError, activeBaseUrl);
        }

        /// <summary>
        /// 单个或批量目录同步完成后，直接结合已缓存的远程清单重算本地状态，免除冗余网络请求。
        /// </summary>
        public Task<ScanResult> RefreshLocalAgainstCachedRemoteAsync(
            string modLocalizationDirectory,
            string tttLocalizationDirectory,
            CancellationToken cancellationToken = default)
        {
            if (_lastRemoteInfo == null)
            {
                return ScanAndCheckUpdatesAsync(modLocalizationDirectory, tttLocalizationDirectory, cancellationToken);
            }

            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var localDirectories = CollectLocalDirectories(modLocalizationDirectory, tttLocalizationDirectory);
                return BuildScanResult(localDirectories, _lastRemoteInfo, true, string.Empty, _lastActiveBaseUrl);
            }, cancellationToken);
        }

        private ScanResult BuildScanResult(
            Dictionary<DirectoryKey, DirectoryItem> localDirectories,
            GitHubInfo gitHubInfo,
            bool remoteAvailable,
            string remoteError,
            string activeBaseUrl)
        {
            var merged = new Dictionary<DirectoryKey, DirectoryItem>();

            if (remoteAvailable && gitHubInfo != null)
            {
                MergeRemoteEntries(gitHubInfo.LocalizationList, DirectoryType.Localization, localDirectories, merged);
                MergeRemoteEntries(gitHubInfo.TTTLocalizationList, DirectoryType.TTTLocalization, localDirectories, merged);
            }

            foreach (var pair in localDirectories)
            {
                if (!merged.ContainsKey(pair.Key))
                {
                    pair.Value.Status = DirectoryStatus.NotRecorded;
                    merged[pair.Key] = pair.Value;
                }
            }

            return new ScanResult
            {
                AllDirectories = merged.Values.ToList(),
                RemoteInfoAvailable = remoteAvailable,
                RemoteInfoError = remoteError,
                ActiveBaseUrl = activeBaseUrl,
                ScanCompletedUtc = DateTime.UtcNow
            };
        }

        private Dictionary<DirectoryKey, DirectoryItem> CollectLocalDirectories(
            string modLocalizationDirectory,
            string tttLocalizationDirectory)
        {
            var localDirectories = new Dictionary<DirectoryKey, DirectoryItem>();
            bool cacheDirty = false;
            cacheDirty |= ScanLocalDirectory(modLocalizationDirectory, DirectoryType.Localization, localDirectories);
            cacheDirty |= ScanLocalDirectory(tttLocalizationDirectory, DirectoryType.TTTLocalization, localDirectories);
            if (cacheDirty)
            {
                SaveSyncState();
            }
            return localDirectories;
        }

        private bool ScanLocalDirectory(
            string baseDirectory,
            DirectoryType type,
            Dictionary<DirectoryKey, DirectoryItem> target)
        {
            bool cacheDirty = false;
            if (string.IsNullOrEmpty(baseDirectory) || !Directory.Exists(baseDirectory))
            {
                return false;
            }

            foreach (var dirPath in Directory.GetDirectories(baseDirectory))
            {
                var dirName = Path.GetFileName(dirPath);
                if (string.IsNullOrEmpty(dirName)) continue;

                var jsonFiles = Directory.GetFiles(dirPath, "*.json", SearchOption.TopDirectoryOnly);
                if (jsonFiles.Length == 0)
                {
                    jsonFiles = Directory.GetFiles(dirPath, "*.json", SearchOption.AllDirectories);
                }

                if (jsonFiles.Length == 0) continue;

                var fileNames = new List<string>(jsonFiles.Length);
                var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                DateTime maxUtc = DateTime.MinValue;

                foreach (var filePath in jsonFiles)
                {
                    string fileName = Path.GetFileName(filePath);
                    fileNames.Add(fileName);

                    string cacheKey = $"{type}|{dirName}/{fileName}";
                    var fi = new FileInfo(filePath);
                    DateTime utc = fi.LastWriteTimeUtc;
                    long ticks = utc.Ticks;
                    long len = fi.Length;

                    string hash = null;
                    lock (_syncStateLock)
                    {
                        if (_syncState.FileHashCache != null &&
                            _syncState.FileHashCache.TryGetValue(cacheKey, out var cached) &&
                            cached != null &&
                            cached.Length == len &&
                            cached.LastWriteTimeUtcTicks == ticks &&
                            !string.IsNullOrEmpty(cached.Sha256))
                        {
                            hash = cached.Sha256;
                        }
                    }

                    if (hash == null)
                    {
                        hash = UrlBuilder.ComputeFileSha256Hex(filePath);
                        lock (_syncStateLock)
                        {
                            _syncState.FileHashCache ??= new Dictionary<string, FileHashCacheEntry>(StringComparer.OrdinalIgnoreCase);
                            _syncState.FileHashCache[cacheKey] = new FileHashCacheEntry
                            {
                                Length = len,
                                LastWriteTimeUtcTicks = ticks,
                                Sha256 = hash
                            };
                        }
                        cacheDirty = true;
                    }

                    hashes[fileName] = hash;
                    if (utc > maxUtc)
                    {
                        maxUtc = utc;
                    }
                }

                var key = new DirectoryKey(type, dirName);
                target[key] = new DirectoryItem
                {
                    Name = dirName,
                    Type = type,
                    LocalFiles = fileNames,
                    LocalFileHashes = hashes,
                    LocalLastModifiedUtc = maxUtc,
                    Status = DirectoryStatus.NotRecorded
                };
            }

            return cacheDirty;
        }

        private void MergeRemoteEntries(
            List<GitHubInfoItem> remoteList,
            DirectoryType type,
            Dictionary<DirectoryKey, DirectoryItem> localDirectories,
            Dictionary<DirectoryKey, DirectoryItem> merged)
        {
            if (remoteList == null) return;

            foreach (var remoteItem in remoteList)
            {
                if (remoteItem == null || string.IsNullOrWhiteSpace(remoteItem.target)) continue;

                var key = new DirectoryKey(type, remoteItem.target);
                localDirectories.TryGetValue(key, out var localItem);

                DirectorySyncRecord syncRecord = null;
                lock (_syncStateLock)
                {
                    _syncState?.Directories?.TryGetValue(key.ToStorageKey(), out syncRecord);
                }

                var status = SyncEvaluator.EvaluateDirectoryStatus(
                    localItem?.LocalFiles,
                    localItem?.LocalFileHashes,
                    localItem?.LocalLastModifiedUtc ?? DateTime.MinValue,
                    remoteItem,
                    syncRecord,
                    out var changedFiles);

                merged[key] = new DirectoryItem
                {
                    Name = remoteItem.target,
                    Description = remoteItem.desc ?? string.Empty,
                    Type = type,
                    Status = status,
                    LocalFiles = localItem?.LocalFiles ?? new List<string>(),
                    LocalFileHashes = localItem?.LocalFileHashes ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                    LocalLastModifiedUtc = localItem?.LocalLastModifiedUtc ?? DateTime.MinValue,
                    RemoteFiles = remoteItem.files ?? new List<string>(),
                    RemoteFileHashes = remoteItem.fileHashes ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                    RemoteLastModifiedUtc = remoteItem.GetLastUpdateUtc(),
                    ModIds = remoteItem.modIds ?? new List<string>(),
                    ChangedFiles = changedFiles
                };
            }
        }

        /// <summary>
        /// 同步单个目录（支持增量仅下变更文件，或强制覆写全量文件；原子替换落盘；仅全部成功才更新 sync_state）。
        /// </summary>
        public async Task<bool> SyncDirectoryAsync(
            DirectoryItem directoryItem,
            string targetBasePath,
            bool forceOverwrite,
            Action<int, int> progressCallback = null,
            CancellationToken cancellationToken = default)
        {
            if (directoryItem == null || string.IsNullOrWhiteSpace(targetBasePath))
            {
                return false;
            }

            try
            {
                var allRemoteFiles = directoryItem.RemoteFiles ?? new List<string>();
                if (allRemoteFiles.Count == 0)
                {
                    progressCallback?.Invoke(0, 0);
                    return true;
                }

                var targetDirectory = Path.Combine(targetBasePath, directoryItem.Name);
                Directory.CreateDirectory(targetDirectory);

                List<string> filesToDownload;
                if (forceOverwrite ||
                    directoryItem.Status == DirectoryStatus.NotDownloaded ||
                    directoryItem.ChangedFiles == null ||
                    directoryItem.ChangedFiles.Count == 0)
                {
                    filesToDownload = allRemoteFiles.ToList();
                }
                else
                {
                    filesToDownload = directoryItem.ChangedFiles.ToList();
                }

                int total = filesToDownload.Count;
                string remoteBase = GetCorrectBasePath(directoryItem.Type);
                var updatedHashes = new Dictionary<string, string>(directoryItem.LocalFileHashes ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < total; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string fileName = filesToDownload[i];
                    progressCallback?.Invoke(i + 1, total);

                    string relativePath = $"{remoteBase}/{directoryItem.Name}/{fileName}";
                    var (content, _) = await DownloadFileWithFallbackAsync(relativePath, cancellationToken).ConfigureAwait(false);

                    // 校验 JSON 有效性，防止 CDN 返回 HTML 报错页破坏本地词库
                    try
                    {
                        JsonConvert.DeserializeObject<JToken>(content);
                    }
                    catch (Exception jsonEx)
                    {
                        throw new InvalidDataException($"文件 {fileName} 不是有效的 JSON: {jsonEx.Message}", jsonEx);
                    }

                    string targetFilePath = Path.Combine(targetDirectory, fileName);
                    WriteAllTextAtomic(targetFilePath, content);
                    string fileHash = UrlBuilder.ComputeFileSha256Hex(targetFilePath);
                    updatedHashes[fileName] = fileHash;

                    var fi = new FileInfo(targetFilePath);
                    string cacheKey = $"{directoryItem.Type}|{directoryItem.Name}/{fileName}";
                    lock (_syncStateLock)
                    {
                        _syncState.FileHashCache ??= new Dictionary<string, FileHashCacheEntry>(StringComparer.OrdinalIgnoreCase);
                        _syncState.FileHashCache[cacheKey] = new FileHashCacheEntry
                        {
                            Length = fi.Length,
                            LastWriteTimeUtcTicks = fi.LastWriteTimeUtc.Ticks,
                            Sha256 = fileHash
                        };
                    }
                    Logger?.Log($"同步成功: {directoryItem.Name}/{fileName}");
                }

                // 清理远程已删除的旧 JSON（仅在下载全量通过后执行）
                var remoteSet = new HashSet<string>(allRemoteFiles, StringComparer.OrdinalIgnoreCase);
                foreach (var existingFile in Directory.GetFiles(targetDirectory, "*.json", SearchOption.TopDirectoryOnly))
                {
                    string existingName = Path.GetFileName(existingFile);
                    if (!remoteSet.Contains(existingName))
                    {
                        File.Delete(existingFile);
                        updatedHashes.Remove(existingName);
                        Logger?.Log($"清理远程已移除的旧文件: {directoryItem.Name}/{existingName}");
                    }
                }

                lock (_syncStateLock)
                {
                    _syncState.Directories[directoryItem.Key.ToStorageKey()] = new DirectorySyncRecord
                    {
                        RemoteLastUpdateUtc = directoryItem.RemoteLastModifiedUtc,
                        LastSyncedUtc = DateTime.UtcNow,
                        FileHashes = updatedHashes
                    };
                }
                SaveSyncState();

                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logger?.Error($"同步目录 {directoryItem.Name} 失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 批量更新或下载多个目录。返回 (成功目录数, 失败目录数)。
        /// </summary>
        public async Task<(int Succeeded, int Failed)> SyncDirectoriesBatchAsync(
            IEnumerable<DirectoryItem> directories,
            string modLocalizationDirectory,
            string tttLocalizationDirectory,
            Action<DirectoryItem, int, int> itemProgress = null,
            CancellationToken cancellationToken = default)
        {
            int ok = 0;
            int fail = 0;
            var list = directories?.ToList() ?? new List<DirectoryItem>();

            foreach (var dir in list)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string baseDir = dir.Type == DirectoryType.Localization
                    ? modLocalizationDirectory
                    : tttLocalizationDirectory;

                bool success = await SyncDirectoryAsync(
                    dir,
                    baseDir,
                    forceOverwrite: false,
                    progressCallback: (curr, total) => itemProgress?.Invoke(dir, curr, total),
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                if (success) ok++;
                else fail++;
            }

            return (ok, fail);
        }

        /// <summary>
        /// 检查 QuickLocalization 本体是否有新版本（读取镜像中的 QuickLocalization/Repository.json）。
        /// </summary>
        public async Task<SelfUpdateInfo> CheckSelfUpdateAsync(
            string currentVersion,
            CancellationToken cancellationToken = default)
        {
            var result = new SelfUpdateInfo
            {
                CurrentVersion = currentVersion ?? string.Empty
            };

            try
            {
                string repoPath = string.IsNullOrWhiteSpace(_config?.RelativePaths?.Repository)
                    ? "QuickLocalization/Repository.json"
                    : _config.RelativePaths.Repository;

                var (json, _) = await DownloadFileWithFallbackAsync(repoPath, cancellationToken).ConfigureAwait(false);
                var repo = JsonConvert.DeserializeObject<RemoteRepositoryInfo>(json);
                var release = repo?.Releases?.FirstOrDefault(r =>
                    string.Equals(r.Id, "QuickLocalization", StringComparison.OrdinalIgnoreCase));

                if (release != null && !string.IsNullOrWhiteSpace(release.Version))
                {
                    result.LatestVersion = release.Version.Trim();
                    result.DownloadUrl = release.DownloadUrl ?? string.Empty;
                    result.ReleasePageUrl = "https://github.com/nixgnot/WOTR-CONTENTS-MODS-CN/releases";
                    result.HasUpdate = ModVersionComparer.IsNewer(result.LatestVersion, currentVersion);
                }
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }

            return result;
        }

        private string GetCorrectBasePath(DirectoryType type)
        {
            return type switch
            {
                DirectoryType.Localization => _config?.RelativePaths?.Localization ?? "QuickLocalization用汉化文本/Localization",
                DirectoryType.TTTLocalization => _config?.RelativePaths?.TttLocalization ?? "QuickLocalization用汉化文本/TTTLocalization",
                _ => "QuickLocalization用汉化文本/Localization"
            };
        }

        private static void WriteAllTextAtomic(string targetPath, string content)
        {
            string dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmpPath = targetPath + ".tmp";
            File.WriteAllText(tmpPath, content, Utf8NoBom);
            if (File.Exists(targetPath))
            {
                File.Replace(tmpPath, targetPath, null);
            }
            else
            {
                File.Move(tmpPath, targetPath);
            }
        }

        public void Dispose()
        {
            _httpClient?.Dispose();
        }
    }
}
