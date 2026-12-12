using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using QuickLocalization.Core;
using Xunit;

namespace QuickLocalization.Tests
{
    public class TttMergeEngineTests
    {
        private class TestStandardEntry : IStandardLocaleEntry
        {
            public string Key { get; set; }
            public string ZhCn { get; set; }
        }

        private class TestTttEntry : ITttLocaleEntry<TestTttEntry>
        {
            public string Source;
            public string Key { get; set; }
            public string SimpleName { get; set; }
            public string ZhCn { get; set; }

            public TestTttEntry CloneEntry() => new TestTttEntry
            {
                Key = Key,
                SimpleName = SimpleName,
                ZhCn = ZhCn
            };
        }

        [Fact]
        public void DeduplicateStandard_HandlesNullEmptyAndDuplicates()
        {
            Assert.Empty(TttMergeEngine.DeduplicateStandard<TestStandardEntry>(null, out _));

            var entries = new List<TestStandardEntry>
            {
                null,
                new TestStandardEntry { Key = "", ZhCn = "空" },
                new TestStandardEntry { Key = "k1", ZhCn = "旧" },
                new TestStandardEntry { Key = "k1", ZhCn = "新" },
                new TestStandardEntry { Key = "k2", ZhCn = "二" }
            };

            var res = TttMergeEngine.DeduplicateStandard(entries, out var warnings);
            Assert.Equal(2, res.Count);
            Assert.Equal("新", res.First(x => x.Key == "k1").ZhCn);
            Assert.Equal("二", res.First(x => x.Key == "k2").ZhCn);
            Assert.Equal(3, warnings.Count);
        }

        [Fact]
        public void DeduplicateTtt_SameSimpleNameSameTranslation_MergesSilentlyWithoutWarnings()
        {
            var entries = new List<TestTttEntry>
            {
                new TestTttEntry { Key = "k1", SimpleName = "Spell.Name", ZhCn = "魔法飞弹" },
                new TestTttEntry { Key = "k2", SimpleName = "Spell.Name", ZhCn = "魔法飞弹" },
                new TestTttEntry { Key = "k3", SimpleName = null, ZhCn = "无SimpleName" }
            };

            var res = TttMergeEngine.DeduplicateTtt(entries, out var warnings);
            Assert.Equal(2, res.Count);
            Assert.Equal("k1", res[0].Key);
            Assert.Equal("k3", res[1].Key);
            Assert.Empty(warnings);
        }

        [Fact]
        public void DeduplicateTtt_SameSimpleNameDistinctTranslations_PreservesAllByDetachingSimpleName()
        {
            // 类似 ExpandedContent 中 35 个不同单位都用 (SharedStringAsset)LocalizedName 的情况
            var entries = new List<TestTttEntry>
            {
                new TestTttEntry { Key = "k1", SimpleName = "(SharedStringAsset)LocalizedName", ZhCn = "召唤灰熊" },
                new TestTttEntry { Key = "k2", SimpleName = "(SharedStringAsset)LocalizedName", ZhCn = "暴君蜘蛛" },
                new TestTttEntry { Key = "k3", SimpleName = "(SharedStringAsset)LocalizedName", ZhCn = "巨苍蝇" }
            };

            var res = TttMergeEngine.DeduplicateTtt(entries, out var warnings);
            Assert.Equal(3, res.Count);
            Assert.Empty(warnings);
            Assert.All(res, e => Assert.Null(e.SimpleName));
            Assert.Equal("召唤灰熊", res.First(x => x.Key == "k1").ZhCn);
            Assert.Equal("暴君蜘蛛", res.First(x => x.Key == "k2").ZhCn);
            Assert.Equal("巨苍蝇", res.First(x => x.Key == "k3").ZhCn);
        }

        [Fact]
        public void DeduplicateTtt_SameKeyDifferentTranslations_KeepsLatestWithSingleWarning()
        {
            var entries = new List<TestTttEntry>
            {
                new TestTttEntry { Key = "k1", SimpleName = "Spell.Name", ZhCn = "初版" },
                new TestTttEntry { Key = "k1", SimpleName = "Spell.Name", ZhCn = "修订版" }
            };

            var res = TttMergeEngine.DeduplicateTtt(entries, out var warnings);
            Assert.Single(res);
            Assert.Equal("修订版", res[0].ZhCn);
            Assert.Single(warnings);
        }

