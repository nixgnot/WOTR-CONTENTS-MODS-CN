using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using QuickLocalization.Core;
using Xunit;

namespace QuickLocalization.Tests
{
    public class AuditTests
    {
        [Fact]
        public void FullTemplateIncludesAllMissingAndRuntimeOnlyKeysButNotResolvedCaptures()
        {
            var mod = new InstalledModDescriptor { Id = "Demo" };
            var source = Enumerable.Range(1, 75).ToDictionary(i => "k" + i, i => ("Missing name " + i, false));
            var active = new Dictionary<string, string> { ["k1"] = "技能", ["k2"] = "", ["k3"] = "Visible name" };
            var captures = new[] { "k1", "k3", "runtime" }
                .Select(key => new CapturedUntranslatedEntry { Key = key, SourceText = "Old text", ModId = mod.Id }).ToList();
            var report = TranslationAudit.Evaluate(mod, source, active, captures, null);

            Assert.Equal(ModLocalizationStatus.PartiallyLocalized, report.Status);
            Assert.Equal(76, report.TotalEntries);
            Assert.Equal(1, report.TranslatedEntries);
            Assert.Equal(75, report.UntranslatedEntries);
            Assert.Equal(2, report.RuntimeCapturedCount);
            var rows = JArray.Parse(FeedbackReportBuilder.BuildMultiLocaleTemplateJson(report.SampleUntranslated));
            Assert.Equal(75, rows.Count);
            Assert.DoesNotContain(rows, row => (string)row["Key"] == "k1");
            Assert.Contains(rows, row => (string)row["Key"] == "runtime");
            Assert.Contains(rows, row => (string)row["enGB"] == "Visible name");
        }

        [Fact]
        public void NeutralIdsAndNumbersDoNotCountAsChinese()
        {
            var input = new Dictionary<string, (string, bool)>
            {
                ["id"] = ("Weapon.Internal_Key", false), ["n"] = ("+2", false),
                ["a"] = ("Missing translation", false)
            };
            var report = TranslationAudit.Evaluate(new InstalledModDescriptor(), input,
                new Dictionary<string, string>(), null, null);
            Assert.Equal(ModLocalizationStatus.Untranslated, report.Status);
            Assert.Equal(1, report.TotalEntries);
            Assert.Equal(0, report.TranslatedEntries);
        }

        [Fact]
        public void BothDictionaryAndListFormatsRespectRealChineseAndIgnoreNonLocalizationFiles()
        {
            var data = new Dictionary<string, (string SourceText, bool BuiltinZhCn)>();
            TranslationAudit.Read(new StringReader("{strings:{a:'中文', b:'Untranslated name'}}"), true, data);
            TranslationAudit.Read(new StringReader("{strings:[{Key:'a',Value:'Source name'}]}"), false, data);
            TranslationAudit.Read(new StringReader("[{Key:'c',zhCN:'English text',enGB:'English text'}]"), false, data);
            TranslationAudit.Read(new StringReader("{LocalizedStrings:[{Key:'d',zhCN:'技能',enGB:'Skill'}]}"), false, data);
            TranslationAudit.Read(new StringReader("{Author:'Some Mod'}"), false, data);
            Assert.Equal(4, data.Count);
            Assert.Equal(("Source name", true), data["a"]);
            Assert.False(data["b"].BuiltinZhCn);
            Assert.False(data["c"].BuiltinZhCn);
            Assert.True(data["d"].BuiltinZhCn);
        }

        [Theory]
        [InlineData("[unknown key: NoKey]", false)]
        [InlineData("Hello.", true)]
        [InlineData("Abilities\nSpells", true)]
        [InlineData("SpellResistanceFeature", false)]
        [InlineData("{name} {race}", false)]
        public void DetectsVisibleEnglishOnly(string text, bool expected)
        {
            Assert.Equal(expected, TextLanguageDetector.IsLikelyUntranslatedEnglish(text));
        }
    }
}
