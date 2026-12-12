using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace QuickLocalization.Core
{
    internal static class PackSync
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly Regex ReservedName = new Regex(
            @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9]) *(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static void ValidateSegment(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.EndsWith(".", StringComparison.Ordinal)
                || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains("\\") || name.Contains(":")
                || ReservedName.IsMatch(name))
                throw new InvalidDataException($"非法路径段：{name}");
        }

        private static void RejectLink(string path)
        {
            if ((Directory.Exists(path) || File.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"不能读写链接路径：{path}");
        }

        public static string ResolveJsonPath(string root, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(relativePath)
                || !relativePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"非法 JSON 路径：{relativePath}");

            string path = Path.GetFullPath(root);
            RejectLink(path);
            foreach (string part in relativePath.Split('/', '\\'))
            {
                ValidateSegment(part);
                path = Path.Combine(path, part);
                RejectLink(path);
            }
            return path;
        }

        public static void ValidateNames(string target, IReadOnlyCollection<string> files,
            IReadOnlyDictionary<string, string> hashes)
        {
            ValidateSegment(target);
            if (files == null || files.Count == 0)
                throw new InvalidDataException($"{target} 的文件清单为空");

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                ValidateSegment(file);
                if (!file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || !seen.Add(file))
                    throw new InvalidDataException($"非法或重复的文件名：{file}");
                if (hashes != null && hashes.Count > 0 && (!hashes.TryGetValue(file, out var hash)
                    || hash?.Length != 64 || !hash.All(Uri.IsHexDigit)))
                    throw new InvalidDataException($"{target}/{file} 的 SHA256 缺失或格式不正确");
            }
        }

        public static string Decode(byte[] bytes) => Utf8.GetString(bytes).TrimStart('\uFEFF');

        public static GitHubInfo ParseManifest(string json)
        {
            var info = JObject.Parse(json).ToObject<GitHubInfo>();
            info.LocalizationList ??= new List<GitHubInfoItem>();
            info.TTTLocalizationList ??= new List<GitHubInfoItem>();
            if (info.LocalizationList.Count + info.TTTLocalizationList.Count == 0)
                throw new InvalidDataException("清单中没有汉化包");
            foreach (var list in new[] { info.LocalizationList, info.TTTLocalizationList })
            {
                var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var pack in list)
                {
                    if (pack == null || !targets.Add(pack.target)) throw new InvalidDataException("清单含空包或重复目录");
                    ValidateNames(pack.target, pack.files, pack.fileHashes);
                }
            }
            return info;
        }

        public static string ValidateContent(byte[] bytes, DirectoryType type, string expectedHash)
        {
            string hash = UrlBuilder.ComputeSha256Hex(bytes);
            if (!string.IsNullOrEmpty(expectedHash) && !string.Equals(hash, expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("下载内容与清单 SHA256 不一致");

            var root = JToken.Parse(Decode(bytes));
            var entries = type == DirectoryType.Localization
                ? root as JArray : (root as JObject)?.GetValue("LocalizedStrings", StringComparison.OrdinalIgnoreCase) as JArray;
            if (entries == null)
                throw new InvalidDataException("下载内容不是有效的汉化包");
            foreach (var entry in entries)
            {
                var row = entry as JObject;
                var key = row?.GetValue("Key", StringComparison.OrdinalIgnoreCase);
                var text = row?.GetValue("zhCN", StringComparison.OrdinalIgnoreCase);
                if (key?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)key)
                    || (text != null && text.Type != JTokenType.Null && text.Type != JTokenType.String))
                    throw new InvalidDataException("汉化包中存在非法 Key 或 zhCN 字段");
            }
            var modPath = (root as JObject)?.GetValue("ModPath", StringComparison.OrdinalIgnoreCase);
            if (modPath != null && modPath.Type != JTokenType.Null && modPath.ToString() != "")
            {
                if (modPath.Type != JTokenType.String || !modPath.ToString().EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("非法 ModPath");
                foreach (var part in modPath.ToString().Split('/', '\\')) ValidateSegment(part);
            }
            return hash;
        }

        // 所有下载均已校验。提交时复核扫描快照，失败则按相反顺序恢复已写入的文件。
        public static void Commit(string root, DirectoryItem item, IReadOnlyDictionary<string, byte[]> downloads)
        {
            var committed = new Stack<(string Path, string Backup, byte[] Download)>();
            string suffix = "." + Guid.NewGuid().ToString("N");
            try
            {
                foreach (string file in downloads.Keys.Concat(item.ObsoleteFiles))
                {
                    string path = ResolveJsonPath(root, item.Name + "/" + file);
                    item.LocalFileHashes.TryGetValue(file, out var scannedHash);
                    string hash = UrlBuilder.ComputeFileSha256Hex(path);
                    if (!string.Equals(scannedHash ?? string.Empty, hash, StringComparison.OrdinalIgnoreCase))
                        throw new IOException($"扫描后文件发生变化，请重新检查更新：{path}");

                    string backup = hash.Length == 0 ? null : path + suffix + ".bak";
                    if (downloads.TryGetValue(file, out var bytes))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        string temp = path + suffix + ".tmp";
                        try
                        {
                            File.WriteAllBytes(temp, bytes);
                            if (backup == null) File.Move(temp, path);
                            else File.Replace(temp, path, backup);
                        }
                        finally
                        {
                            File.Delete(temp);
                        }
                    }
                    else
                    {
                        File.Move(path, backup);
                    }
                    committed.Push((path, backup, bytes));
                    // 检查真正被换下的原件，防止写入临时文件期间发生的外部保存被丢弃。
                    if (backup != null && UrlBuilder.ComputeFileSha256Hex(backup) != hash)
                        throw new IOException($"提交期间文件发生变化，请重新检查更新：{path}");
                }
            }
            catch
            {
                foreach (var entry in committed)
                {
                    if (entry.Download == null || !File.Exists(entry.Path))
                    {
                        if (entry.Backup != null && !File.Exists(entry.Path)) File.Move(entry.Backup, entry.Path);
                        continue;
                    }

                    // 回滚也保留被换下的文件，仅在确认仍是本次下载内容时删除。
                    string saved = entry.Path + suffix + ".rollback.bak";
                    if (entry.Backup == null) File.Move(entry.Path, saved);
                    else File.Replace(entry.Backup, entry.Path, saved);
                    if (UrlBuilder.ComputeFileSha256Hex(saved) == UrlBuilder.ComputeSha256Hex(entry.Download))
                        File.Delete(saved);
                    else if (entry.Backup == null) File.Move(saved, entry.Path);
                    else File.Replace(saved, entry.Path, entry.Backup);
                }
                throw;
            }

            if (item.HasLocalChanges) return;
            foreach (var entry in committed)
            {
                if (entry.Backup != null) File.Delete(entry.Backup);
            }
        }
    }
}
