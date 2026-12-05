using System.Collections.Generic;
using QuickLocalization.Core;
using Xunit;

namespace QuickLocalization.Tests
{
    public class ModMatchingEngineTests
    {
        private static List<RemotePackMatchInput> CreateSamplePacks()
        {
            return new List<RemotePackMatchInput>
            {
                new RemotePackMatchInput
                {
                    Type = DirectoryType.Localization,
                    TargetName = "Nine Swords",
                    Status = DirectoryStatus.Latest
                },
                new RemotePackMatchInput
                {
                    Type = DirectoryType.TTTLocalization,
                    TargetName = "TTT-Base(Fix)",
                    ModIds = new List<string> { "TabletopTweaks-Base" },
                    Status = DirectoryStatus.HasUpdate
                },
                new RemotePackMatchInput
                {
                    Type = DirectoryType.TTTLocalization,
                    TargetName = "ExpandedContent(Fix)",
                    ModIds = new List<string> { "ExpandedContent" },
                    Status = DirectoryStatus.NotDownloaded
                },
                new RemotePackMatchInput
                {
                    Type = DirectoryType.Localization,
                    TargetName = "DragonFix",
                    Status = DirectoryStatus.Latest
                }
            };
        }

        [Theory]
        [InlineData("VoidHeadWOTRNineSwords", "VoidHeadWOTRNineSwords", "Nine Swords")]
        [InlineData("TabletopTweaks-Base", "TabletopTweaks-Base", "TTT-Base(Fix)")]
        [InlineData("ExpandedContent", "ExpandedContent", "ExpandedContent(Fix)")]
        [InlineData("DragonFixes", "DragonFixes", "DragonFix")]
        public void MatchesKnownModAliasesAndModIds(string id, string folder, string expectedTarget)
        {
            var mod = new InstalledModDescriptor
            {
                Id = id,
                FolderName = folder,
                DisplayName = id,
                Kind = InstalledModKind.UMM
            };

            var match = ModMatchingEngine.FindMatchingPack(mod, CreateSamplePacks());
            Assert.NotNull(match);
            Assert.Equal(expectedTarget, match.TargetName);
        }

        [Fact]
        public void ReturnsNullForUnmatchedMod()
        {
            var mod = new InstalledModDescriptor
            {
                Id = "WrathEnemyEvolution",
                FolderName = "WrathEnemyEvolution",
                DisplayName = "WrathEnemyEvolution",
                Kind = InstalledModKind.UMM
            };

            Assert.Null(ModMatchingEngine.FindMatchingPack(mod, CreateSamplePacks()));
        }
    }
}
