using Caxadia.Application.Common;
using Caxadia.Domain;

namespace Caxadia.Tests.Platform;

public sealed class TextRulesTests
{
    [Theory]
    [InlineData("short", 10, "short")]
    [InlineData("abcdef", 3, "abc")]
    [InlineData("ab\U0001F600cd", 3, "ab")]
    [InlineData("ab\U0001F600cd", 4, "ab\U0001F600")]
    [InlineData("\U0001F600", 1, "")]
    public void CutNeverSplitsASurrogatePair(string value, int length, string expected) =>
        Assert.Equal(expected, TextRules.Cut(value, length));

    [Fact]
    public void ATextIsMeasuredInCharactersAsPeopleSeeThem()
    {
        var family = "\U0001F468\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466";   // one, of 11 UTF-16 units
        Assert.Equal(500, new System.Globalization.StringInfo(Rules.Text(string.Concat(Enumerable.Repeat(family, 500)), 1, 500, "Body")).LengthInTextElements);
        Assert.Equal(400, Assert.Throws<RuleException>(() => Rules.Text(string.Concat(Enumerable.Repeat(family, 501)), 1, 500, "Body")).Status);
    }

    [Fact]
    public void ATextKeepsOnlyWhatCanBeShownAndOneKindOfLineEnd()
    {
        Assert.Equal("One\nTwo\nThree\n\nFour\tfive", Rules.Text(" One\r\nTwo\rThree\u2028\nFour\tfi\0ve\u0001\uFFFF\u009F ", 1, 500, "Body"));
        Assert.Equal("\U0001F468\u200D\U0001F469", Rules.Clean("\U0001F468\u200D\U0001F469"));
        Assert.Equal(400, Assert.Throws<RuleException>(() => Rules.Text("\u0001\u0002", 1, 500, "Body")).Status);   // Nothing is left
        Assert.Null(Rules.Clean(null));
    }
}
