using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Kingmaker.Localization;
using Kingmaker.Localization.Shared;
using Kingmaker.Modding;
using Newtonsoft.Json;
using QuickLocalization.Core;
using UnityModManagerNet;

namespace QuickLocalization
{
    public class ModSourceInfo
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public InstalledModKind Kind { get; set; }
    }

    /// <summary>
    /// 追踪运行时注入的本地化 Key 归属，并在开启反馈录制开关时低开销捕获尚未汉化的英文文本。
    /// </summary>
    public static class RuntimeStringTracker
    {
        private const int MaxCheckedKeys = 20000;
        private const int MaxStackScanFrames = 16;
        private const int BurstCacheThreshold = 200;

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly ModSourceInfo NonModSentinel = new ModSourceInfo();
        private static readonly HashSet<string> LibraryModIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "TabletopTweaks-Core",
            "DragonLibrary",
            "ModMenu",
            "CodexLib"
        };

        // 原版快照仅存非 CJK 的 Key（约 1-2k 条），全无锁不可变替换
        private static volatile HashSet<string> _vanillaNonCjkKeys = new HashSet<string>(StringComparer.Ordinal);

        private static readonly ConcurrentDictionary<string, ModSourceInfo> _keyOwners =
            new ConcurrentDictionary<string, ModSourceInfo>(StringComparer.Ordinal);

        private static readonly ConcurrentDictionary<Assembly, ModSourceInfo> _assemblyToMod =
            new ConcurrentDictionary<Assembly, ModSourceInfo>();

        private static readonly ConcurrentDictionary<string, CapturedUntranslatedEntry> _captured =
            new ConcurrentDictionary<string, CapturedUntranslatedEntry>(StringComparer.Ordinal);

        private static readonly ConcurrentDictionary<string, byte> _checkedKeys =
            new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

        [ThreadStatic]
        private static Stack<OwlcatModification> _owlcatContextStack;

        [ThreadStatic]
        private static ModSourceInfo _burstLastOwner;

        [ThreadStatic]
        private static int _burstLastTick;

        public static volatile bool RecordingEnabled = false;
        public static volatile bool IsZhCnLocale = false;
        public static volatile bool IsQuickLocalizationReloading = false;

        private static volatile bool _dirty = false;
        private static readonly object CaptureFileLock = new object();
        private static Task _loading = Task.CompletedTask;
        private static int _captureGeneration;
        private static int _isFlushing = 0;
        private static int _putStringStackWalkCount = 0;
        private static DateTime _lastFlushUtc = DateTime.MinValue;
        private static string _feedbackDir = string.Empty;
        private static string _liveCapturePath = string.Empty;
        private static bool _preserveHistory;
        private static Assembly _selfAssembly;

        public static void Initialize(string modPath, bool initialRecordingEnabled)
        {
            _selfAssembly = typeof(RuntimeStringTracker).Assembly;
            _feedbackDir = Path.Combine(modPath ?? string.Empty, "Feedback");
            _liveCapturePath = Path.Combine(_feedbackDir, "live_capture.json");
            RecordingEnabled = initialRecordingEnabled;

            RefreshAssemblyMap();
            LoadPersistedCapturesAsync();
        }

        public static void UpdateCurrentLocale(Locale locale)
        {
            if (IsZhCnLocale != (locale == Locale.zhCN)) _checkedKeys.Clear();
            IsZhCnLocale = locale == Locale.zhCN;
        }

        public static void SetRecordingEnabled(bool enabled)
        {
            if (RecordingEnabled == enabled)
            {
                return;
            }

            RecordingEnabled = enabled;
            if (enabled)
            {
                _checkedKeys.Clear();
            }
            else
            {
                FlushIfDirtyAsync(force: true);
            }
        }

        /// <summary>
        /// 仅抓取非汉字原版基线 Key，完全无锁且内存占用极小。
        /// </summary>
        public static void CaptureVanillaSnapshot()
        {
            var pack = LocalizationManager.CurrentPack;
            if (pack?.m_Strings == null)
            {
                return;
            }

            UpdateCurrentLocale(pack.Locale);
            if (!IsZhCnLocale) return;
            var nonCjkSet = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in pack.m_Strings)
            {
                if (_keyOwners.ContainsKey(pair.Key)) continue;
                string txt = pair.Value.Text;
                if (!TextLanguageDetector.ContainsCjk(txt))
                {
                    nonCjkSet.Add(pair.Key);
                }
            }

            _vanillaNonCjkKeys = nonCjkSet;
        }

        public static void RefreshAssemblyMap()
        {
            try
            {
                if (UnityModManager.modEntries != null)
                {
                    foreach (var entry in UnityModManager.modEntries)
                    {
                        if (entry?.Assembly == null || entry.Assembly == _selfAssembly) continue;
                        _assemblyToMod[entry.Assembly] = new ModSourceInfo
                        {
                            Id = entry.Info?.Id ?? entry.Assembly.GetName().Name,
                            DisplayName = string.IsNullOrWhiteSpace(entry.Info?.DisplayName)
                                ? (entry.Info?.Id ?? string.Empty)
                                : entry.Info.DisplayName,
                            Version = entry.Info?.Version ?? string.Empty,
                            Kind = InstalledModKind.UMM
                        };
                    }
                }
            }
            catch
            {
                // 忽略启动阶段 UMM 集合尚未就绪异常
            }

            try
            {
                var applied = OwlcatModificationsManager.Instance?.AppliedModifications;
                if (applied != null)
                {
                    foreach (var mod in applied)
                    {
                        if (mod?.LoadedAssemblies == null) continue;
                        var info = ToModSource(mod);
                        foreach (var asm in mod.LoadedAssemblies)
                        {
                            if (asm != null && asm != _selfAssembly)
                            {
                                _assemblyToMod[asm] = info;
                            }
                        }
                    }
                }
            }
            catch
            {
                // 忽略 Owlcat 管理器尚未实例化异常
            }
        }

        public static void PushOwlcatContext(OwlcatModification mod)
        {
            if (mod == null) return;
            _owlcatContextStack ??= new Stack<OwlcatModification>();
            _owlcatContextStack.Push(mod);
        }

        public static void PopOwlcatContext()
        {
            if (_owlcatContextStack != null && _owlcatContextStack.Count > 0)
            {
                _owlcatContextStack.Pop();
            }
        }

        public static void RecordPackAdded(LocalizationPack pack)
        {
            if (IsQuickLocalizationReloading || pack?.m_Strings == null || pack.m_Strings.Count == 0)
            {
                return;
            }

            var owner = ResolveCallerModSource(allowBurstCache: false);
            if (owner == null)
            {
                return;
            }

            foreach (var pair in pack.m_Strings)
            {
                if (!string.IsNullOrEmpty(pair.Key))
                {
                    _keyOwners[pair.Key] = owner;
                }
            }
        }

        public static void RecordStringPut(string key)
        {
            if (IsQuickLocalizationReloading || string.IsNullOrEmpty(key) || _keyOwners.ContainsKey(key))
            {
                return;
            }

            var owner = ResolveCallerModSource(allowBurstCache: true);
            if (owner != null)
            {
                _keyOwners[key] = owner;
            }
        }

        /// <summary>
        /// 仅在开启未汉化录制开关且处于简体中文界面下挂载调用：CJK 文本零字典查询直接退出。
        /// </summary>
        public static void OnGetTextPostfix(LocalizationPack pack, string key, string result)
        {
            if (!RecordingEnabled || !IsZhCnLocale || !ReferenceEquals(pack, LocalizationManager.CurrentPack) || string.IsNullOrEmpty(key) || string.IsNullOrEmpty(result))
            {
                return;
            }

            // 99.9% 的中文文本在 1-2 个字符内立即返回，不碰任何字典
            if (TextLanguageDetector.ContainsCjk(result))
            {
                return;
            }

            if (_checkedKeys.Count >= MaxCheckedKeys && !_checkedKeys.ContainsKey(key))
            {
                return;
            }

            if (!_checkedKeys.TryAdd(key, 0))
            {
                return;
            }

            if (!_keyOwners.ContainsKey(key))
            {
                if (pack?.m_Strings != null &&
                    pack.m_Strings.TryGetValue(key, out var entry) &&
                    entry.Offset > 0)
                {
                    return;
                }

                if (_vanillaNonCjkKeys.Contains(key))
                {
                    return;
                }
            }

            if (!TextLanguageDetector.IsLikelyUntranslatedEnglish(result))
            {
                return;
            }

            _keyOwners.TryGetValue(key, out var owner);
            _captured[key] = new CapturedUntranslatedEntry
            {
                Key = key,
                SourceText = result,
                ModId = owner?.Id ?? string.Empty,
                ModDisplayName = owner?.DisplayName ?? string.Empty,
                ModVersion = owner?.Version ?? string.Empty,
                FirstSeenUtc = DateTime.UtcNow
            };
            _dirty = true;
        }

        public static void TickPeriodicFlush()
        {
            if (!_dirty) return;
            if ((DateTime.UtcNow - _lastFlushUtc).TotalSeconds < 30) return;
            FlushIfDirtyAsync(force: false);
        }

        internal static void RecordUmm(UnityModManager.ModInfo info, string source)
        {
            if (string.IsNullOrWhiteSpace(source) || source.Length > 4096 || _captured.Count >= MaxCheckedKeys ||
                TextLanguageDetector.ContainsCjk(source) || !TextLanguageDetector.IsLikelyUntranslatedEnglish(source)) return;
            string key = UmmText.Prefix + info.Id + "/" + source;
            if (_captured.ContainsKey(key)) return;
            _captured[key] = new CapturedUntranslatedEntry
            {
                Key = key, SourceText = source, ModId = info.Id, ModDisplayName = info.DisplayName,
                ModVersion = info.Version, FirstSeenUtc = DateTime.UtcNow
            };
            _dirty = true;
        }

        public static void FlushIfDirtyAsync(bool force = false)
        {
            if (!_dirty || string.IsNullOrEmpty(_liveCapturePath)) return;
            if (Interlocked.CompareExchange(ref _isFlushing, 1, 0) != 0) return;

            var generation = _captureGeneration;
            string feedbackDir = _feedbackDir;
            string livePath = _liveCapturePath;
            _dirty = false;
            _lastFlushUtc = DateTime.UtcNow;

            Task.Run(async () =>
            {
                try
                {
                    await _loading.ConfigureAwait(false);
                    if (generation != _captureGeneration) return;
                    var snapshot = GetCapturedSnapshot();
                    Directory.CreateDirectory(feedbackDir);
                    string tmpPath = livePath + ".tmp";
                    using (var sw = new StreamWriter(tmpPath, false, Utf8NoBom))
                    using (var jw = new JsonTextWriter(sw) { Formatting = Formatting.Indented })
                    {
                        JsonSerializer.CreateDefault().Serialize(jw, snapshot);
                    }
                    lock (CaptureFileLock)
                    {
                        if (generation != _captureGeneration) File.Delete(tmpPath);
                        else if (File.Exists(livePath))
                        {
                            string backup = _preserveHistory ? livePath + "." + Guid.NewGuid().ToString("N") + ".bak" : null;
                            File.Replace(tmpPath, livePath, backup);
                            _preserveHistory = false;
                        }
                        else File.Move(tmpPath, livePath);
                    }
                }
                catch (Exception ex)
                {
                    if (generation == _captureGeneration) _dirty = true;
                    Main.Logger?.Error($"后台保存 live_capture.json 失败: {ex.Message}");
                }
                finally
                {
                    Interlocked.Exchange(ref _isFlushing, 0);
                }
            });
        }

        public static void LoadPersistedCapturesAsync()
        {
            string livePath = _liveCapturePath;
            if (string.IsNullOrEmpty(livePath) || !File.Exists(livePath))
            {
                return;
            }

            int generation = _captureGeneration;
            _loading = Task.Run(() =>
            {
                try
                {
                    var list = JsonConvert.DeserializeObject<List<CapturedUntranslatedEntry>>(File.ReadAllText(livePath, Encoding.UTF8));
                    if (list == null) throw new InvalidDataException("缺少记录数组");
                    lock (CaptureFileLock)
                    {
                        if (generation != _captureGeneration) return;
                        foreach (var item in list)
                        {
                            if (item != null && !string.IsNullOrEmpty(item.Key))
                                _captured.TryAdd(item.Key, item);
                        }
                    }
                }
                catch (Exception ex)
                {
                    lock (CaptureFileLock)
                    {
                        if (generation == _captureGeneration) _preserveHistory = true;
                    }
                    Main.Logger?.Error($"读取历史记录失败，写入新记录时将备份原文件: {ex.Message}");
                }
            });
        }

        public static void ClearCaptures()
        {
            try
            {
                lock (CaptureFileLock)
                {
                    if (!string.IsNullOrEmpty(_liveCapturePath)) File.Delete(_liveCapturePath);
                    _captureGeneration++;
                    _preserveHistory = false;
                    _loading = Task.CompletedTask;
                    _captured.Clear();
                    _checkedKeys.Clear();
                    _dirty = false;
                }
            }
            catch (Exception ex)
            {
                Main.Logger?.Error($"清理 live_capture.json 失败: {ex.Message}");
            }
        }

        internal static Task HistoryLoaded => _loading;
        public static int CapturedCount => _captured.Count;

        public static List<CapturedUntranslatedEntry> GetCapturedSnapshot()
        {
            var list = new List<CapturedUntranslatedEntry>(_captured.Count);
            foreach (var item in _captured.Values)
            {
                list.Add(item);
            }
            return list;
        }

        public static Dictionary<string, List<string>> GetTrackedKeysByModId()
        {
            var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in _keyOwners)
            {
                string modId = pair.Value?.Id;
                if (string.IsNullOrEmpty(modId)) continue;
                if (!result.TryGetValue(modId, out var list))
                {
                    list = new List<string>();
                    result[modId] = list;
                }
                list.Add(pair.Key);
            }
            return result;
        }

        private static ModSourceInfo ResolveCallerModSource(bool allowBurstCache)
        {
            if (_owlcatContextStack != null && _owlcatContextStack.Count > 0)
            {
                return ToModSource(_owlcatContextStack.Peek());
            }

            if (allowBurstCache)
            {
                int walkCount = Interlocked.Increment(ref _putStringStackWalkCount);
                if (walkCount > BurstCacheThreshold && _burstLastOwner != null)
                {
                    int now = Environment.TickCount;
                    if (unchecked((uint)(now - _burstLastTick)) <= 2u)
                    {
                        return ReferenceEquals(_burstLastOwner, NonModSentinel) ? null : _burstLastOwner;
                    }
                }
            }

            var st = new StackTrace(2, false);
            int limit = Math.Min(st.FrameCount, MaxStackScanFrames);
            ModSourceInfo fallbackLibraryOwner = null;
            for (int i = 0; i < limit; i++)
            {
                var method = st.GetFrame(i)?.GetMethod();
                var asm = method?.DeclaringType?.Assembly;
                if (asm == null || asm == _selfAssembly) continue;

                if (_assemblyToMod.TryGetValue(asm, out var info))
                {
                    if (ReferenceEquals(info, NonModSentinel)) continue;

                    // 优先跨过 TabletopTweaks-Core 等共享框架库，继续向上找到真正的业务调用 Mod
                    if (LibraryModIds.Contains(info.Id))
                    {
                        fallbackLibraryOwner ??= info;
                        continue;
                    }

                    if (allowBurstCache)
                    {
                        _burstLastOwner = info;
                        _burstLastTick = Environment.TickCount;
                    }
                    return info;
                }

                // 为非 Mod 核心程序集打哨兵负缓存，后续栈帧快速跳过
                _assemblyToMod.TryAdd(asm, NonModSentinel);
            }

            if (fallbackLibraryOwner != null)
            {
                if (allowBurstCache)
                {
                    _burstLastOwner = fallbackLibraryOwner;
                    _burstLastTick = Environment.TickCount;
                }
                return fallbackLibraryOwner;
            }

            if (allowBurstCache)
            {
                _burstLastOwner = NonModSentinel;
                _burstLastTick = Environment.TickCount;
            }
            return null;
        }

        private static ModSourceInfo ToModSource(OwlcatModification mod)
        {
            var manifest = mod?.Manifest;
            string id = manifest?.UniqueName ?? Path.GetFileName(mod?.Path ?? string.Empty) ?? "OwlcatMod";
            return new ModSourceInfo
            {
                Id = id,
                DisplayName = string.IsNullOrWhiteSpace(manifest?.DisplayName) ? id : manifest.DisplayName,
                Version = manifest?.Version ?? string.Empty,
                Kind = InstalledModKind.Owlcat
            };
        }
    }
}
