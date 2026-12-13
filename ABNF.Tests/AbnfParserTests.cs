using System.Numerics;
using Xunit;

namespace Abnf.Tests;

public class AbnfParserTests
{
    [Theory]
    [InlineData("\n")]
    [InlineData("\n \t; comment\r\n\n")]
    public void ParsesBlankAndCommentLines(string source) {
        Assert.Empty(AbnfParser.Parse(source));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void ParsesFinalRuleWithOrWithoutLineEnding(string lineEnding) {
        var rule = Assert.Single(AbnfParser.Parse("Item-2 = ALPHA-1 ; final rule" + lineEnding));

        Assert.Equal("Item-2", rule.Name);
        Assert.False(rule.IsIncremental);
        Assert.Equal(new AbnfReference("ALPHA-1"), rule.Expression);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void ParsesFoldedRulesAndIncrementalAlternatives(string newline) {
        var source = string.Join(newline, "; heading", "word = DIGIT ; first",
            "\t/ ALPHA", "WORD =/ SP");
        var rules = AbnfParser.Parse(source);
        Assert.Equal(2, rules.Count);
        Assert.False(rules[0].IsIncremental);
        var choices = Assert.IsType<AbnfAlternation>(rules[0].Expression).Alternatives;
        Assert.Equal(2, choices.Count);
        Assert.Equal("DIGIT", Assert.IsType<AbnfReference>(choices[0]).Name);
        Assert.Equal("ALPHA", Assert.IsType<AbnfReference>(choices[1]).Name);
        Assert.Equal("WORD", rules[1].Name);
        Assert.True(rules[1].IsIncremental);
        Assert.Equal("SP", Assert.IsType<AbnfReference>(rules[1].Expression).Name);
    }

    [Fact]
    public void ParsesLiteralsAndProse() {
        var rule = AbnfParser.Parse(""""item = "" %I"a;b" %s"AbC" <a;b>"""").Single();
        var elements = Assert.IsType<AbnfConcatenation>(rule.Expression).Elements;
        Assert.Equal(4, elements.Count);
        Assert.Equal(new AbnfLiteral("", false), Assert.IsType<AbnfLiteral>(elements[0]));
        Assert.Equal(new AbnfLiteral("a;b", false), Assert.IsType<AbnfLiteral>(elements[1]));
        Assert.Equal(new AbnfLiteral("AbC", true), Assert.IsType<AbnfLiteral>(elements[2]));
        Assert.Equal("a;b", Assert.IsType<AbnfProse>(elements[3]).Value);
    }

    [Fact]
    public void ParsesMaximumNestingOfGroupsAndOptions() {
        const int pairCount = 128;
        var opening = string.Concat(Enumerable.Repeat("([", pairCount));
        var closing = string.Concat(Enumerable.Repeat("])", pairCount));
        var expression = Assert.Single(AbnfParser.Parse($"item = {opening}DIGIT{closing}")).Expression;

        for (var i = 0; i < pairCount; i++) {
            var group = Assert.IsType<AbnfGroup>(expression);
            expression = Assert.IsType<AbnfOption>(group.Expression).Expression;
        }

        Assert.Equal(new AbnfReference("DIGIT"), expression);
    }

    [Fact]
    public void ParsesNumericalTerminals() {
        var rule = AbnfParser.Parse("item = %B10.11 %d9999999999999999999999999 %x30-39").Single();
        var elements = Assert.IsType<AbnfConcatenation>(rule.Expression).Elements;
        Assert.Equal(3, elements.Count);

        var binary = Assert.IsType<AbnfNumeric>(elements[0]);
        Assert.Equal(2, binary.Radix);
        Assert.Equal(2, binary.Values.Count);
        Assert.Equal(new BigInteger(2), binary.Values[0]);
        Assert.Equal(new BigInteger(3), binary.Values[1]);
        Assert.Null(binary.RangeEnd);

        var number = Assert.IsType<AbnfNumeric>(elements[1]);
        Assert.Equal(10, number.Radix);
        Assert.Equal(BigInteger.Parse("9999999999999999999999999"), number.Values.Single());

        var range = Assert.IsType<AbnfNumeric>(elements[2]);
        Assert.Equal(16, range.Radix);
        Assert.Equal(new BigInteger(0x30), range.Values.Single());
        Assert.Equal<BigInteger?>(0x39, range.RangeEnd);
    }

    [Fact]
    public void ParsesOperatorPrecedence() {
        var rule = AbnfParser.Parse("""word = 1*3(ALPHA / DIGIT) ["-"] / "?" """).Single();
        Assert.Equal("word", rule.Name);
        var alternatives = Assert.IsType<AbnfAlternation>(rule.Expression).Alternatives;
        Assert.Equal(2, alternatives.Count);

        var elements = Assert.IsType<AbnfConcatenation>(alternatives[0]).Elements;
        Assert.Equal(2, elements.Count);
        var repetition = Assert.IsType<AbnfRepetition>(elements[0]);
        Assert.Equal(new BigInteger(1), repetition.Minimum);
        Assert.Equal<BigInteger?>(3, repetition.Maximum);
        var group = Assert.IsType<AbnfGroup>(repetition.Element);
        var references = Assert.IsType<AbnfAlternation>(group.Expression).Alternatives;
        Assert.Equal(2, references.Count);
        Assert.Equal("ALPHA", Assert.IsType<AbnfReference>(references[0]).Name);
        Assert.Equal("DIGIT", Assert.IsType<AbnfReference>(references[1]).Name);

        var option = Assert.IsType<AbnfOption>(elements[1]);
        Assert.Equal("-", Assert.IsType<AbnfLiteral>(option.Expression).Value);
        Assert.Equal("?", Assert.IsType<AbnfLiteral>(alternatives[1]).Value);
    }

    [Theory]
    [InlineData("3", 3, 3)]
    [InlineData("*", 0, null)]
    [InlineData("*4", 0, 4)]
    [InlineData("2*", 2, null)]
    [InlineData("0*0", 0, 0)]
    public void ParsesRepetitionBounds(string prefix, int minimum, int? maximum) {
        var repetition = Assert.IsType<AbnfRepetition>(AbnfParser.Parse($"item = {prefix}DIGIT").Single().Expression);
        Assert.Equal(new BigInteger(minimum), repetition.Minimum);
        Assert.Equal<BigInteger?>(maximum, repetition.Maximum);
        Assert.Equal("DIGIT", Assert.IsType<AbnfReference>(repetition.Element).Name);
    }

    [Fact]
    public void ParsesRulesSeparatedByAnUnindentedLineAfterComment() {
        var rules = AbnfParser.Parse("item = DIGIT ; first\r\nitem =/ ALPHA ; second");

        Assert.Collection(
            rules,
            rule => Assert.Equal(new AbnfRule("item", false, new AbnfReference("DIGIT")), rule),
            rule => Assert.Equal(new AbnfRule("item", true, new AbnfReference("ALPHA")), rule));
    }

    [Fact]
    public void RejectsEmptySourceWithLocation() {
        var error = Assert.Throws<AbnfParseException>(() => AbnfParser.Parse(""));
        Assert.Equal((1, 1), (error.Line, error.Column));
        Assert.Equal("1 行 1 列: 規則または空行が必要です。", error.Message);
    }

    [Fact]
    public void RejectsNullSource() {
        Assert.Throws<ArgumentNullException>("source", () => AbnfParser.Parse(null!));
    }

    [Fact]
    public void ReportsExcessiveNestingWithLocation() {
        var source = "a = " + new string('(', 257) + "DIGIT" + new string(')', 257);
        var error = Assert.Throws<AbnfParseException>(() => AbnfParser.Parse(source));
        Assert.Equal((1, 261), (error.Line, error.Column));
    }

    [Theory]
    [InlineData(" item = DIGIT", 1, 2)]
    [InlineData("a = \"x\"\"y\"", 1, 8)]
    [InlineData("a = DIGIT\r\nb = %b2", 2, 7)]
    [InlineData("a = %x41.42-43", 1, 12)]
    [InlineData("a = 3*2DIGIT", 1, 8)]
    [InlineData("a = []", 1, 6)]
    [InlineData("a = %s \"x\"", 1, 7)]
    [InlineData("a = DIGIT /", 1, 12)]
    [InlineData("a = %x42-41", 1, 12)]
    public void ReportsMalformedSyntaxWithLocation(string source, int line, int column) {
        var error = Assert.Throws<AbnfParseException>(() => AbnfParser.Parse(source));
        Assert.Equal((line, column), (error.Line, error.Column));
    }
}
