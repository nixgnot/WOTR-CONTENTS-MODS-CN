using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace QuickLocalization.Core
{
    /// <summary>
    /// 本地化目录类型。
    /// </summary>
    public enum DirectoryType
    {
        Localization = 0,
        TTTLocalization = 1
    }

    /// <summary>
    /// 目录同步状态。
    /// </summary>
    public enum DirectoryStatus
    {
        Latest = 0,
        HasUpdate = 1,
        NotDownloaded = 2,
        NotRecorded = 3
    }

    /// <summary>
    /// 由 (目录类型, 目录名称) 构成的唯一键，防止常规与 TTT 同名目录互相覆盖。
    /// </summary>
    public readonly struct DirectoryKey : IEquatable<DirectoryKey>
    {
        public DirectoryType Type { get; }
        public string Name { get; }

        public DirectoryKey(DirectoryType type, string name)
        {
            Type = type;
            Name = name ?? string.Empty;
        }

        public string ToStorageKey() => $"{Type}|{Name}";

        public bool Equals(DirectoryKey other)
        {
            return Type == other.Type &&
                   string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase);
        }

        public override bool Equals(object obj)
        {
            return obj is DirectoryKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = ((int)Type * 397);
                hash ^= StringComparer.OrdinalIgnoreCase.GetHashCode(Name ?? string.Empty);
                return hash;
            }
        }

        public static bool operator ==(DirectoryKey left, DirectoryKey right) => left.Equals(right);
        public static bool operator !=(DirectoryKey left, DirectoryKey right) => !left.Equals(right);

        public override string ToString() => $"{Type}:{Name}";
    }

    /// <summary>
    /// 下载配置（对应 config.json）。
    /// </summary>
    public class DownloadConfig
    {
        public List<string> BaseUrls { get; set; } = new List<string>();
        public RelativePaths RelativePaths { get; set; } = new RelativePaths();

        public static DownloadConfig CreateDefault()
        {
            return new DownloadConfig
            {
                BaseUrls = new List<string>
                {
                    "https://raw.githubusercontent.com/nixgnot/WOTR-CONTENTS-MODS-CN/main",
                    "https://cdn.jsdelivr.net/gh/nixgnot/WOTR-CONTENTS-MODS-CN@main"
                },
                RelativePaths = new RelativePaths()
            };
        }
    }

    /// <summary>
    /// 仓库相对路径配置。
    /// </summary>
    public class RelativePaths
    {
        public string Info { get; set; } = "info.json";
        public string Localization { get; set; } = "QuickLocalization用汉化文本/Localization";
        public string TttLocalization { get; set; } = "QuickLocalization用汉化文本/TTTLocalization";
        public string Repository { get; set; } = "QuickLocalization/Repository.json";
    }

    /// <summary>
    /// 远程仓库 info.json 中的单条目录元数据（向后兼容旧版 1.4.0 字段）。
    /// </summary>
    public class GitHubInfoItem
    {
        public string desc { get; set; }
        public string target { get; set; }
        public List<string> files { get; set; } = new List<string>();
        public string lastUpdate { get; set; }
        public Dictionary<string, string> fileHashes { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<string> modIds { get; set; } = new List<string>();

        public DateTime GetLastUpdateUtc()
        {
            if (string.IsNullOrWhiteSpace(lastUpdate))
            {
                return DateTime.MinValue;
            }

            if (DateTimeOffset.TryParse(
                lastUpdate.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal,
                out var dto))
            {
                return dto.UtcDateTime;
            }

            if (DateTimeOffset.TryParse(
                lastUpdate.Trim(),
                CultureInfo.CurrentCulture,
                DateTimeStyles.AssumeUniversal,
                out dto))
            {
                return dto.UtcDateTime;
            }

            return DateTime.MinValue;
        }

        // 保留旧方法名以防兼容性破坏
        public DateTime GetLastUpdateTime() => GetLastUpdateUtc();
    }

    /// <summary>
    /// 远程仓库 info.json 根结构。
    /// </summary>
    public class GitHubInfo
    {
        public List<GitHubInfoItem> LocalizationList { get; set; } = new List<GitHubInfoItem>();
        public List<GitHubInfoItem> TTTLocalizationList { get; set; } = new List<GitHubInfoItem>();
    }

    /// <summary>
    /// 单个汉化目录状态模型。
    /// </summary>
    public class DirectoryItem
    {
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public DirectoryType Type { get; set; }
        public DirectoryStatus Status { get; set; }
        public List<string> LocalFiles { get; set; } = new List<string>();
        public List<string> RemoteFiles { get; set; } = new List<string>();
        public Dictionary<string, string> LocalFileHashes { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> RemoteFileHashes { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<string> ModIds { get; set; } = new List<string>();
        public List<string> ChangedFiles { get; set; } = new List<string>();
        public bool HasLocalChanges { get; private set; }
        internal List<string> ObsoleteFiles { get; private set; } = new List<string>();
        public DateTime LocalLastModifiedUtc { get; set; }
        public DateTime RemoteLastModifiedUtc { get; set; }

        public DirectoryKey Key => new DirectoryKey(Type, Name);
        public bool ShouldShowActionButton => Status != DirectoryStatus.NotRecorded;

        internal void CheckLocalChanges(DirectorySyncRecord previous)
        {
            // 旧清单只能按时间推断变更，未下载的同目录文件也会写入同步记录。
            var unverified = RemoteFileHashes.Count == 0 && RemoteFiles.Count != 0 ? RemoteFiles : ChangedFiles;
            HasLocalChanges = unverified.Any(file => LocalFileHashes.TryGetValue(file, out var hash)
                && !SyncEvaluator.WasSynced(previous, file, hash));
            ObsoleteFiles = SyncEvaluator.RemovedFiles(LocalFileHashes, RemoteFiles, previous).ToList();
        }

        public string GetStatusText()
        {
            if (HasLocalChanges) return "本地修改";
            switch (Status)
            {
                case DirectoryStatus.Latest:
                    return "最新";
                case DirectoryStatus.HasUpdate:
                    return "有更新";
                case DirectoryStatus.NotDownloaded:
                    return "未下载";
                case DirectoryStatus.NotRecorded:
                    return "未记录";
                default:
                    return "未知";
            }
        }

        public string GetActionText()
        {
            if (HasLocalChanges) return "覆盖";
            switch (Status)
            {
                case DirectoryStatus.Latest:
                    return "覆盖";
                case DirectoryStatus.HasUpdate:
                    return "更新";
                case DirectoryStatus.NotDownloaded:
                    return "下载";
                default:
                    return string.Empty;
            }
        }
    }

    /// <summary>
    /// 双边扫描与更新对比总结果。
    /// </summary>
    public class ScanResult
    {
        public List<DirectoryItem> AllDirectories { get; set; } = new List<DirectoryItem>();
        public bool RemoteInfoAvailable { get; set; }
        public string RemoteInfoError { get; set; } = string.Empty;
        public string ActiveBaseUrl { get; set; } = string.Empty;
        public DateTime ScanCompletedUtc { get; set; }
    }

    /// <summary>
    /// 持久化到本地 sync_state.json 的目录同步记录。
    /// </summary>
    public class DirectorySyncRecord
    {
        public DateTime RemoteLastUpdateUtc { get; set; }
        public DateTime LastSyncedUtc { get; set; }
        public Dictionary<string, string> FileHashes { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 持久化到本地 sync_state.json 的单文件 SHA256 缓存记录（用于免除未变更文件重复读盘哈希）。
    /// </summary>
    public class FileHashCacheEntry
    {
        public long Length { get; set; }
        public long LastWriteTimeUtcTicks { get; set; }
        public string Sha256 { get; set; } = string.Empty;
    }

    /// <summary>
    /// 本地同步状态根结构。
    /// </summary>
    public class SyncState
    {
        public int SchemaVersion { get; set; } = 1;
        public Dictionary<string, DirectorySyncRecord> Directories { get; set; } =
            new Dictionary<string, DirectorySyncRecord>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, FileHashCacheEntry> FileHashCache { get; set; } =
            new Dictionary<string, FileHashCacheEntry>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 本地目录与远程清单的更新评估器（纯逻辑，支持文件 SHA256 与 sync_state 双重比较）。
    /// </summary>
    public static class SyncEvaluator
    {
        internal static bool WasSynced(DirectorySyncRecord previous, string file, string hash)
        {
            return !string.IsNullOrEmpty(hash) && previous?.FileHashes != null
                && previous.FileHashes.TryGetValue(file, out var syncedHash)
                && string.Equals(syncedHash, hash, StringComparison.OrdinalIgnoreCase);
        }

        internal static IEnumerable<string> RemovedFiles(IReadOnlyDictionary<string, string> localHashes,
            IEnumerable<string> remoteFiles, DirectorySyncRecord previous)
        {
            if (localHashes == null || previous?.FileHashes == null) yield break;
            var remoteSet = new HashSet<string>(remoteFiles, StringComparer.OrdinalIgnoreCase);
            foreach (var pair in localHashes)
            {
                if (!remoteSet.Contains(pair.Key) && WasSynced(previous, pair.Key, pair.Value))
                    yield return pair.Key;
            }
        }

        public static DirectoryStatus EvaluateDirectoryStatus(
            IReadOnlyCollection<string> localFiles,
            IReadOnlyDictionary<string, string> localFileHashes,
            DateTime localLastModifiedUtc,
            GitHubInfoItem remoteItem,
            DirectorySyncRecord syncRecord,
            out List<string> changedFiles)
        {
            changedFiles = new List<string>();
            if (remoteItem == null)
            {
                return DirectoryStatus.NotRecorded;
            }

            var remoteFiles = remoteItem.files ?? new List<string>();
            if (localFiles == null || localFiles.Count == 0)
            {
                changedFiles.AddRange(remoteFiles);
                return DirectoryStatus.NotDownloaded;
            }

            var localSet = new HashSet<string>(localFiles, StringComparer.OrdinalIgnoreCase);
            var remoteHashes = remoteItem.fileHashes;

            // 旧版无 SHA256 时按整个目录的更新时间判断，新增文件不能掩盖同次更新的其他文件。
            var baseline = syncRecord != null && syncRecord.RemoteLastUpdateUtc != DateTime.MinValue
                ? syncRecord.RemoteLastUpdateUtc : localLastModifiedUtc;
            bool newer = (remoteItem.GetLastUpdateUtc() - baseline).TotalSeconds > 1;
            foreach (var file in remoteFiles)
            {
                bool changed = newer;
                if (remoteHashes != null && remoteHashes.TryGetValue(file, out var hash) && !string.IsNullOrEmpty(hash))
                {
                    changed = localFileHashes == null || !localFileHashes.TryGetValue(file, out var localHash)
                        || !string.Equals(localHash, hash, StringComparison.OrdinalIgnoreCase);
                }
                if (!localSet.Contains(file) || changed)
                {
                    changedFiles.Add(file);
                }
            }

            return changedFiles.Count > 0 || RemovedFiles(localFileHashes, remoteFiles, syncRecord).Any()
                ? DirectoryStatus.HasUpdate : DirectoryStatus.Latest;
        }
    }

    /// <summary>
    /// QuickLocalization 本体更新检查结果。
    /// </summary>
    public class SelfUpdateInfo
    {
        public string CurrentVersion { get; set; } = string.Empty;
        public string LatestVersion { get; set; } = string.Empty;
        public string DownloadUrl { get; set; } = string.Empty;
        public string ReleasePageUrl { get; set; } = string.Empty;
        public bool HasUpdate { get; set; }
        public string Error { get; set; } = string.Empty;
    }

    /// <summary>
    /// 与 ModFinder ModVersion.Parse 语义兼容的版本号解析与比较工具。
    /// </summary>
    public static class ModVersionComparer
    {
        private static readonly Regex SuffixRegex = new Regex(@"^(\d*)(\D+)$", RegexOptions.Compiled);

        public static (int[] Numbers, string Suffix) Parse(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return (Array.Empty<int>(), null);
            }

            string trimmed = raw.Trim();
            if (trimmed.StartsWith("v", StringComparison.Ordinal))
            {
                trimmed = trimmed.Substring(1);
            }

            var parts = trimmed.Split('.');
            var numbers = new int[parts.Length];
            string suffix = null;

            for (int i = 0; i < parts.Length; i++)
            {
                if (int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int num))
                {
                    numbers[i] = num;
                }
                else if (i == parts.Length - 1)
                {
                    var match = SuffixRegex.Match(parts[i]);
                    if (match.Success)
                    {
                        if (int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num2))
                        {
                            numbers[i] = num2;
                        }
                        string s = match.Groups[2].Value;
                        if (!string.IsNullOrEmpty(s) && !s.Contains("-") && !s.Contains("alpha"))
                        {
                            suffix = s;
                        }
                    }
                }
            }

            return (numbers, suffix);
        }

        public static int Compare(string leftRaw, string rightRaw)
        {
            var left = Parse(leftRaw);
            var right = Parse(rightRaw);

            int maxLen = Math.Max(left.Numbers.Length, right.Numbers.Length);
            for (int i = 0; i < maxLen; i++)
            {
                int l = i < left.Numbers.Length ? left.Numbers[i] : 0;
                int r = i < right.Numbers.Length ? right.Numbers[i] : 0;
                int cmp = l.CompareTo(r);
                if (cmp != 0)
                {
                    return cmp;
                }
            }

            if (left.Suffix == null && right.Suffix == null) return 0;
            if (left.Suffix == null) return -1;
            if (right.Suffix == null) return 1;
            return string.Compare(left.Suffix, right.Suffix, StringComparison.Ordinal);
        }

        public static bool IsNewer(string candidateVersion, string currentVersion)
        {
            return Compare(candidateVersion, currentVersion) > 0;
        }
    }
}
