using Barback.Core;

namespace Barback.Core.Tests;

public class EnvironmentDraftTests
{
    [Fact]
    public void ParseKeepsLiteralValuesAndRejectsACaseConflict()
    {
        var parsed = EnvironmentDraft.Parse("Path=a\n\nPATH=b\nTOKEN=literal $x %X%  \n-OLD");
        Assert.Single(parsed.Errors);
        Assert.Equal(3, parsed.Errors[0].Line);
        Assert.Equal("literal $x %X%  ", parsed.Entries.Single(e => e.Key == "TOKEN").Value);
        Assert.True(parsed.Entries.Single(e => e.Key == "OLD").Remove);
        Assert.Null(parsed.Entries.Single(e => e.Key == "OLD").Value);
    }

    [Fact]
    public void SecretPrefixBlankLinesAndCrlfArePreserved()
    {
        var parsed = EnvironmentDraft.Parse("!TOKEN=secret\n\n-OLD\r\nPLAIN=a=b");
        Assert.Empty(parsed.Errors);
        var secret = parsed.Entries.Single(e => e.Key == "TOKEN");
        Assert.True(secret.Sensitive);
        Assert.Equal("secret", secret.Value);
        Assert.True(parsed.Entries.Single(e => e.Key == "OLD").Remove);
        Assert.Equal("a=b", parsed.Entries.Single(e => e.Key == "PLAIN").Value);
    }

    [Fact]
    public void NulInAValueIsRejectedWithoutKeepingTheEntry()
    {
        var parsed = EnvironmentDraft.Parse("A=b\0c\nOK=1");
        Assert.Contains(parsed.Errors, e => e.Message.Contains("NUL") && e.Line == 1);
        Assert.DoesNotContain(parsed.Entries, e => e.Key == "A");
        Assert.Equal("1", parsed.Entries.Single().Value);
    }

    [Theory]
    [InlineData(" FOO=1")]
    [InlineData("FOO =1")]
    [InlineData("-FOO ")]
    [InlineData("=value")]
    public void NamesWithSurroundingWhitespaceOrNoNameAreRejected(string line)
    {
        var parsed = EnvironmentDraft.Parse(line);
        Assert.Single(parsed.Errors);
        Assert.Empty(parsed.Entries);
        if (line != "=value") Assert.Contains("whitespace", parsed.Errors[0].Message);
    }

    [Fact]
    public void MergeHonorsLaterLayersRemoveAndEmpty()
    {
        var result = EnvironmentDraft.Merge(
            new Dictionary<string, string> { ["Path"] = "base", ["OLD"] = "old" },
            [new EnvironmentEntry("PATH", "app")],
            [new EnvironmentEntry("Path", "program"), new EnvironmentEntry("OLD", null, Remove: true), new EnvironmentEntry("EMPTY", "")]);
        Assert.Equal("program", result["PATH"]);
        Assert.False(result.ContainsKey("OLD"));
        Assert.Equal("", result["EMPTY"]);
        Assert.Equal(2, result.Count);
    }
}
