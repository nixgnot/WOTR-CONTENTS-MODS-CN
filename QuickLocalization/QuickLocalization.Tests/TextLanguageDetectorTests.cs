using QuickLocalization.Core;
using Xunit;

namespace QuickLocalization.Tests
{
    public class TextLanguageDetectorTests
    {
        [Theory]
        [InlineData("Student Of Nethys", true)]
        [InlineData("By studying the teachings of Nethys, your spells gain +2 DC.", true)]
        [InlineData("{g|Encyclopedia:Spell_Resistance}Spell Resistance{/g}: yes", true)]
        [InlineData("<b>Benefit:</b> Gain +1 bonus to attack rolls.", true)]
        [InlineData("{g|Encyclopedia:Attack}Attack{/g}", true)]
        public void DetectsRealEnglishText(string text, bool expected)
        {
            Assert.Equal(expected, TextLanguageDetector.IsLikelyUntranslatedEnglish(text));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("漫游者和其宠物以致命的精确性进行狩猎。")]
        [InlineData("{g|Encyclopedia:Spell_Resistance}法术抗力{/g}：可")]
        [InlineData("<color=#00FF00>已汉化文本</color>")]
        [InlineData("StudentOfNethys（耐瑟斯学者）")]
        [InlineData("3e93234d65a54d6f8c70ed91092de3f6")]
        [InlineData("1d6+2")]
        [InlineData("DC 15")]
        [InlineData("HP 100 / MP 50")]
        [InlineData("III")]
        [InlineData("Buff_Internal_Key")]
        [InlineData("MagicMissile.Name")]
        [InlineData("{0} / {1}")]
        public void ExcludesChineseTagsIdsAndGameTokens(string text)
        {
            Assert.False(TextLanguageDetector.IsLikelyUntranslatedEnglish(text));
        }
    }
}
