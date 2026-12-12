using System;
using System.Collections.Generic;

namespace QuickLocalization.Core
{
    /// <summary>
    /// 通用多语言词条接口（用于脱离 Kingmaker 程序集独立做去重与 TTT Key 重映射）。
    /// </summary>
    public interface IStandardLocaleEntry
    {
        string Key { get; set; }
    }

    /// <summary>
    /// TTT 格式词条接口。
    /// </summary>
    public interface ITttLocaleEntry<TSelf> where TSelf : class, ITttLocaleEntry<TSelf>
    {
        string Key { get; set; }
        string SimpleName { get; set; }
        string ZhCn { get; }
        TSelf CloneEntry();
    }

    /// <summary>
    /// 本地化去重与 O(N+M) TTT SimpleName -> Key 重映射引擎。
    /// </summary>
    public static class TttMergeEngine
    {
        public static List<T> DeduplicateStandard<T>(IEnumerable<T> list, out List<string> warnings)
            where T : class, IStandardLocaleEntry
        {
            warnings = new List<string>();
            var result = new List<T>();
            if (list == null)
            {
                return result;
            }

            var dic = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var item in list)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Key))
                {
                    warnings.Add("跳过空词条或空 Key 条目");
                    continue;
                }

                if (dic.TryGetValue(item.Key, out int existingIndex))
                {
                    warnings.Add($"重复的文本Key：{item.Key}");
                    result[existingIndex] = item;
                }
                else
                {
                    dic[item.Key] = result.Count;
                    result.Add(item);
                }
            }

            return result;
        }

        /// <summary>
        /// 清洗 TTT 条目列表：
        /// 1. 同 Key 重复：保留最后一条（仅在非空译文冲突时警告）。
        /// 2. 同非空 SimpleName 重复：
        ///    - 若译文完全一致（旧“屎山”重复项）：静默保留首条，不刷屏警告；
        ///    - 若译文互不相同（多词条共用占位 SimpleName 如 LocalizedName / &lt;null&gt;Description）：
        ///      全部克隆保留并将 SimpleName 置空，使其在后续阶段按各自精确 Key 独立生效而不被丢弃。
        /// </summary>
        public static List<T> DeduplicateTtt<T>(IEnumerable<T> entries, out List<string> warnings, bool recordWarnings = true,
            bool remapByName = true, Func<T, string> translation = null)
            where T : class, ITttLocaleEntry<T>
        {
            warnings = new List<string>();
            if (entries == null)
            {
                return new List<T>();
            }

            translation ??= e => e.ZhCn;
            // 第一步：按 Key 合并
            var keyToIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            var uniqueByKey = new List<T>();
            foreach (var entry in entries)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Key))
                {
                    if (recordWarnings)
                    {
                        warnings.Add("跳过空 TTT 词条或空 Key 条目");
                    }
                    continue;
                }

                if (keyToIndex.TryGetValue(entry.Key, out int existingIdx))
                {
                    if (recordWarnings)
                    {
                        string prevZh = translation(uniqueByKey[existingIdx]) ?? string.Empty;
                        string nextZh = translation(entry) ?? string.Empty;
                        if (!string.IsNullOrEmpty(prevZh) && !string.IsNullOrEmpty(nextZh) &&
                            !string.Equals(prevZh, nextZh, StringComparison.Ordinal))
                        {
                            warnings.Add($"重复的文本Key（译文冲突）：{entry.Key}");
                        }
                    }
                    uniqueByKey[existingIdx] = entry;
                }
                else
                {
                    keyToIndex[entry.Key] = uniqueByKey.Count;
                    uniqueByKey.Add(entry);
                }
            }

            if (!remapByName) return uniqueByKey;

            // 第二步：统计每个非空 SimpleName 对应的组内译文是否一致
            var groupsBySimpleName = new Dictionary<string, List<T>>(StringComparer.Ordinal);
            foreach (var entry in uniqueByKey)
            {
                if (string.IsNullOrEmpty(entry.SimpleName)) continue;
                if (!groupsBySimpleName.TryGetValue(entry.SimpleName, out var list))
                {
                    list = new List<T>(1);
                    groupsBySimpleName[entry.SimpleName] = list;
                }
                list.Add(entry);
            }

            var hasDistinctTranslations = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in groupsBySimpleName)
            {
                if (pair.Value.Count <= 1) continue;
                string firstZh = (translation(pair.Value[0]) ?? string.Empty).Trim();
                bool differs = false;
                for (int i = 1; i < pair.Value.Count; i++)
                {
                    string otherZh = (translation(pair.Value[i]) ?? string.Empty).Trim();
                    if (!string.Equals(firstZh, otherZh, StringComparison.Ordinal))
                    {
                        differs = true;
                        break;
                    }
                }
                if (differs)
                {
                    hasDistinctTranslations.Add(pair.Key);
                }
            }

            // 第三步：生成最终保留列表
            var seenSameSimpleName = new HashSet<string>(StringComparer.Ordinal);
            var finalList = new List<T>(uniqueByKey.Count);
            foreach (var entry in uniqueByKey)
            {
                if (string.IsNullOrEmpty(entry.SimpleName))
                {
                    finalList.Add(entry);
                    continue;
                }

                if (hasDistinctTranslations.Contains(entry.SimpleName))
                {
                    // 多个不同译文共用同一 SimpleName，克隆后去掉 SimpleName 让它们按各自 Key 独立生效
                    var detached = entry.CloneEntry();
                    detached.SimpleName = null;
                    finalList.Add(detached);
                }
                else if (seenSameSimpleName.Add(entry.SimpleName))
                {
                    finalList.Add(entry);
                }
            }

            return finalList;
        }

        // 有 ModPath 时优先保留原包的精确 Key。多个对话共用名称时，按英文原文区分。
        public static List<T> RemapTttKeys<T>(IEnumerable<T> packEntries, IEnumerable<T> rawEntries,
            Func<T, string> sourceText = null) where T : class, ITttLocaleEntry<T>
        {
            var result = new List<T>();
            if (packEntries == null) return result;

            var rawKeys = new HashSet<string>(StringComparer.Ordinal);
            var byName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var bySource = new Dictionary<(string Name, string Source), List<string>>();
            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
            if (rawEntries != null)
            {
                foreach (var raw in rawEntries)
                {
                    if (raw == null || string.IsNullOrWhiteSpace(raw.Key)) continue;
                    rawKeys.Add(raw.Key);
                    string name = raw.SimpleName;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (!byName.TryGetValue(name, out var keys)) byName[name] = keys = new List<string>();
                    keys.Add(raw.Key);
                    var key = (name, sourceText?.Invoke(raw) ?? string.Empty);
                    if (!bySource.TryGetValue(key, out var matched))
                    {
                        if (keys.Count > 1) ambiguous.Add(name);
                        bySource[key] = matched = new List<string>();
                    }
                    matched.Add(raw.Key);
                }
            }

            var pending = new List<T>();
            var assigned = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in packEntries)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Key)) continue;
                if (rawKeys.Contains(entry.Key) && assigned.Add(entry.Key))
                    result.Add(entry);
                pending.Add(entry);
            }

            foreach (var entry in pending)
            {
                string name = entry.SimpleName;
                if (string.IsNullOrWhiteSpace(name) || !byName.TryGetValue(name, out var keys))
                {
                    if (assigned.Add(entry.Key)) result.Add(entry);
                    continue;
                }
                if (ambiguous.Contains(name))
                {
                    var source = sourceText?.Invoke(entry);
                    if (string.IsNullOrEmpty(source) || !bySource.TryGetValue((name, source), out keys)) continue;
                    bySource.Remove((name, source));
                }
                else if (keys.Count == 0) continue;

                foreach (var key in keys)
                {
                    if (!assigned.Add(key)) continue;
                    var cloned = entry.CloneEntry();
                    cloned.Key = key;
                    result.Add(cloned);
                }
                keys.Clear();
            }
            return result;
        }
    }
}
