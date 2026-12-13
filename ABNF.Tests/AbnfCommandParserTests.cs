using Xunit;

namespace Abnf.Tests;

public class AbnfCommandParserTests
{
    [Fact]
    public void MatchesUtf8ArgumentsSeparatedByNulFromRequestedRule()
    {
        const string grammar = """
            help = %s"--help"
            command = option %x00 value
            option = %s"--name"
            value = %xE7.8C.AB
            """;

        var match = Assert.IsType<AbnfByteMatch>(
            new AbnfCommandParser().Parse(grammar, "command", ["--name", "猫"]));

        Assert.Equal(("command", 0, 10), (match.RuleName, match.Offset, match.Length));
        Assert.Collection(match.Children,
            option => Assert.Equal(("option", 0, 6), (option.RuleName, option.Offset, option.Length)),
            value => Assert.Equal(("value", 7, 3), (value.RuleName, value.Offset, value.Length)));
    }

    [Fact]
    public void ParsesNoArgumentsAsEmptyInput()
    {
        var match = Assert.IsType<AbnfByteMatch>(
            new AbnfCommandParser().Parse("command = [%x61]", "command", []));

        Assert.Equal(0, match.Length);
    }

    [Theory]
    [InlineData("--help", "extra")]
    [InlineData("--unknown")]
    public void ReturnsNullWhenArgumentsDoNotMatchTheEntireRule(params string[] args)
    {
        const string grammar = """command = %s"--help" """;

        Assert.Null(new AbnfCommandParser().Parse(grammar, "command", args));
    }
}
