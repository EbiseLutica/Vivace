using Vivace.Cli;

namespace Vivace.Tests.Cli;

public class DotEnvParserTests
{
    [Fact]
    public void ParsesKeyAndValuesInOrder()
    {
        var entries = DotEnvParser.Parse("ALPHA=one\nBETA=two\n");

        Assert.Equal([new KeyValuePair<string, string>("ALPHA", "one"), new KeyValuePair<string, string>("BETA", "two")], entries);
    }

    [Fact]
    public void IgnoresBlankLinesAndCommentLines()
    {
        var entries = DotEnvParser.Parse("\n# コメント\n   \n  # 字下げのコメント\nGAMMA=three\n");

        Assert.Equal([new KeyValuePair<string, string>("GAMMA", "three")], entries);
    }

    [Fact]
    public void TrimsSpacesAroundKeyAndValue()
    {
        var entries = DotEnvParser.Parse("  DELTA  =  four  \n");

        Assert.Equal([new KeyValuePair<string, string>("DELTA", "four")], entries);
    }

    [Fact]
    public void StripsMatchingSurroundingQuotes()
    {
        var entries = DotEnvParser.Parse("DOUBLE=\"dummy value\"\nSINGLE='dummy value'\n");

        Assert.Equal(
            [new KeyValuePair<string, string>("DOUBLE", "dummy value"), new KeyValuePair<string, string>("SINGLE", "dummy value")],
            entries);
    }

    [Fact]
    public void KeepsUnmatchedQuotes()
    {
        var entries = DotEnvParser.Parse("ONE=\"open\nTWO='mixed\"\n");

        Assert.Equal([new KeyValuePair<string, string>("ONE", "\"open"), new KeyValuePair<string, string>("TWO", "'mixed\"")], entries);
    }

    [Fact]
    public void SplitsOnTheFirstEqualsSignOnly()
    {
        var entries = DotEnvParser.Parse("EPSILON=a=b=c\n");

        Assert.Equal([new KeyValuePair<string, string>("EPSILON", "a=b=c")], entries);
    }

    [Fact]
    public void AcceptsAnEmptyValue()
    {
        var entries = DotEnvParser.Parse("ZETA=\n");

        Assert.Equal([new KeyValuePair<string, string>("ZETA", string.Empty)], entries);
    }

    [Fact]
    public void SkipsLinesWithoutEqualsOrWithoutKey()
    {
        var entries = DotEnvParser.Parse("NOEQUALS\n=orphan\nETA=five\n");

        Assert.Equal([new KeyValuePair<string, string>("ETA", "five")], entries);
    }

    [Fact]
    public void AcceptsCrlfLineEndings()
    {
        var entries = DotEnvParser.Parse("THETA=six\r\nIOTA=seven\r\n");

        Assert.Equal([new KeyValuePair<string, string>("THETA", "six"), new KeyValuePair<string, string>("IOTA", "seven")], entries);
    }
}
