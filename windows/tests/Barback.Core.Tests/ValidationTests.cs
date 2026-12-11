using Barback.Core;

namespace Barback.Core.Tests;

public class ValidationTests
{
    private static ProgramConfig Off(LaunchSpec? launch = null, Policy? policy = null) => new()
    {
        Name = "web",
        Enabled = false,
        Launch = launch ?? new(),
        Policy = policy ?? new()
    };

    private static LaunchSpec Launch(string root) => new()
    {
        Executable = Path.Combine(root, "fixture.exe"),
        WorkingDirectory = root,
        ScriptPath = Path.Combine(root, "script.ps1"),
        ScriptText = "echo ok"
    };

    private static string Workspace()
    {
        var root = Path.Combine(Path.GetTempPath(), "barback-validate-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "fixture.exe"), "");
        File.WriteAllText(Path.Combine(root, "script.ps1"), "");
        return root;
    }

    [Fact]
    public void DisabledDraftWithDefaultsIsAccepted() => Assert.Empty(ConfigurationValidator.Validate(Off(), false));

    [Fact]
    public void DisabledDraftSkipsPathChecksThatAnEnabledDraftRequires()
    {
        var missing = Off(new LaunchSpec
        {
            Executable = Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid() + ".exe"),
            WorkingDirectory = Path.Combine(Path.GetTempPath(), "no-such-dir-" + Guid.NewGuid())
        });
        Assert.Empty(ConfigurationValidator.Validate(missing, false));
        Assert.Contains(ConfigurationValidator.Validate(missing with { Enabled = true }, false), e => e.Field == "WorkingDirectory");
        Assert.Contains(ConfigurationValidator.Validate(missing, true), e => e.Field == "Executable");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public void NameMustContainVisibleCharacters(string name) =>
        Assert.Contains(ConfigurationValidator.Validate(Off() with { Name = name }, false), e => e.Field == "Name" && e.Message.Contains("1–200"));

    [Fact]
    public void NameLengthAllowsTwoHundredAndRejectsTwoHundredOne()
    {
        Assert.Empty(ConfigurationValidator.Validate(Off() with { Name = new string('a', 200) }, false));
        Assert.Contains(ConfigurationValidator.Validate(Off() with { Name = new string('a', 201) }, false), e => e.Field == "Name");
    }

    [Theory]
    [InlineData("name")]
    [InlineData("group")]
    [InlineData("notes")]
    public void NulInIdentityFieldsIsRejected(string which)
    {
        var draft = which switch
        {
            "name" => Off() with { Name = "a\0b" },
            "group" => Off() with { Group = "\0" },
            _ => Off() with { Notes = "\0" }
        };
        Assert.Contains(ConfigurationValidator.Validate(draft, false), e => e.Field == "Name" && e.Message.Contains("NUL"));
    }

    [Fact]
    public void ArgumentsAndScriptTextMustBeNulFree()
    {
        Assert.Contains(ConfigurationValidator.Validate(Off(new() { Arguments = ["a\0"] }), false), e => e.Field == "Arguments" && e.Message.Contains("NUL"));
        Assert.Contains(ConfigurationValidator.Validate(Off(new() { ScriptText = "\0" }), false), e => e.Field == "Arguments");
        Assert.Empty(ConfigurationValidator.Validate(Off(new() { Arguments = ["a b"] }), false));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-0.1)]
    [InlineData(300.1)]
    public void StopWaitRejectsNonFiniteAndOutOfRange(double seconds)
    {
        var launch = new LaunchSpec { StopWaitSeconds = seconds };
        Assert.Contains(ConfigurationValidator.Validate(Off(launch), false), e => e.Field == "StopWaitSeconds");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(300)]
    public void StopWaitAcceptsTheClosedInterval(double seconds) =>
        Assert.Empty(ConfigurationValidator.Validate(Off(new() { StopWaitSeconds = seconds }), false));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-1)]
    [InlineData(3600.1)]
    public void StartSecondsRejectsNonFiniteAndOutOfRange(double seconds) =>
        Assert.Contains(ConfigurationValidator.Validate(Off(policy: new() { StartSeconds = seconds }), false), e => e.Field == "StartSeconds");

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void StartRetriesRejectsOutOfRange(int retries) =>
        Assert.Contains(ConfigurationValidator.Validate(Off(policy: new() { StartRetries = retries }), false), e => e.Field == "StartRetries");

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void StartRetriesAcceptsTheClosedInterval(int retries) =>
        Assert.Empty(ConfigurationValidator.Validate(Off(policy: new() { StartRetries = retries }), false));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-1)]
    public void TimeoutMustBeFiniteAndNonNegative(double seconds) =>
        Assert.Contains(ConfigurationValidator.Validate(Off(policy: new() { TimeoutSeconds = seconds }), false), e => e.Field == "Timeout");

    [Fact]
    public void BackoffRequiresAPositiveBaseAndAMaxAtLeastThatBase()
    {
        Assert.Contains(ConfigurationValidator.Validate(Off(policy: new() { BackoffBaseSeconds = 0 }), false), e => e.Field == "Backoff");
        Assert.Contains(ConfigurationValidator.Validate(Off(policy: new() { BackoffBaseSeconds = double.NaN }), false), e => e.Field == "Backoff");
        Assert.Contains(ConfigurationValidator.Validate(Off(policy: new() { BackoffBaseSeconds = 5, BackoffMaxSeconds = 4 }), false), e => e.Field == "Backoff");
        Assert.Empty(ConfigurationValidator.Validate(Off(policy: new() { BackoffBaseSeconds = 5, BackoffMaxSeconds = 5 }), false));
    }

    [Theory]
    [InlineData(0, 600)]
    [InlineData(10, 0)]
    [InlineData(10, double.NaN)]
    public void StormLimitsMustBePositive(int limit, double window) =>
        Assert.Contains(ConfigurationValidator.Validate(Off(policy: new() { StormLimit = limit, StormWindowSeconds = window }), false), e => e.Field == "Storm");

    [Fact]
    public void HistoryNeedsAtLeastOneExpectedCodeAndABoundedLimit()
    {
        Assert.Contains(ConfigurationValidator.Validate(Off(policy: new() { ExpectedCodes = [] }), false), e => e.Field == "History");
        Assert.Contains(ConfigurationValidator.Validate(Off(policy: new() { HistoryLimit = 0 }), false), e => e.Field == "History");
        Assert.Contains(ConfigurationValidator.Validate(Off(policy: new() { HistoryLimit = 10001 }), false), e => e.Field == "History");
        Assert.Empty(ConfigurationValidator.Validate(Off(policy: new() { HistoryLimit = 1, ExpectedCodes = [0, 0xC000013A] }), false));
        Assert.Empty(ConfigurationValidator.Validate(Off(policy: new() { HistoryLimit = 10000 }), false));
    }

    [Theory]
    [InlineData(65536L, 0, true)]
    [InlineData(65535L, 0, false)]
    [InlineData(256L * 1024 * 1024, 0, true)]
    [InlineData(256L * 1024 * 1024 + 1, 0, false)]
    [InlineData(10L * 1024 * 1024, 20, true)]
    [InlineData(10L * 1024 * 1024, 21, false)]
    [InlineData(25L * 1024 * 1024, 9, true)]
    [InlineData(26L * 1024 * 1024, 9, false)]
    public void LogBudgetBoundaries(long segmentBytes, int segments, bool valid)
    {
        var errors = ConfigurationValidator.Validate(Off(new() { LogSegmentBytes = segmentBytes, LogSegments = segments }), false);
        Assert.Equal(valid, errors.All(e => e.Field != "Logs"));
        if (!valid && segmentBytes is >= ConfigurationValidator.MinLogSegmentBytes and <= ConfigurationValidator.MaxLogSegmentBytes
            && segments is >= 0 and <= ConfigurationValidator.MaxLogSegments)
            Assert.Contains(errors, e => e.Message.Contains("too large"));
    }

    [Fact]
    public void UnsupportedEncodingIsReported() =>
        Assert.Contains(ConfigurationValidator.Validate(Off(new() { EncodingCodePage = 999999 }), false), e => e.Field == "Encoding");

    [Fact]
    public void EnvironmentNamesMustBeTrimmedUniqueAndFreeOfNul()
    {
        Assert.Contains(ConfigurationValidator.Validate(Off(new() { Environment = [new("", "1")] }), false), e => e.Message.Contains("Invalid variable name"));
        Assert.Contains(ConfigurationValidator.Validate(Off(new() { Environment = [new("A=B", "1")] }), false), e => e.Message.Contains("Invalid variable name"));
        Assert.Contains(ConfigurationValidator.Validate(Off(new() { Environment = [new(" Path", "1")] }), false), e => e.Message.Contains("Invalid variable name"));
        Assert.Contains(ConfigurationValidator.Validate(Off(new() { Environment = [new("Path", "a"), new("PATH", "b")] }), false), e => e.Message.Contains("Duplicate"));
        Assert.Contains(ConfigurationValidator.Validate(Off(new() { Environment = [new("TOKEN", "a\0b")] }), false), e => e.Field == "Environment" && e.Message.Contains("NUL"));
        Assert.Empty(ConfigurationValidator.Validate(Off(new() { Environment = [new("TOKEN", "literal $x %X%")] }), false));
    }

    [Fact]
    public void NeedsInputBlocksLaunchAndEnabledProgramsButNotADisabledDraft()
    {
        var draft = Off(new() { Environment = [new("TOKEN", null, Sensitive: true, NeedsInput: true)] });
        Assert.Empty(ConfigurationValidator.Validate(draft, false));
        Assert.Contains(ConfigurationValidator.Validate(draft with { Enabled = true }, false), e => e.Message.Contains("re-entry"));
        Assert.Contains(ConfigurationValidator.Validate(draft, true), e => e.Message.Contains("re-entry"));
    }

    [Fact]
    public void LaunchRequiresAnExistingDirectoryAndExeUnlessTheModeDoesNotUseOne()
    {
        var root = Workspace();
        try
        {
            Assert.Empty(ConfigurationValidator.Validate(Off(Launch(root)) with { Enabled = true }, true));
            var upperPath = Path.Combine(root, "tool.EXE");
            File.Copy(Path.Combine(root, "fixture.exe"), upperPath);
            Assert.Empty(ConfigurationValidator.Validate(Off(Launch(root) with { Executable = upperPath }), true));

            Assert.Contains(ConfigurationValidator.Validate(Off(Launch(root) with { WorkingDirectory = "relative" }), true), e => e.Field == "WorkingDirectory");
            var fileAsDir = Path.Combine(root, "not-a-directory");
            File.WriteAllText(fileAsDir, "x");
            Assert.Contains(ConfigurationValidator.Validate(Off(Launch(root) with { WorkingDirectory = fileAsDir }), true), e => e.Field == "WorkingDirectory");

            Assert.Contains(ConfigurationValidator.Validate(Off(Launch(root) with { Executable = Path.Combine(root, "missing.exe") }), true), e => e.Field == "Executable");
            var bin = Path.Combine(root, "tool.bin");
            File.WriteAllText(bin, "");
            Assert.Contains(ConfigurationValidator.Validate(Off(Launch(root) with { Executable = bin }), true), e => e.Message.Contains(".exe"));

            var cmd = Launch(root) with { Mode = ExecutionMode.Cmd, Executable = "", ScriptText = "echo hi" };
            Assert.DoesNotContain(ConfigurationValidator.Validate(Off(cmd), true), e => e.Field == "Executable");
            Assert.Contains(ConfigurationValidator.Validate(Off(cmd with { ScriptText = "  " }), true), e => e.Field == "ScriptText");
            Assert.Contains(ConfigurationValidator.Validate(Off(cmd with { WorkingDirectory = @"\\server\share" }), true), e => e.Message.Contains("cmd requires a local working directory"));

            var psFile = Launch(root) with { Mode = ExecutionMode.PowerShellFile, ScriptPath = Path.Combine(root, "missing.ps1") };
            Assert.Contains(ConfigurationValidator.Validate(Off(psFile), true), e => e.Field == "ScriptPath");
            var psText = Launch(root) with { Mode = ExecutionMode.PowerShellText, ScriptText = "" };
            Assert.Contains(ConfigurationValidator.Validate(Off(psText), true), e => e.Field == "ScriptText");
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void LaunchSpecDefaultStopWaitIsShortenedForPowerShellModes()
    {
        Assert.Equal(10, LaunchSpec.DefaultStopWaitSeconds(ExecutionMode.Direct));
        Assert.Equal(10, LaunchSpec.DefaultStopWaitSeconds(ExecutionMode.Cmd));
        Assert.Equal(2, LaunchSpec.DefaultStopWaitSeconds(ExecutionMode.PowerShellFile));
        Assert.Equal(2, LaunchSpec.DefaultStopWaitSeconds(ExecutionMode.PowerShellText));
    }

    [Fact]
    public void LocalizationResourcesHaveExactParityAndCoverAllValidationAndCoreErrorCodes()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Barback.App", "Resources"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var resourcesDir = Path.Combine(dir!.FullName, "src", "Barback.App", "Resources");
        static HashSet<string> Keys(string path)
        {
            var doc = System.Xml.Linq.XDocument.Load(path);
            var list = doc.Root!.Elements("data").Select(e => e.Attribute("name")!.Value).ToList();
            Assert.Equal(list.Count, list.Distinct(StringComparer.Ordinal).Count());
            return [.. list];
        }
        var en = Keys(Path.Combine(resourcesDir, "Strings.resx"));
        var zh = Keys(Path.Combine(resourcesDir, "Strings.zh-Hans.resx"));
        Assert.Equal(en, zh);

        // Every CoreErrorCodes constant must exist in both resource files.
        var coreCodes = typeof(CoreErrorCodes).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Select(f => (string)f.GetRawConstantValue()!).ToArray();
        Assert.NotEmpty(coreCodes);
        foreach (var code in coreCodes) Assert.Contains(code, en);

        // Exercise every validation path and confirm both Field and Code exist in resx.
        var samples = new List<FieldError>();
        samples.AddRange(ConfigurationValidator.Validate(Off() with { Name = "" }, false));
        samples.AddRange(ConfigurationValidator.Validate(Off() with { Name = "a\0b" }, false));
        samples.AddRange(ConfigurationValidator.Validate(Off(new() { Arguments = ["a\0"] }), false));
        samples.AddRange(ConfigurationValidator.Validate(Off(new() { StopWaitSeconds = -1, EncodingCodePage = 999999, LogSegmentBytes = 1, LogSegments = 99 }), false));
        samples.AddRange(ConfigurationValidator.Validate(Off(new() { LogSegmentBytes = 256L * 1024 * 1024, LogSegments = 2 }), false));
        samples.AddRange(ConfigurationValidator.Validate(Off(policy: new() { StartSeconds = -1, StartRetries = -1, TimeoutSeconds = -1, BackoffBaseSeconds = 0, StormLimit = 0, ExpectedCodes = [] }), false));
        samples.AddRange(ConfigurationValidator.Validate(Off(new() { Environment = [new("", "1"), new("A", "1"), new("a", "2"), new("B", "x\0y"), new("S", null, Sensitive: true, NeedsInput: true)] }) with { Enabled = true }, true));
        samples.AddRange(ConfigurationValidator.Validate(Off(new() { Mode = ExecutionMode.PowerShellFile, WorkingDirectory = "rel", Executable = "rel", ScriptPath = "rel" }), true));
        samples.AddRange(ConfigurationValidator.Validate(Off(new() { Mode = ExecutionMode.Cmd, WorkingDirectory = @"\\server\share", ScriptText = "" }), true));
        samples.AddRange(EnvironmentDraft.Parse("=v\n A=1\nB=x\0y").Errors);
        Assert.NotEmpty(samples);
        foreach (var error in samples)
        {
            Assert.False(string.IsNullOrWhiteSpace(error.Code), $"Missing Code for {error.Field}: {error.Message}");
            Assert.Contains(error.Code!, en);
            Assert.Contains(error.Field, en);
        }
    }
}
