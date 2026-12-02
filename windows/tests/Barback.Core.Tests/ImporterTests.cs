using Barback.Core;

namespace Barback.Core.Tests;

public class ImporterTests
{
    [Fact]
    public void ImportIsDisabledAndFlagsDangerousUnsupportedFields()
    {
        var preview = SupervisorImporter.Preview("[include]\nfiles=/tmp/malicious\n[program:web]\ncommand=/bin/sh -c evil\nautostart=true\nuser=root\nprocess_name=%(program_name)s\n[program:web]\ncommand=x");
        Assert.Equal(2, preview.Count);
        Assert.All(preview, d =>
        {
            Assert.False(d.Config.Enabled);
            Assert.False(d.Config.Policy.Autostart);
            Assert.Equal(1, d.Config.Policy.StartSeconds);
        });
        Assert.Contains(preview[0].Issues, i => i.Field == "user" && i.Status == "Unsupported");
        Assert.Contains(preview[0].Issues, i => i.Field == "process_name" && i.Status == "Unsupported");
        Assert.Contains(preview[1].Issues, i => i.Field == "name");
        Assert.DoesNotContain(preview.SelectMany(d => d.Issues), i => i.Field == "files");
    }

    [Fact]
    public void ImporterMapsLogRotationStopWaitAndToleratesCaseWhitespaceAndInlineComments()
    {
        var preview = SupervisorImporter.Preview("[ program: web ]  \ncommand=x.exe ; the real command\nautorestart=TRUE\nstdout_logfile_maxbytes = 5MB ; rotate\nstdout_logfile_backups=2\nstopwaitsecs=30\n[program:big]\ncommand=y\nstdout_logfile_maxbytes=1GB\nstdout_logfile_backups=10\nautorestart=maybe\nstopwaitsecs=900\n[program:unlimited]\ncommand=z\nstdout_logfile_maxbytes=0\n");
        var web = preview[0];
        Assert.Equal("web", web.Config.Name);
        Assert.Equal("x.exe", web.OriginalCommand);
        Assert.Equal(RestartPolicy.Always, web.Config.Policy.Restart);
        Assert.Equal(5L * 1024 * 1024, web.Config.Launch.LogSegmentBytes);
        Assert.Equal(2, web.Config.Launch.LogSegments);
        Assert.Equal(30, web.Config.Launch.StopWaitSeconds);
        Assert.Contains(web.Issues, i => i.Field == "stdout_logfile_maxbytes" && i.Status == "Mapped");
        Assert.DoesNotContain(web.Issues, i => i.Field.StartsWith("stdout_logfile") && i.Status == "NeedsRepair");
        var big = preview[1];
        var defaults = new LaunchSpec();
        Assert.Equal(defaults.LogSegmentBytes, big.Config.Launch.LogSegmentBytes);
        Assert.Equal(defaults.StopWaitSeconds, big.Config.Launch.StopWaitSeconds);
        Assert.Equal(RestartPolicy.Unexpected, big.Config.Policy.Restart);
        Assert.Contains(big.Issues, i => i.Field == "stdout_logfile_maxbytes" && i.Status == "NeedsRepair");
        Assert.Contains(big.Issues, i => i.Field == "stopwaitsecs" && i.Status == "NeedsRepair");
        Assert.Contains(big.Issues, i => i.Field == "autorestart" && i.Status == "NeedsRepair");
        Assert.Contains(preview[2].Issues, i => i.Field == "stdout_logfile_maxbytes" && i.Status == "NeedsRepair");
        Assert.All(preview, d => Assert.DoesNotContain(ConfigurationValidator.Validate(d.Config, false), e => e.Field == "Logs"));
    }

    [Fact]
    public void CommentsDuplicateFieldsAndReviewOnlyKeysAreReported()
    {
        var preview = SupervisorImporter.Preview("; ignored\n# also ignored\n[program:job]\ncommand=x\nstopsignal=KILL\npriority=nope\ncommand=again\n");
        var job = Assert.Single(preview);
        Assert.Equal("x", job.OriginalCommand);
        Assert.Equal(999, job.Config.Priority);
        Assert.Contains(job.Issues, i => i.Field == "stopsignal" && i.Status == "NeedsRepair");
        Assert.Contains(job.Issues, i => i.Field == "priority" && i.Status == "NeedsRepair");
        Assert.Contains(job.Issues, i => i.Field == "command" && i.Status == "NeedsRepair" && i.Reason.Contains("Duplicate"));
    }

    [Fact]
    public void ImportOverOneMebibyteIsRejectedBeforeParsing() =>
        Assert.Throws<ArgumentException>(() => SupervisorImporter.Preview(new string('x', 1024 * 1024 + 1)));
}
