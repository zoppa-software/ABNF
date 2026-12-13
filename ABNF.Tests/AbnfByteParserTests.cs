using Xunit;

namespace Abnf.Tests;

public class AbnfByteParserTests
{
    [Theory]
    [InlineData("ABx1", true)]
    [InlineData("aBx2", true)]
    [InlineData("ABX1", false)]
    [InlineData("ABx1!", false)]
    [InlineData("ABx", false)]
    [InlineData("ABx3", false)]
    public void AppliesLiteralCaseAndRequiresTheEntireInput(string input, bool expected)
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            item = %i"ab" %s"x" tail
            tail = %x31
            TAIL =/ %x32
            """));

        Assert.Equal(expected, parser.Parse("item", System.Text.Encoding.ASCII.GetBytes(input)) is not null);
    }

    [Fact]
    public void FindsAnAlternativeThatLeavesBytesForTheNextElement()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            item = prefix %xFF
            prefix = %x00.FF / %x00
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("item", new byte[] { 0, 255 }));
        Assert.Equal(1, Assert.Single(match.Children).Length);
    }

    [Fact]
    public void HandlesVeryLargeRepetitionBoundsForEmptyElements()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("item = 999999999999999999999[OCTET]"));

        Assert.Equal(0, Assert.IsType<AbnfByteMatch>(parser.Parse("item", ReadOnlyMemory<byte>.Empty)).Length);
        Assert.Equal(1, Assert.IsType<AbnfByteMatch>(parser.Parse("item", new byte[] { 255 })).Length);
    }

    [Fact]
    public void MatchesLeftRecursiveRules()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""item = item "," DIGIT / DIGIT"""));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("item", "1,2,3"u8.ToArray()));
        Assert.Equal(5, match.Length);
        Assert.Collection(match.Children,
            prefix => Assert.Equal(("item", 0, 3), (prefix.RuleName, prefix.Offset, prefix.Length)),
            digit => Assert.Equal(("DIGIT", 4, 1), (digit.RuleName, digit.Offset, digit.Length)));
    }

    [Theory]
    [InlineData("%xFE-100", new byte[] { 255 }, true)]
    [InlineData("%xFE-100", new byte[] { 253 }, false)]
    [InlineData("%x100-1FF", new byte[] { 255 }, false)]
    [InlineData("%x00.FF", new byte[] { 0, 255 }, true)]
    [InlineData("%x00.FF", new byte[] { 0 }, false)]
    [InlineData("%x00.100", new byte[] { 0, 0 }, false)]
    public void MatchesNumericValuesWithinByteLimits(string expression, byte[] input, bool expected)
    {
        var parser = new AbnfByteParser(AbnfParser.Parse($"item = {expression}"));

        Assert.Equal(expected, parser.Parse("item", input) is not null);
    }

    [Fact]
    public void ParsesBinaryFieldsAndReturnsTheirByteRanges()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            packet = header payload [terminator]
            header = %x00.FF
            payload = 2OCTET
            terminator = %x0D.0A
            """));
        byte[] bytes = [0x00, 0xFF, 0xC3, 0xA9, 0x0D, 0x0A];

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("PACKET", bytes));
        Assert.Equal(("packet", 0, 6), (match.RuleName, match.Offset, match.Length));
        Assert.Collection(match.Children,
            header => Assert.Equal(("header", 0, 2), (header.RuleName, header.Offset, header.Length)),
            payload => Assert.Equal(("payload", 2, 2), (payload.RuleName, payload.Offset, payload.Length)),
            terminator => Assert.Equal(("terminator", 4, 2), (terminator.RuleName, terminator.Offset, terminator.Length)));
    }

    [Fact]
    public void PreservesChildOrderAcrossLongRepetition()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            item = *(letter [separator] digit)
            letter = "a"
            separator = "-"
            digit = "1"
            """));
        var input = System.Text.Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("a-1a1", 64)));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("item", input));
        Assert.Equal(input.Length, match.Children.Count);
        Assert.Equal(("digit", input.Length - 1, 1),
            (match.Children[input.Length - 1].RuleName, match.Children[input.Length - 1].Offset,
                match.Children[input.Length - 1].Length));

        var offset = 0;
        foreach (var child in match.Children) {
            var ruleName = input[offset] switch { (byte)'a' => "letter", (byte)'-' => "separator", _ => "digit" };
            Assert.Equal((ruleName, offset, 1), (child.RuleName, child.Offset, child.Length));
            offset++;
        }
    }

    [Fact]
    public void ReadsCallerProvidedNumericValuesAtMatchTime()
    {
        var values = new List<System.Numerics.BigInteger> { 0 };
        var parser = new AbnfByteParser([new AbnfRule("item", false, new AbnfNumeric(16, values, null))]);

        values[0] = 255;

        Assert.NotNull(parser.Parse("item", new byte[] { 255 }));
        Assert.Null(parser.Parse("item", new byte[] { 0 }));
    }

    [Theory]
    [InlineData("item =/ DIGIT")]
    [InlineData("item = DIGIT\nITEM = ALPHA")]
    public void RejectsInvalidRuleDefinitions(string grammar)
    {
        Assert.Throws<ArgumentException>("rules", () => new AbnfByteParser(AbnfParser.Parse(grammar)));
    }

    [Fact]
    public void ReportsUnsupportedProseAndUndefinedRules()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("first = <free text>\nsecond = missing"));

        Assert.Throws<NotSupportedException>(() => parser.Parse("first", ReadOnlyMemory<byte>.Empty));
        Assert.Throws<InvalidOperationException>(() => parser.Parse("second", ReadOnlyMemory<byte>.Empty));
        Assert.Throws<ArgumentException>("ruleName", () => parser.Parse("missing", ReadOnlyMemory<byte>.Empty));
    }

    [Fact]
    public void ReturnsNoMatchForRecursionWithoutATerminal()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("first = second\nsecond = first"));

        Assert.Null(parser.Parse("first", ReadOnlyMemory<byte>.Empty));
    }
}
