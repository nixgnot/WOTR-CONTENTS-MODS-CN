using System;
using System.Collections.Generic;
using QuickLocalization.Core;
using Xunit;

namespace QuickLocalization.Tests
{
    public class UrlAndSyncTests
    {
        [Theory]
        [InlineData(
            "https://raw.githubusercontent.com/nixgnot/WOTR-CONTENTS-MODS-CN/main",
            "QuickLocalization用汉化文本/Localization/Cowboys&Demons/Cowboys&Demons.json",
            "https://raw.githubusercontent.com/nixgnot/WOTR-CONTENTS-MODS-CN/main/QuickLocalization%E7%94%A8%E6%B1%89%E5%8C%96%E6%96%87%E6%9C%AC/Localization/Cowboys%26Demons/Cowboys%26Demons.json")]
        [InlineData(
            "https://cdn.jsdelivr.net/gh/nixgnot/WOTR-CONTENTS-MODS-CN@main/",
            "QuickLocalization用汉化文本/Localization/Nine Swords/Nine Swords.json",
            "https://cdn.jsdelivr.net/gh/nixgnot/WOTR-CONTENTS-MODS-CN@main/QuickLocalization%E7%94%A8%E6%B1%89%E5%8C%96%E6%96%87%E6%9C%AC/Localization/Nine%20Swords/Nine%20Swords.json")]
        [InlineData(
            "https://raw.githubusercontent.com/nixgnot/WOTR-CONTENTS-MODS-CN/main",
            "QuickLocalization用汉化文本/TTTLocalization/ExpandedContent(Fix)/ExpandedContent(Fix).json",
            "https://raw.githubusercontent.com/nixgnot/WOTR-CONTENTS-MODS-CN/main/QuickLocalization%E7%94%A8%E6%B1%89%E5%8C%96%E6%96%87%E6%9C%AC/TTTLocalization/ExpandedContent%28Fix%29/ExpandedContent%28Fix%29.json")]
        public void BuildRawUrl_EscapesSpecialCharsPerSegment(string baseUrl, string relPath, string expected)
        {
            Assert.Equal(expected, UrlBuilder.BuildRawUrl(baseUrl, relPath));
        }

        [Fact]
        public void DirectoryKey_SeparatesSameNamedLocalizationAndTttDirectories()
        {
            var loc = new DirectoryKey(DirectoryType.Localization, "SameMod");
            var ttt = new DirectoryKey(DirectoryType.TTTLocalization, "SameMod");
            var locUpper = new DirectoryKey(DirectoryType.Localization, "samemod");

            Assert.NotEqual(loc, ttt);
            Assert.Equal(loc, locUpper);

            var dict = new Dictionary<DirectoryKey, string>
            {
                [loc] = "regular",
                [ttt] = "ttt"
            };

            Assert.Equal(2, dict.Count);
            Assert.Equal("regular", dict[locUpper]);
            Assert.Equal("ttt", dict[ttt]);
        }

        [Fact]
        public void SyncEvaluator_DetectsUpdateViaSha256EvenWhenLocalFileTimeIsNewer()
        {
            var remote = new GitHubInfoItem
            {
                target = "WorldCrawl",
                files = new List<string> { "WorldCrawl.json" },
                lastUpdate = "2025-01-01T00:00:00Z",
                fileHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["WorldCrawl.json"] = "aaaa1111"
                }
            };

            var localFiles = new[] { "WorldCrawl.json" };
            var localHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["WorldCrawl.json"] = "bbbb2222"
            };

            // 即使本地文件时间戳是 2026 年（例如用户刚解压），SHA256 不同依然能检出更新
            var status = SyncEvaluator.EvaluateDirectoryStatus(
                localFiles,
                localHashes,
                new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
                remote,
                syncRecord: null,
                out var changedFiles);

            Assert.Equal(DirectoryStatus.HasUpdate, status);
            Assert.Single(changedFiles);
            Assert.Equal("WorldCrawl.json", changedFiles[0]);
        }

        [Fact]
        public void SyncEvaluator_ReportsLatestWhenHashesMatch()
        {
            var remote = new GitHubInfoItem
            {
                target = "WorldCrawl",
                files = new List<string> { "WorldCrawl.json" },
                fileHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["WorldCrawl.json"] = "abcdef123456"
                }
            };

            var status = SyncEvaluator.EvaluateDirectoryStatus(
                new[] { "WorldCrawl.json" },
                new Dictionary<string, string> { ["WorldCrawl.json"] = "ABCDEF123456" },
                DateTime.MinValue,
                remote,
                syncRecord: null,
                out var changedFiles);

            Assert.Equal(DirectoryStatus.Latest, status);
            Assert.Empty(changedFiles);
        }

        [Fact]
        public void GitHubInfoItem_NormalizesTimezoneOffsetsToUtc()
        {
            var itemPlus8 = new GitHubInfoItem { lastUpdate = "2025-08-27T08:47:49+08:00" };
            var itemUtc = new GitHubInfoItem { lastUpdate = "2025-08-27T00:47:49Z" };

            Assert.Equal(itemUtc.GetLastUpdateUtc(), itemPlus8.GetLastUpdateUtc());
            Assert.Equal(DateTimeKind.Utc, itemPlus8.GetLastUpdateUtc().Kind);
        }

        [Fact]
        public void ModVersionComparer_MatchesModFinderRules()
        {
            Assert.True(ModVersionComparer.IsNewer("v1.5.0", "1.4.0"));
            Assert.True(ModVersionComparer.IsNewer("1.5.1", "v1.5.0"));
            Assert.True(ModVersionComparer.IsNewer("1.5.0a", "1.5.0"));
            Assert.False(ModVersionComparer.IsNewer("v1.5.0", "1.5.0"));
        }
    }
}
