using System.Text;
using Barback.Core;

namespace Barback.Core.Tests;

public class CommandLineTests
{
    [Theory]
    [InlineData("", "\"\"")]
    [InlineData("simple", "simple")]
    [InlineData("hello world", "\"hello world\"")]
    [InlineData("a\"b", "\"a\\\"b\"")]
    public void QuoteFollowsCrtRules(string raw, string quoted) => Assert.Equal(quoted, WindowsCommandLine.Quote(raw));

    [Fact]
    public void TrailingSlashBeforeTheClosingQuoteIsEscaped() =>
        Assert.Equal("\"space " + new string('\\', 2) + "\"", WindowsCommandLine.Quote("space " + '\\'));

    [Fact]
    public void DirectMetacharactersAreNotShellExpanded()
    {
        var spec = new LaunchSpec { Executable = "C:\\tools\\node.exe", Arguments = ["|", ">", "$x", "%X%"] };
        var built = WindowsCommandLine.Build(spec, "C:\\Windows\\System32");
        Assert.EndsWith(" | > $x %X%", built.CommandLine);
        Assert.Equal(spec.Executable, built.Executable);
    }

    [Fact]
    public void PowerShellTextNeverLoadsAProfileOrBypassesPolicy()
    {
        var (exe, line) = WindowsCommandLine.Build(new() { Mode = ExecutionMode.PowerShellText, Executable = "powershell.exe", ScriptText = "'中文'" }, "system");
        Assert.Equal("powershell.exe", exe);
        Assert.Contains("-NoLogo -NoProfile -NonInteractive -EncodedCommand", line);
        Assert.DoesNotContain("Bypass", line);
        Assert.DoesNotContain("ExecutionPolicy", line);
        Assert.EndsWith(Convert.ToBase64String(Encoding.Unicode.GetBytes("'中文'")), line);
    }

    [Fact]
    public void PowerShellFileQuotesTheScriptAndArguments()
    {
        var spec = new LaunchSpec
        {
            Mode = ExecutionMode.PowerShellFile,
            Executable = "powershell.exe",
            ScriptPath = "C:\\scripts\\my script.ps1",
            Arguments = ["a b", "plain"]
        };
        var (_, line) = WindowsCommandLine.Build(spec, "system");
        Assert.Contains("-File \"C:\\scripts\\my script.ps1\" \"a b\" plain", line);
        Assert.Contains("-NoProfile -NonInteractive", line);
    }

    [Fact]
    public void CmdUsesCmdExeAndDoesNotInterpretTheScriptAsTheHostArguments()
    {
        var (exe, line) = WindowsCommandLine.Build(new() { Mode = ExecutionMode.Cmd, ScriptText = "echo hi" }, "system");
        Assert.Equal(Path.Combine("system", "cmd.exe"), exe);
        Assert.Contains("/d /s /c \"echo hi\"", line);
    }

    [Fact]
    public void BuildRejectsNulAndCommandLinesAtTheWindowsLimit()
    {
        Assert.Throws<ArgumentException>(() => WindowsCommandLine.Build(new() { Mode = ExecutionMode.Cmd, Executable = "cmd.exe", ScriptText = "echo\0hi" }, "system"));
        var huge = new LaunchSpec { Executable = "C:\\a.exe", Arguments = [new string('a', 40_000)] };
        var ex = Assert.Throws<ArgumentException>(() => WindowsCommandLine.Build(huge, "system"));
        Assert.Contains("Windows limits", ex.Message);
    }
}
