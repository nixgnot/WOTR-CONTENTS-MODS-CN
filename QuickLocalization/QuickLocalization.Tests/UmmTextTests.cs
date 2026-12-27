using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using QuickLocalization.Core;
using Xunit;

namespace QuickLocalization.Tests
{
    public class UmmTextTests
    {
        [Fact]
        public void SharedLabelsAreScopedAndUserMarkupIsPreserved()
        {
            var packs = UmmText.Index(new Dictionary<string, string>
            {
                ["UMM/A/Rules"] = "规则", ["UMM/B/Rules"] = "房规",
                ["UMM/A/Uses: {0}/{1}"] = "次数：{0}/{1}", ["UMM/A/Uses: 2/3"] = "特例",
                ["UMM/broken"] = "忽略", ["Rules"] = "普通文本"
            });
            Assert.Equal(2, packs.Count);
            Assert.Equal("房规", packs["B"].Translate("Rules"));
            var a = packs["a"];
            Assert.Equal("<b><color=orange><b>规则</b></color></b>", a.Translate("<b><color=orange><b>Rules</b></color></b>"));
            Assert.Equal("次数：-2.5/10", a.Translate("Uses: -2.5/10"));
            Assert.Equal("特例", a.Translate("Uses: 2/3"));
            var found = new List<string>();
            Assert.Equal("<b>Unchanged</b>", a.Translate("<b>Unchanged</b>", found.Add));
            Assert.Equal(new[] { "Unchanged" }, found);
            Assert.Null(a.Translate(null));
            Assert.Equal("<b>Rules", a.Translate("<b>Rules"));
        }

        [Fact]
        public void CurrentReworksRulesOverrideOutdatedMenuHints()
        {
            var root = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (root != null && !Directory.Exists(Path.Combine(root.FullName, "QuickLocalization用汉化文本")))
                root = root.Parent;
            var folder = Path.Combine(root.FullName, "QuickLocalization用汉化文本", "TTTLocalization");
            var rows = Directory.GetFiles(folder, "UMMLocalization.json", SearchOption.AllDirectories)
                .SelectMany(path => JObject.Parse(File.ReadAllText(path))["LocalizedStrings"])
                .ToDictionary(row => (string)row["Key"], row => (string)row["zhCN"]);
            var packs = UmmText.Index(rows);
            var reworks = packs["TabletopTweaks-Reworks"];
            Assert.Equal("<b>神话能力</b>", reworks.Translate("<b>Mythic Abiltiies</b>"));
            Assert.Contains("4、3、2", reworks.Translate("Now grants two bonus casts instead of four."));
            Assert.Contains("8分钟", reworks.Translate("Now extends spells that last 10+ minutes instead of 5+ minutes."));
            Assert.Contains("3d10", reworks.Translate("Rework of Mythic Improved Critical to double the amount of weapon dice rolled on critical hit."));
            Assert.Equal("规则修复", packs["TabletopTweaks-Base"].Translate("Fixes"));
            Assert.Equal("夹击角度", packs["TabletopTweaks-Flanking"].Translate("Flanking Angle"));
            foreach (var row in rows)
            {
                string[] parts = row.Key.Split(new[] { '/' }, 3);
                Assert.False(string.IsNullOrWhiteSpace(row.Value));
                Assert.Equal("<color=#00ff00ff>" + row.Value + "</color>",
                    packs[parts[1]].Translate("<color=#00ff00ff>" + parts[2] + "</color>"));
            }
        }
    }
}
