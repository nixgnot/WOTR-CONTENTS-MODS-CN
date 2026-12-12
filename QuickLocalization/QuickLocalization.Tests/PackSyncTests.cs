using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using QuickLocalization.Core;
using Xunit;

namespace QuickLocalization.Tests
{
    public class PackSyncTests
    {
        [Fact]
        public void RepositoryPacksPassDownloadValidation()
        {
            var root = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (root != null && !Directory.Exists(Path.Combine(root.FullName, "QuickLocalization用汉化文本")))
                root = root.Parent;
            Assert.NotNull(root);
            var packs = Path.Combine(root.FullName, "QuickLocalization用汉化文本");
            foreach (DirectoryType type in Enum.GetValues(typeof(DirectoryType)))
            {
                var files = Directory.GetFiles(Path.Combine(packs, type.ToString()), "*.json", SearchOption.AllDirectories);
                Assert.NotEmpty(files);
                foreach (var file in files)
                {
                    var ex = Record.Exception(() => PackSync.ValidateContent(File.ReadAllBytes(file), type, null));
                    Assert.True(ex == null, $"{file}: {ex}");
                }
            }
        }

        [Fact]
        public void InvalidManifestsMustFailBeforeChoosingAMirror()
        {
            Assert.Throws<InvalidDataException>(() => PackSync.ParseManifest("{}"));
            Assert.Throws<InvalidDataException>(() => PackSync.ParseManifest(
                "{LocalizationList:[{target:'ok',files:['test.json']},{target:'OK',files:['test.json']}]}"));
            Assert.Throws<InvalidDataException>(() => PackSync.ParseManifest(
                "{LocalizationList:[{target:'../Mods',files:['test.json']}]}"));
        }

