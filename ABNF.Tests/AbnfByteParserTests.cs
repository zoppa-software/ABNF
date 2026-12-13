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

    [Fact]
    public void MatchesDirectLeftRecursiveAlternativesInDefinitionOrder()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            item = item "ab" / item "a" / item "b" / "x"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("item", "xab"u8.ToArray()));

        Assert.Equal(3, match.Length);
        Assert.Equal(1, Assert.Single(match.Children).Length);
    }

    [Fact]
    public void MatchesLeftRecursionWhenAReferencedSuffixGainsCandidates()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            item = item part / "x"
            part = "a" / tail
            tail = "bc"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("item", "xabc"u8.ToArray()));

        Assert.Collection(match.Children,
            prefix => Assert.Equal(("item", 0, 2), (prefix.RuleName, prefix.Offset, prefix.Length)),
            suffix => Assert.Equal(("part", 2, 2), (suffix.RuleName, suffix.Offset, suffix.Length)));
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

    [Theory]
    [InlineData("*", "aaaaa", true)]
    [InlineData("2*2", "aaa", true)]
    [InlineData("2*2", "aaaaa", false)]
    [InlineData("3*", "a", true)]
    public void MatchesVariableLengthRepetitionWithAnEmptyAlternative(string bounds, string input, bool expected)
    {
        var parser = new AbnfByteParser(AbnfParser.Parse($"""item = {bounds}("" / "a" / "aa")"""));

        Assert.Equal(expected, parser.Parse("item", System.Text.Encoding.ASCII.GetBytes(input)) is not null);
    }

    [Fact]
    public void PreservesChildRangesWhenReferencedRepetitionHasOverlappingMatches()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            item = *part "!"
            part = "a" / "aa" / ""
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("item", "aaa!"u8.ToArray()));

        Assert.Collection(match.Children,
            first => Assert.Equal(("part", 0, 1), (first.RuleName, first.Offset, first.Length)),
            second => Assert.Equal(("part", 1, 2), (second.RuleName, second.Offset, second.Length)));
        Assert.Null(parser.Parse("item", "aaa?"u8.ToArray()));
    }

    [Fact]
    public void RevisitsReferencedRepetitionWhenAnIntermediatePositionGainsCandidates()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            item = *part "!"
            part = "a" / longer
            longer = "ab"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("item", "aaba!"u8.ToArray()));

        Assert.Collection(match.Children,
            first => Assert.Equal(("part", 0, 1), (first.RuleName, first.Offset, first.Length)),
            second => Assert.Equal(("part", 1, 2), (second.RuleName, second.Offset, second.Length)),
            third => Assert.Equal(("part", 3, 1), (third.RuleName, third.Offset, third.Length)));
    }

    [Fact]
    public void KeepsTheFirstShortestPathAfterMeetingTheRepetitionMinimum()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            item = 2*(single / pair)
            single = "a"
            pair = "aa"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("item", "aaaaa"u8.ToArray()));

        Assert.Collection(match.Children,
            first => Assert.Equal(("single", 0, 1), (first.RuleName, first.Offset, first.Length)),
            second => Assert.Equal(("pair", 1, 2), (second.RuleName, second.Offset, second.Length)),
            third => Assert.Equal(("pair", 3, 2), (third.RuleName, third.Offset, third.Length)));
    }

    [Fact]
    public void ReusesEarlierRepetitionPathsWhenTheFollowingRuleGainsAMatch()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            item = *part "?" / *part ending
            part = "a"
            ending = marker
            marker = "!"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("item", "aa!"u8.ToArray()));

        Assert.Collection(match.Children,
            first => Assert.Equal(("part", 0, 1), (first.RuleName, first.Offset, first.Length)),
            second => Assert.Equal(("part", 1, 1), (second.RuleName, second.Offset, second.Length)),
            ending => Assert.Equal(("ending", 2, 1), (ending.RuleName, ending.Offset, ending.Length)));
    }

    [Fact]
    public void MatchesAReferencedSuffixAfterALongRepetition()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = *item ending
            item = "a"
            ending = marker
            marker = "!"
            """));
        var input = System.Text.Encoding.ASCII.GetBytes(new string('a', 2048) + "!");

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", input));

        Assert.Equal(input.Length, match.Children.Count);
        for (var offset = 0; offset < input.Length - 1; offset++) {
            var child = match.Children[offset];
            Assert.Equal(("item", offset, 1), (child.RuleName, child.Offset, child.Length));
        }
        var ending = match.Children[input.Length - 1];
        Assert.Equal(("ending", input.Length - 1, 1), (ending.RuleName, ending.Offset, ending.Length));

        input[input.Length - 1] = (byte)'?';
        Assert.Null(parser.Parse("root", input));
    }

    [Fact]
    public void MatchesAReferencedSuffixWhenTheRepetitionDiscoversAnEarlierPath()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = *item ending
            item = "a" / longer
            longer = "ab"
            ending = marker
            marker = "!"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "aaba!"u8.ToArray()));

        Assert.Collection(match.Children,
            first => Assert.Equal(("item", 0, 1), (first.RuleName, first.Offset, first.Length)),
            second => Assert.Equal(("item", 1, 2), (second.RuleName, second.Offset, second.Length)),
            third => Assert.Equal(("item", 3, 1), (third.RuleName, third.Offset, third.Length)),
            ending => Assert.Equal(("ending", 4, 1), (ending.RuleName, ending.Offset, ending.Length)));
    }

    [Theory]
    [InlineData("*(item) ending", "aaa!")]
    [InlineData("*item ending %x3F", "aaa!?")]
    [InlineData("(*(item) (ending) %x3F)", "aaa!?")]
    public void MatchesGroupedRepetitionsAndTerminalExpressionsAfterTheReferencedSuffix(
        string expression, string input)
    {
        var parser = new AbnfByteParser(AbnfParser.Parse($"""
            root = {expression}
            item = "a" / "aa"
            ending = marker
            marker = "!"
            """));

        var match = Assert.IsType<AbnfByteMatch>(
            parser.Parse("root", System.Text.Encoding.ASCII.GetBytes(input)));

        Assert.Collection(match.Children,
            first => Assert.Equal(("item", 0, 1), (first.RuleName, first.Offset, first.Length)),
            second => Assert.Equal(("item", 1, 2), (second.RuleName, second.Offset, second.Length)),
            ending => Assert.Equal(("ending", 3, 1), (ending.RuleName, ending.Offset, ending.Length)));
    }

    [Fact]
    public void ExtendsLeftRecursionWithNumericTerminals()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("root = root %x61-62 / %x61"));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "abba"u8.ToArray()));

        Assert.Equal(4, match.Length);
        var prefix = Assert.Single(match.Children);
        Assert.Equal(("root", 0, 3), (prefix.RuleName, prefix.Offset, prefix.Length));
        Assert.Null(parser.Parse("root", "abca"u8.ToArray()));
    }

    [Fact]
    public void FindsTheRightRecursiveCandidateThatLeavesBytesForTheNextElement()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = chain "a!"
            chain = "a" chain / "a"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "aaaa!"u8.ToArray()));

        var chain = Assert.Single(match.Children);
        for (var offset = 0; offset < 2; offset++) {
            Assert.Equal(("chain", offset, 3 - offset), (chain.RuleName, chain.Offset, chain.Length));
            chain = Assert.Single(chain.Children);
        }
        Assert.Equal(("chain", 2, 1), (chain.RuleName, chain.Offset, chain.Length));
        Assert.Empty(chain.Children);
    }

    [Theory]
    [InlineData("a,a,!", true)]
    [InlineData("a,a!", false)]
    public void MatchesARepeatedConcatenationWithAReferencedItem(string input, bool expected)
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = *(item ",") ending
            item = "a"
            ending = "!"
            """));

        var match = parser.Parse("root", System.Text.Encoding.ASCII.GetBytes(input));

        Assert.Equal(expected, match is not null);
        if (match is not null) {
            Assert.Collection(match.Children,
                first => Assert.Equal(("item", 0, 1), (first.RuleName, first.Offset, first.Length)),
                second => Assert.Equal(("item", 2, 1), (second.RuleName, second.Offset, second.Length)),
                ending => Assert.Equal(("ending", 4, 1), (ending.RuleName, ending.Offset, ending.Length)));
        }
    }

    [Fact]
    public void ReusesEarlierPathsWhenTheLastOfSeveralSuffixReferencesGainsAMatch()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = *item ending marker
            item = "a" / longer
            longer = "ab"
            ending = "!"
            marker = tail
            tail = "?"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "aab!?"u8.ToArray()));

        Assert.Collection(match.Children,
            first => Assert.Equal(("item", 0, 1), (first.RuleName, first.Offset, first.Length)),
            second => Assert.Equal(("item", 1, 2), (second.RuleName, second.Offset, second.Length)),
            ending => Assert.Equal(("ending", 3, 1), (ending.RuleName, ending.Offset, ending.Length)),
            marker => Assert.Equal(("marker", 4, 1), (marker.RuleName, marker.Offset, marker.Length)));
    }

    [Fact]
    public void MatchesRightRecursionStartingWithANumericTerminal()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("root = %x61 root / %x61"));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "aaaa"u8.ToArray()));

        Assert.Equal(4, match.Length);
        var child = Assert.Single(match.Children);
        Assert.Equal(("root", 1, 3), (child.RuleName, child.Offset, child.Length));
        Assert.Null(parser.Parse("root", "aaab"u8.ToArray()));
    }

    [Fact]
    public void MatchesARepeatedConcatenationStartingWithATerminal()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = *("," item) ending
            item = "a"
            ending = "!"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", ",a,a!"u8.ToArray()));

        Assert.Collection(match.Children,
            first => Assert.Equal(("item", 1, 1), (first.RuleName, first.Offset, first.Length)),
            second => Assert.Equal(("item", 3, 1), (second.RuleName, second.Offset, second.Length)),
            ending => Assert.Equal(("ending", 4, 1), (ending.RuleName, ending.Offset, ending.Length)));
        Assert.Null(parser.Parse("root", ",aa!"u8.ToArray()));
    }

    [Fact]
    public void RevisitsARepeatedConcatenationWhenAnInternalReferenceGainsAMatch()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = *(item separator) ending
            item = "a" / "aa"
            separator = "," / longer
            longer = ",-"
            ending = "!"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "aa,-a,!"u8.ToArray()));

        Assert.Collection(match.Children,
            first => Assert.Equal(("item", 0, 2), (first.RuleName, first.Offset, first.Length)),
            firstSeparator => Assert.Equal(("separator", 2, 2), (firstSeparator.RuleName, firstSeparator.Offset, firstSeparator.Length)),
            second => Assert.Equal(("item", 4, 1), (second.RuleName, second.Offset, second.Length)),
            secondSeparator => Assert.Equal(("separator", 5, 1), (secondSeparator.RuleName, secondSeparator.Offset, secondSeparator.Length)),
            ending => Assert.Equal(("ending", 6, 1), (ending.RuleName, ending.Offset, ending.Length)));
    }

    [Theory]
    [InlineData("aaaa", true)]
    [InlineData("aaaaa", false)]
    public void PreservesTheUpperBoundForVariableLengthRepetition(string input, bool expected)
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = 2*2(single / pair)
            single = "a"
            pair = "aa"
            """));

        var match = parser.Parse("root", System.Text.Encoding.ASCII.GetBytes(input));

        Assert.Equal(expected, match is not null);
        if (match is not null) {
            Assert.Collection(match.Children,
                first => Assert.Equal(("pair", 0, 2), (first.RuleName, first.Offset, first.Length)),
                second => Assert.Equal(("pair", 2, 2), (second.RuleName, second.Offset, second.Length)));
        }
    }

    [Fact]
    public void KeepsTheIntermediateRuleInIndirectLeftRecursion()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = via "a" / "a"
            via = root
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "aaa"u8.ToArray()));

        var via = Assert.Single(match.Children);
        Assert.Equal(("via", 0, 2), (via.RuleName, via.Offset, via.Length));
        var prefix = Assert.Single(via.Children);
        Assert.Equal(("root", 0, 2), (prefix.RuleName, prefix.Offset, prefix.Length));
    }

    [Fact]
    public void BuildsOnlyTheFullMatchForLiteralRightRecursion()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""root = "a" / "aa" ROOT"""));
        var input = System.Text.Encoding.ASCII.GetBytes(new string('a', 2001));
        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", input));

        for (var offset = 0; offset < input.Length - 1; offset += 2) {
            Assert.Equal(("root", offset, input.Length - offset), (match.RuleName, match.Offset, match.Length));
            match = Assert.Single(match.Children);
        }
        Assert.Equal((input.Length - 1, 1), (match.Offset, match.Length));
        Assert.Empty(match.Children);
        Assert.Null(parser.Parse("root", input.AsMemory(1)));
    }

    [Fact]
    public void FormatsTheTreeInChildOrderWithUtf8ContentAndIndentation()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = pair end
            pair = %xC3.A9
            end = "!"
            """));
        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "é!"u8.ToArray()));
        var expected = string.Join(Environment.NewLine,
            ">root [0, 3) é!", ">  pair [0, 2) é", ">  end [2, 3) !", "");

        Assert.Equal(expected, match.ToTreeString(">"));
    }

    [Fact]
    public void UsesOnlyTheWidestReferencedChoiceAtTheRepetitionLimit()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = 1*200(single / pair)
            single = "a"
            pair = "aa"
            """));
        var input = System.Text.Encoding.ASCII.GetBytes(new string('a', 400));
        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", input));

        Assert.Equal(200, match.Children.Count);
        for (var index = 0; index < match.Children.Count; index++) {
            var child = match.Children[index];
            Assert.Equal(("pair", index * 2, 2), (child.RuleName, child.Offset, child.Length));
        }
        Assert.NotNull(parser.Parse("root", input.AsMemory(1)));
        input[100] = (byte)'b';
        Assert.Null(parser.Parse("root", input));
    }

    [Theory]
    [InlineData("aaaaa", true)]
    [InlineData("aaaaaaa", false)]
    public void PrunesBoundedTerminalRepetitionWithoutLosingAFullMatch(string input, bool expected)
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""root = 1*3("a" / "aa")"""));

        var match = parser.Parse("root", System.Text.Encoding.ASCII.GetBytes(input));

        Assert.Equal(expected, match is not null);
    }

    [Fact]
    public void MatchesFixedWidthNumericRightRecursionThroughAReferencedRule()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = chain %x21.3F
            chain = %x61-62 chain / %x61.62
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "baab!?"u8.ToArray()));

        var chain = Assert.Single(match.Children);
        Assert.Equal(("chain", 0, 4), (chain.RuleName, chain.Offset, chain.Length));
        chain = Assert.Single(chain.Children);
        Assert.Equal(("chain", 1, 3), (chain.RuleName, chain.Offset, chain.Length));
        chain = Assert.Single(chain.Children);
        Assert.Equal(("chain", 2, 2), (chain.RuleName, chain.Offset, chain.Length));
        Assert.Empty(chain.Children);
        Assert.Null(parser.Parse("root", "baab?!"u8.ToArray()));
        Assert.Null(parser.Parse("root", "baaa!?"u8.ToArray()));
    }

    [Fact]
    public void MatchesAReferencedBoundedRepetitionJustBelowItsLimit()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = 1*200(single / pair)
            single = "a"
            pair = "aa"
            """));
        var input = System.Text.Encoding.ASCII.GetBytes(new string('a', 399));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", input));

        Assert.Equal(200, match.Children.Count);
        Assert.Single(match.Children, child => child.RuleName == "single");
        var offset = 0;
        foreach (var child in match.Children) {
            Assert.Equal(offset, child.Offset);
            offset += child.Length;
        }
        Assert.Equal(input.Length, offset);

        input[200] = (byte)'b';
        Assert.Null(parser.Parse("root", input));
    }

    [Fact]
    public void PreservesReferencedTerminalsAroundFixedWidthRightRecursion()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = opening chain ending
            opening = ">"
            chain = "a" chain / "a"
            ending = %x21.3F
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", ">aaa!?"u8.ToArray()));

        Assert.Collection(match.Children,
            opening => Assert.Equal(("opening", 0, 1), (opening.RuleName, opening.Offset, opening.Length)),
            chain => {
                Assert.Equal(("chain", 1, 3), (chain.RuleName, chain.Offset, chain.Length));
                Assert.Equal(2, Assert.Single(chain.Children).Offset);
            },
            ending => Assert.Equal(("ending", 4, 2), (ending.RuleName, ending.Offset, ending.Length)));
        Assert.Null(parser.Parse("root", ">aaa?!"u8.ToArray()));
    }

    [Fact]
    public void MatchesAReferencedBoundedRepetitionAtANonzeroOffset()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = ">" field "!"
            field = 1*200(single / pair)
            single = "a"
            pair = "aa"
            """));
        var input = System.Text.Encoding.ASCII.GetBytes(">" + new string('a', 399) + "!");
        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", input));

        var field = Assert.Single(match.Children);
        Assert.Equal(("field", 1, 399), (field.RuleName, field.Offset, field.Length));
        Assert.Equal(200, field.Children.Count);
        Assert.Single(field.Children, child => child.RuleName == "single");
        Assert.Equal(1, field.Children[0].Offset);
        Assert.Equal(400, field.Children[199].Offset + field.Children[199].Length);
        input[input.Length - 1] = (byte)'?';
        Assert.Null(parser.Parse("root", input));
    }

    [Fact]
    public void PreservesAliasesAndTheUniqueBoundaryBeforeAVariableRightRecursiveSuffix()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = frame
            frame = chain ending
            chain = "a" chain / "a"
            ending = "!" / "!?"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "aaa!?"u8.ToArray()));
        var frame = Assert.Single(match.Children);

        Assert.Equal(("frame", 0, 5), (frame.RuleName, frame.Offset, frame.Length));
        Assert.Collection(frame.Children,
            chain => Assert.Equal(("chain", 0, 3), (chain.RuleName, chain.Offset, chain.Length)),
            ending => Assert.Equal(("ending", 3, 2), (ending.RuleName, ending.Offset, ending.Length)));
        Assert.NotNull(parser.Parse("root", "aaa!"u8.ToArray()));
        Assert.Null(parser.Parse("root", "aaa?"u8.ToArray()));
    }

    [Fact]
    public void PreservesTheFirstMatchWhenSeveralRightRecursiveBoundariesArePossible()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = chain ending
            chain = "a" chain / "a"
            ending = "a" / "aa"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "aaaa"u8.ToArray()));

        Assert.Collection(match.Children,
            chain => Assert.Equal(("chain", 0, 2), (chain.RuleName, chain.Offset, chain.Length)),
            ending => Assert.Equal(("ending", 2, 2), (ending.RuleName, ending.Offset, ending.Length)));
    }

    [Fact]
    public void PreservesFixedWidthReferencesAroundABoundedRepetition()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = opening field ending
            opening = ">"
            field = 1*3(single / pair)
            single = "a"
            pair = "aa"
            ending = "!"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", ">aaaaa!"u8.ToArray()));

        Assert.Collection(match.Children,
            opening => Assert.Equal(("opening", 0, 1), (opening.RuleName, opening.Offset, opening.Length)),
            field => {
                Assert.Equal(("field", 1, 5), (field.RuleName, field.Offset, field.Length));
                Assert.Equal(3, field.Children.Count);
                Assert.Single(field.Children, child => child.RuleName == "single");
            },
            ending => Assert.Equal(("ending", 6, 1), (ending.RuleName, ending.Offset, ending.Length)));
        Assert.Null(parser.Parse("root", ">aaaaa?"u8.ToArray()));
    }

    [Fact]
    public void SkipsASuffixBoundaryThatCannotMatchTheRightRecursiveEnding()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = chain ending
            chain = "aa" chain / "a"
            ending = "!" / "a!"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "aaa!"u8.ToArray()));

        Assert.Collection(match.Children,
            chain => Assert.Equal(("chain", 0, 3), (chain.RuleName, chain.Offset, chain.Length)),
            ending => Assert.Equal(("ending", 3, 1), (ending.RuleName, ending.Offset, ending.Length)));
    }

    [Fact]
    public void MatchesAnInlineBoundedRepetitionWithoutAddingARuleNode()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = ">" 1*200(single / pair) "!"
            single = "a"
            pair = "aa"
            """));
        var input = System.Text.Encoding.ASCII.GetBytes(">" + new string('a', 399) + "!");
        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", input));

        Assert.Equal(200, match.Children.Count);
        Assert.Single(match.Children, child => child.RuleName == "single");
        Assert.Equal(1, match.Children[0].Offset);
        Assert.Equal(400, match.Children[199].Offset + match.Children[199].Length);
        input[input.Length - 1] = (byte)'?';
        Assert.Null(parser.Parse("root", input));
    }

    [Fact]
    public void KeepsTheFirstPrefixAcrossOverlappingTerminalRepetitions()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = lead *("a" / "aa") *("a" / "") "!"
            lead = "a" / "aa"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "aaaa!"u8.ToArray()));

        var lead = Assert.Single(match.Children);
        Assert.Equal(("lead", 0, 1), (lead.RuleName, lead.Offset, lead.Length));
        Assert.Null(parser.Parse("root", "aaab!"u8.ToArray()));
    }

    [Fact]
    public void RevisitsAnAlternatingRepetitionWhenOneReferenceGainsAMatch()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = *(item / pair) ending
            item = "a"
            pair = longer
            longer = "ab"
            ending = "!"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "aaba!"u8.ToArray()));

        Assert.Collection(match.Children,
            item => Assert.Equal(("item", 0, 1), (item.RuleName, item.Offset, item.Length)),
            pair => Assert.Equal(("pair", 1, 2), (pair.RuleName, pair.Offset, pair.Length)),
            item => Assert.Equal(("item", 3, 1), (item.RuleName, item.Offset, item.Length)),
            ending => Assert.Equal(("ending", 4, 1), (ending.RuleName, ending.Offset, ending.Length)));
    }

    [Fact]
    public void MatchesAnOptionalBoundedFieldAndOmitsItWhenEmpty()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = [field] "!"
            field = 0*200(single / pair)
            single = "a"
            pair = "aa"
            """));

        var omitted = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "!"u8.ToArray()));
        Assert.Empty(omitted.Children);

        var input = System.Text.Encoding.ASCII.GetBytes(new string('a', 399) + "!");
        var present = Assert.IsType<AbnfByteMatch>(parser.Parse("root", input));
        var field = Assert.Single(present.Children);
        Assert.Equal(("field", 0, 399), (field.RuleName, field.Offset, field.Length));
        Assert.Equal(200, field.Children.Count);
        Assert.Null(parser.Parse("root", "a?"u8.ToArray()));
    }

    [Fact]
    public void ReplaysARepeatedAlternationWhenAReferenceInsideTheConcatenationGainsAMatch()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = *(item "," / pair ";") ending
            item = "a"
            pair = longer
            longer = "bb"
            ending = "!"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "a,bb;a,!"u8.ToArray()));

        Assert.Collection(match.Children,
            item => Assert.Equal(("item", 0, 1), (item.RuleName, item.Offset, item.Length)),
            pair => Assert.Equal(("pair", 2, 2), (pair.RuleName, pair.Offset, pair.Length)),
            item => Assert.Equal(("item", 5, 1), (item.RuleName, item.Offset, item.Length)),
            ending => Assert.Equal(("ending", 7, 1), (ending.RuleName, ending.Offset, ending.Length)));
    }

    [Theory]
    [InlineData("*item *item")]
    [InlineData("*item *other")]
    public void KeepsEarlierPathsAcrossAdjacentReferencedRepetitions(string expression)
    {
        var parser = new AbnfByteParser(AbnfParser.Parse($"""
            root = {expression} ending
            item = "a" / "aa"
            other = "a" / "aa"
            ending = "!"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "aaa!"u8.ToArray()));
        var name = expression == "*item *item" ? "item" : "other";

        Assert.Collection(match.Children,
            first => Assert.Equal((name, 0, 1), (first.RuleName, first.Offset, first.Length)),
            second => Assert.Equal((name, 1, 2), (second.RuleName, second.Offset, second.Length)),
            ending => Assert.Equal(("ending", 3, 1), (ending.RuleName, ending.Offset, ending.Length)));
    }

    [Fact]
    public void PreservesTheRangesOfTwoSeparatedBoundedFields()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = field "," field "!"
            field = 1*4(single / pair)
            single = "a"
            pair = "aa"
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "aaaaaaa,aaaaaa!"u8.ToArray()));

        Assert.Collection(match.Children,
            first => {
                Assert.Equal(("field", 0, 7), (first.RuleName, first.Offset, first.Length));
                Assert.Equal(4, first.Children.Count);
            },
            second => {
                Assert.Equal(("field", 8, 6), (second.RuleName, second.Offset, second.Length));
                Assert.Equal(3, second.Children.Count);
                Assert.Equal(8, second.Children[0].Offset);
            });
        Assert.Null(parser.Parse("root", "aaaaaaa,aaaaaa?"u8.ToArray()));
    }

    [Fact]
    public void UsesTheRegularMatcherWhenAFieldCanConsumeTheSeparator()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = field "," field "!"
            field = 1*2("a" / "a,")
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "a,,a!"u8.ToArray()));

        Assert.Collection(match.Children,
            first => Assert.Equal(("field", 0, 2), (first.RuleName, first.Offset, first.Length)),
            second => Assert.Equal(("field", 3, 1), (second.RuleName, second.Offset, second.Length)));
    }

    [Theory]
    [InlineData("ending")]
    [InlineData("%x21")]
    public void RequiresOneMatchInAnUnboundedRepetition(string suffix)
    {
        var parser = new AbnfByteParser(AbnfParser.Parse($"""
            root = 1*item {suffix}
            item = %x61-62
            ending = "!"
            """));

        Assert.Null(parser.Parse("root", "!"u8.ToArray()));
        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "ab!"u8.ToArray()));
        Assert.Equal((0, 1), (match.Children[0].Offset, match.Children[0].Length));
        Assert.Equal((1, 1), (match.Children[1].Offset, match.Children[1].Length));
    }

    [Theory]
    [InlineData("aaa!")]
    [InlineData("aab!")]
    public void PreservesTheFirstPathAcrossDifferentFixedReferenceRepetitions(string input)
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = *item *other "!"
            item = "a"
            other = %x61-62
            """));

        var match = Assert.IsType<AbnfByteMatch>(
            parser.Parse("root", System.Text.Encoding.ASCII.GetBytes(input)));
        Assert.Collection(match.Children,
            first => Assert.Equal(("other", 0, 1), (first.RuleName, first.Offset, first.Length)),
            second => Assert.Equal(("other", 1, 1), (second.RuleName, second.Offset, second.Length)),
            third => Assert.Equal(("other", 2, 1), (third.RuleName, third.Offset, third.Length)));
    }

    [Fact]
    public void KeepsAReferencedSeparatorBetweenTwoBoundedFields()
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = field comma field "!"
            field = 1*4(single / pair)
            single = "a"
            pair = "aa"
            comma = %x2C
            """));

        var match = Assert.IsType<AbnfByteMatch>(parser.Parse("root", "aaaaaaa,aaaaaa!"u8.ToArray()));

        Assert.Collection(match.Children,
            first => Assert.Equal(("field", 0, 7), (first.RuleName, first.Offset, first.Length)),
            comma => Assert.Equal(("comma", 7, 1), (comma.RuleName, comma.Offset, comma.Length)),
            second => Assert.Equal(("field", 8, 6), (second.RuleName, second.Offset, second.Length)));
        Assert.Null(parser.Parse("root", "aaaaaaa,aaaaaa?"u8.ToArray()));
    }

    [Theory]
    [InlineData("aba!?", true)]
    [InlineData("ab!?", false)]
    [InlineData("!?", false)]
    public void EnforcesTheMinimumBeforeMatchingSeveralSuffixReferences(string input, bool expected)
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = 3*item ending marker
            item = %x61-62
            ending = "!"
            marker = "?"
            """));

        var match = parser.Parse("root", System.Text.Encoding.ASCII.GetBytes(input));

        Assert.Equal(expected, match is not null);
        if (match is not null)
            Assert.Equal(new[] { "item", "item", "item", "ending", "marker" }, match.Children.Select(child => child.RuleName));
    }

    [Theory]
    [InlineData("aaa!", true)]
    [InlineData("!", false)]
    public void PreservesTheFirstPathForOneOrMoreVariableWidthReferences(string input, bool expected)
    {
        var parser = new AbnfByteParser(AbnfParser.Parse("""
            root = 1*item "!"
            item = "a" / "aa"
            """));

        var match = parser.Parse("root", System.Text.Encoding.ASCII.GetBytes(input));

        Assert.Equal(expected, match is not null);
        if (match is not null)
            Assert.Equal(new[] { (0, 1), (1, 2) }, match.Children.Select(child => (child.Offset, child.Length)));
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