        [Fact]
        public void RemapTttKeys_NullSafeAndMapsAllMatchingKeysLinearly()
        {
            var pack = new List<TestTttEntry>
            {
                new TestTttEntry { Key = "old_1", SimpleName = "MagicMissile.Name", ZhCn = "魔法飞弹" },
                new TestTttEntry { Key = "keep_direct", SimpleName = null, ZhCn = "直接保留" },
                new TestTttEntry { Key = "unmatched", SimpleName = "Missing.Name", ZhCn = "未命中保留" }
            };

            var raw = new List<TestTttEntry>
            {
                null,
                new TestTttEntry { Key = "new_1", SimpleName = null },
                new TestTttEntry { Key = "new_2", SimpleName = "MagicMissile.Name" },
                new TestTttEntry { Key = "new_3", SimpleName = "MagicMissile.Name" }
            };

            var mapped = TttMergeEngine.RemapTttKeys(pack, raw);
            Assert.Equal(4, mapped.Count);
            Assert.Equal("new_2", mapped[0].Key);
            Assert.Equal("魔法飞弹", mapped[0].ZhCn);
            Assert.Equal("new_3", mapped[1].Key);
            Assert.Equal("魔法飞弹", mapped[1].ZhCn);
            Assert.Equal("keep_direct", mapped[2].Key);
            Assert.Equal("unmatched", mapped[3].Key);
        }

        [Fact]
        public void RemapTttKeys_DialogueWithSharedNamesMatchesSourceAndPrefersDirectKeys()
        {
            var pack = new[]
            {
                new TestTttEntry { Key = "old", SimpleName = "Banter", Source = "Hello", ZhCn = "你好" },
                new TestTttEntry { Key = "b", SimpleName = "OldName", Source = "Goodbye", ZhCn = "再见" },
            };
            var raw = new[]
            {
                new TestTttEntry { Key = "a", SimpleName = "Banter", Source = "Hello" },
                new TestTttEntry { Key = "b", SimpleName = "Banter", Source = "Goodbye" },
                new TestTttEntry { Key = "c", SimpleName = "Banter", Source = "New dialogue" },
                new TestTttEntry { Key = "d", SimpleName = "Banter", Source = "Hello" }
            };
            var mapped = TttMergeEngine.RemapTttKeys(pack, raw, e => e.Source).ToDictionary(r => r.Key);
            Assert.Equal(3, mapped.Count);
            Assert.Equal("你好", mapped["a"].ZhCn);
            Assert.Equal("再见", mapped["b"].ZhCn);
            Assert.Equal("你好", mapped["d"].ZhCn);
        }

        [Fact]
        public void NoModPathPreservesEveryDirectKeyWithSameNameAndText()
        {
            var entries = new[]
            {
                new TestTttEntry { Key = "a", SimpleName = "Name", ZhCn = "召唤" },
                new TestTttEntry { Key = "b", SimpleName = "Name", ZhCn = "召唤" }
            };
            Assert.Equal(2, TttMergeEngine.DeduplicateTtt(entries, out _, remapByName: false).Count);
        }

        [Fact]
        public void RemapTttKeys_LargeScale_CompletesQuickly()
        {
            const int count = 15000;
            var pack = new List<TestTttEntry>(count);
            var raw = new List<TestTttEntry>(count);
            for (int i = 0; i < count; i++)
            {
                pack.Add(new TestTttEntry { Key = $"old_{i}", SimpleName = $"Item_{i}.Name", ZhCn = $"中文_{i}" });
                raw.Add(new TestTttEntry { Key = $"new_{i}", SimpleName = $"Item_{i}.Name" });
            }

            var sw = Stopwatch.StartNew();
            var mapped = TttMergeEngine.RemapTttKeys(pack, raw);
            sw.Stop();

            Assert.Equal(count, mapped.Count);
            Assert.Equal("new_14999", mapped[count - 1].Key);
            Assert.True(sw.ElapsedMilliseconds < 1500, $"Expected O(N+M) remap under 1500ms, took {sw.ElapsedMilliseconds}ms");
        }
    }
}