        [Fact]
        public void CommitProtectsEditsMadeAfterScanAndBacksUpConfirmedReplacements()
        {
            string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            var folder = Directory.CreateDirectory(Path.Combine(root, "Demo"));
            var path = Path.Combine(folder.FullName, "pack.json");
            var personal = Path.Combine(folder.FullName, "mine.json");
            var item = new DirectoryItem { Name = "Demo", ChangedFiles = { "pack.json" } };
            var payload = new Dictionary<string, byte[]> { ["pack.json"] = Encoding.UTF8.GetBytes("[]") };
            try
            {
                File.WriteAllText(personal, "my text");
                File.WriteAllText(path, "edit");
                Assert.Throws<IOException>(() => PackSync.Commit(root, item, payload));
                Assert.Equal("edit", File.ReadAllText(path));
                item.LocalFileHashes["pack.json"] = UrlBuilder.ComputeFileSha256Hex(path);
                item.CheckLocalChanges(null);
                PackSync.Commit(root, item, payload);
                Assert.Equal("edit", File.ReadAllText(Assert.Single(Directory.GetFiles(folder.FullName, "*.bak"))));
                Assert.Equal("my text", File.ReadAllText(personal));
                Assert.Equal("[]", File.ReadAllText(path));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Theory]
        [InlineData(null, DirectoryStatus.Latest)]
        [InlineData("personal edit", DirectoryStatus.Latest)]
        [InlineData("old", DirectoryStatus.HasUpdate)]
        public void OnlyUnmodifiedPreviouslySyncedFilesCanBeRemoved(string previousHash, DirectoryStatus expected)
        {
            var remote = new GitHubInfoItem
            {
                files = { "keep.json" },
                fileHashes = { ["keep.json"] = "current" }
            };
            var local = new Dictionary<string, string> { ["keep.json"] = "current", ["extra.json"] = "old" };
            var record = new DirectorySyncRecord();
            if (previousHash != null) record.FileHashes["extra.json"] = previousHash;

            var status = SyncEvaluator.EvaluateDirectoryStatus(local.Keys, local, DateTime.MinValue,
                remote, record, out var changed);

            Assert.Equal(expected, status);
            Assert.Empty(changed);
        }

        [Fact]
        public void LegacyManifestCanAddAndUpdateFilesInOnePass()
        {
            var remote = new GitHubInfoItem
            {
                files = { "existing.json", "new.json" },
                lastUpdate = "2026-01-01T00:00:00Z"
            };
            var status = SyncEvaluator.EvaluateDirectoryStatus(new[] { "existing.json" }, null,
                DateTime.MinValue, remote, null, out var changed);

            Assert.Equal(DirectoryStatus.HasUpdate, status);
            Assert.Equal(remote.files, changed);
        }

        [Theory]
        [InlineData(null, null, true)]
        [InlineData("old", null, true)]
        [InlineData("edit", null, false)]
        [InlineData(null, "edit", false)]
        public void MissingFileCannotMakeAnUnverifiedSiblingTrusted(string previous, string remoteHash, bool edited)
        {
            var remote = new GitHubInfoItem { files = { "a.json", "b.json" }, lastUpdate = "2026-01-01T00:00:00Z" };
            if (remoteHash != null)
            {
                remote.fileHashes["a.json"] = remoteHash;
                remote.fileHashes["b.json"] = "new";
            }
            var record = new DirectorySyncRecord { RemoteLastUpdateUtc = remote.GetLastUpdateUtc() };
            if (previous != null) record.FileHashes["a.json"] = previous;
            var item = new DirectoryItem
            {
                RemoteFiles = remote.files, RemoteFileHashes = remote.fileHashes,
                LocalFiles = { "a.json" }, LocalFileHashes = { ["a.json"] = "edit" }
            };
            SyncEvaluator.EvaluateDirectoryStatus(item.LocalFiles, item.LocalFileHashes, DateTime.MinValue,
                remote, record, out var changed);
            Assert.Equal("b.json", Assert.Single(changed));
            item.ChangedFiles = changed;
            item.CheckLocalChanges(record);
            Assert.Equal(edited, item.HasLocalChanges);
        }

        // 在首次哈希检查后、替换前触发外部保存，避免依赖线程时序。
        private sealed class ConcurrentSave : Dictionary<string, byte[]>, IReadOnlyDictionary<string, byte[]>
        {
            public Action<string> OnLookup;

            bool IReadOnlyDictionary<string, byte[]>.TryGetValue(string key, out byte[] value)
            {
                OnLookup(key);
                return TryGetValue(key, out value);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SavesDuringCommitSurviveReplacementOrRemoval(bool remove)
        {
            string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            string folder = Directory.CreateDirectory(Path.Combine(root, "Demo")).FullName;
            string path = Path.Combine(folder, "a.json");
            try
            {
                File.WriteAllText(path, "old");
                var item = new DirectoryItem { Name = "Demo" };
                item.LocalFileHashes["a.json"] = UrlBuilder.ComputeFileSha256Hex(path);
                var payload = new ConcurrentSave { OnLookup = _ => File.WriteAllText(path, "my edit") };
                if (remove) item.ObsoleteFiles.Add("a.json");
                else payload["a.json"] = Encoding.UTF8.GetBytes("[]");

                Assert.Throws<IOException>(() => PackSync.Commit(root, item, payload));
                Assert.Equal("my edit", File.ReadAllText(path));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void RollbackPreservesEditsToAnAlreadyWrittenFile(bool existed)
        {
            string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            string folder = Directory.CreateDirectory(Path.Combine(root, "Demo")).FullName;
            string first = Path.Combine(folder, "a.json");
            try
            {
                var item = new DirectoryItem { Name = "Demo", ObsoleteFiles = { "b.json" } };
                if (existed)
                {
                    File.WriteAllText(first, "old");
                    item.LocalFileHashes["a.json"] = UrlBuilder.ComputeFileSha256Hex(first);
                }
                var payload = new ConcurrentSave { ["a.json"] = Encoding.UTF8.GetBytes("[]") };
                payload.OnLookup = name =>
                {
                    if (name != "b.json") return;
                    File.WriteAllText(first, "my edit");
                    throw new IOException();
                };
                Assert.Throws<IOException>(() => PackSync.Commit(root, item, payload));
                Assert.Equal("my edit", File.ReadAllText(first));
                if (existed) Assert.Equal("old", File.ReadAllText(Assert.Single(Directory.GetFiles(folder, "*.bak"))));
                else Assert.Single(Directory.GetFiles(folder));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Theory]
        [InlineData("user", null, true)]
        [InlineData("user", "old", true)]
        [InlineData("old", "OLD", false)]
        [InlineData(null, "old", false)]
        public void LocalChangesRequireExplicitOverwrite(string local, string previous, bool expected)
        {
            var item = new DirectoryItem { ChangedFiles = { "test.json" } };
            if (local != null) item.LocalFileHashes["test.json"] = local;
            var record = new DirectorySyncRecord();
            if (previous != null) record.FileHashes["test.json"] = previous;
            item.CheckLocalChanges(record);
            Assert.Equal(expected, item.HasLocalChanges);
        }

        [Theory]
        [InlineData("../file.json")]
        [InlineData(@"Mod\..\file.json")]
        [InlineData(@"C:\Mods\pack.json")]
        [InlineData("//server/share/file.json")]
        [InlineData("dir /file.json")]
        [InlineData("dir./file.json")]
        [InlineData("dir/pack:alt.json")]
        [InlineData("dir/NUL.json")]
        [InlineData("dir/foo.txt")]
        public void RejectsUnsafeModPaths(string name)
        {
            Assert.Throws<InvalidDataException>(() => PackSync.ResolveJsonPath(Path.GetTempPath(), name));
        }

        [Fact]
        public void AcceptsExistingModNamesWithPunctuation()
        {
            string root = Path.GetTempPath();
            string file = PackSync.ResolveJsonPath(root, @"中文 (Fix)&B\Localization/pack.json");
            Assert.Equal(Path.Combine(root, "中文 (Fix)&B", "Localization", "pack.json"), file);
        }

        [Theory]
        [InlineData("..", "test.json")]
        [InlineData("C:mod", "test.json")]
        [InlineData("ttt", "../test.json")]
        [InlineData("ttt", "test.dll")]
        [InlineData("ttt", "sub/test.json")]
        public void RejectsUnsafeManifestPaths(string target, string file)
        {
            Assert.Throws<InvalidDataException>(() => PackSync.ValidateNames(target, new[] { file }, null));
        }

        [Fact]
        public void RejectsDuplicateNamesAndIncompleteHashLists()
        {
            var hashes = new Dictionary<string, string> { ["a.json"] = new string('a', 64) };
            Assert.Throws<InvalidDataException>(() => PackSync.ValidateNames("Mod", new[] { "a.json", "A.json" }, null));
            Assert.Throws<InvalidDataException>(() => PackSync.ValidateNames("Mod", new[] { "a.json", "b.json" }, hashes));
        }

        [Fact]
        public void ChecksumIncludesBomAndExactNewlines()
        {
            byte[] content = Encoding.UTF8.GetBytes("[\r\n// 注释\r\n{\"Key\":\"k\",\"zhCN\":\"汉化\"},]");
            byte[] withBom = Encoding.UTF8.GetPreamble().Concat(content).ToArray();
            string expected = UrlBuilder.ComputeSha256Hex(withBom);
            Assert.Throws<InvalidDataException>(() => PackSync.ValidateContent(content, DirectoryType.Localization, expected));
            PackSync.ValidateContent(withBom, DirectoryType.Localization, expected);
            PackSync.ValidateContent(Encoding.UTF8.GetBytes("[]"), DirectoryType.Localization, null);
        }

        [Theory]
        [InlineData("null", DirectoryType.Localization)]
        [InlineData("{\"error\":\"stale\"}", DirectoryType.Localization)]
        [InlineData("[{}]", DirectoryType.Localization)]
        [InlineData("[]", DirectoryType.TTTLocalization)]
        [InlineData("{\"error\":\"stale\"}", DirectoryType.TTTLocalization)]
        [InlineData("[{\"Key\":\"  \"}]", DirectoryType.Localization)]
        [InlineData("[{\"Key\":\"test\",\"zhCN\":{}}]", DirectoryType.Localization)]
        [InlineData("[{\"Key\":\"test\",\"zhCN\":false}]", DirectoryType.Localization)]
        [InlineData("{\"ModPath\":\"../bad.json\",\"LocalizedStrings\":[]}", DirectoryType.TTTLocalization)]
        [InlineData("{\"ModPath\":123,\"LocalizedStrings\":[]}", DirectoryType.TTTLocalization)]
        public void RejectsValidJsonWithoutPackStructure(string response, DirectoryType type)
        {
            Assert.Throws<InvalidDataException>(() => PackSync.ValidateContent(Encoding.UTF8.GetBytes(response), type, null));
        }

        [Fact]
        public void CommitRollsBackIfALaterFileCannotBeWritten()
        {
            var item = new DirectoryItem { Name = "Demo", RemoteFiles = { "one.json", "two.json" } };
            string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            string folder = Directory.CreateDirectory(Path.Combine(root, item.Name)).FullName;
            string first = Path.Combine(folder, "one.json");
            string second = Path.Combine(folder, "two.json");
            try
            {
                File.WriteAllText(first, "original");
                item.LocalFileHashes["one.json"] = UrlBuilder.ComputeFileSha256Hex(first);
                Directory.CreateDirectory(second);
                var payload = item.RemoteFiles.ToDictionary(f => f, f => Encoding.UTF8.GetBytes("[]"));
                Assert.ThrowsAny<IOException>(() => PackSync.Commit(root, item, payload));
                Assert.Equal("original", File.ReadAllText(first));
                Assert.Single(Directory.GetFiles(folder));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }
    }
}
