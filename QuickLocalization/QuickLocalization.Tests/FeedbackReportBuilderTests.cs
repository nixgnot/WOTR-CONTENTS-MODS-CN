using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using QuickLocalization.Core;
using Xunit;

namespace QuickLocalization.Tests
{
    public class FeedbackReportBuilderTests
    {
        [Fact]
        public void BuildMarkdownSummary_IncludesUntranslatedAndRepoAvailableMods()
        {
            var data = new FeedbackReportData
            {
                GeneratedAtUtc = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc),
                GameVersion = "2.7.0x",
                QuickLocalizationVersion = "1.5.0",
                CurrentLocale = "zhCN",
                Mods = new List<ModAuditReportItem>
                {
                    new ModAuditReportItem
                    {
                        Mod = new InstalledModDescriptor
                        {
                            Id = "PrestigePlus",
                            DisplayName = "Prestige Plus",
                            Version = "1.2.3",
                            HomePage = "https://github.com/example/PrestigePlus",
                            Kind = InstalledModKind.UMM
                        },
                        Status = ModLocalizationStatus.Untranslated,
                        TotalEntries = 500,
                        TranslatedEntries = 0,
                        UntranslatedEntries = 500,
                        RuntimeCapturedCount = 3,
                        SampleUntranslated = new List<CapturedUntranslatedEntry>
                        {
                            new CapturedUntranslatedEntry { Key = "PP.Feat1.Name", SourceText = "Shadow Dancer" }
                        }
                    },
                    new ModAuditReportItem
                    {
                        Mod = new InstalledModDescriptor
                        {
                            Id = "ToyBox",
                            DisplayName = "ToyBox",
                            Version = "1.6.0",
                            Kind = InstalledModKind.UMM
                        },
                        Status = ModLocalizationStatus.NoGameText
                    }
                }
            };

            string md = FeedbackReportBuilder.BuildMarkdownSummary(data);
            Assert.Contains("Prestige Plus (`PrestigePlus`)", md);
            Assert.Contains("500 / 500", md);
            Assert.Contains("PP.Feat1.Name", md);
            Assert.DoesNotContain("ToyBox", md);
        }

        [Fact]
        public void BuildMultiLocaleTemplateJson_GeneratesValidParsableJsonWithDeduplication()
        {
            var entries = new[]
            {
                new CapturedUntranslatedEntry { Key = "k1", SourceText = "Line 1\n\"Quoted\"" },
                new CapturedUntranslatedEntry { Key = "k1", SourceText = "Duplicate should be ignored" },
                new CapturedUntranslatedEntry { Key = "k2", SourceText = "Another\\Path" }
            };

            string json = FeedbackReportBuilder.BuildMultiLocaleTemplateJson(entries);
            var serializer = new JavaScriptSerializer();
            var parsed = serializer.Deserialize<List<Dictionary<string, object>>>(json);

            Assert.Equal(2, parsed.Count);
            Assert.Equal("k1", parsed[0]["Key"]);
            Assert.Equal("Line 1\n\"Quoted\"", parsed[0]["enGB"]);
            Assert.Equal("", parsed[0]["zhCN"]);
            Assert.Equal(false, parsed[0]["ProcessTemplates"]);
        }
    }
}
