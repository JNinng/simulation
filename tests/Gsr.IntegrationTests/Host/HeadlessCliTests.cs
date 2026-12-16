using Gsr.Host.Headless;
using Xunit;

namespace Gsr.IntegrationTests.Host;

public sealed class HeadlessCliTests
{
    [Fact]
    public void Run_HelpOption_ReturnsSuccessAndPrintsUsage()
    {
        StringWriter output = new();
        StringWriter error = new();

        int exitCode = HeadlessCli.Run(new[] { "--help" }, output, error);

        Assert.Equal((int)HeadlessExitCode.Success, exitCode);
        Assert.Contains("Usage:", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("--ticks", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, error.ToString());
    }

    [Fact]
    public void Run_VersionCommand_ReturnsSuccessAndPrintsVersion()
    {
        StringWriter output = new();
        StringWriter error = new();

        int exitCode = HeadlessCli.Run(new[] { "version" }, output, error);

        Assert.Equal((int)HeadlessExitCode.Success, exitCode);
        Assert.Contains("Gsr.Host.Headless", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, error.ToString());
    }

    [Fact]
    public void Run_TicksCommandRepeatedWithSameArguments_ProducesIdenticalSummary()
    {
        string root = CreateTempRoot();
        try
        {
            string[] args =
            {
                "run",
                "--ticks",
                "25",
                "--seed",
                "11",
                "--world",
                "cli-deterministic",
                "--snapshot-dir",
                root,
            };
            StringWriter firstOutput = new();
            StringWriter firstError = new();
            StringWriter secondOutput = new();
            StringWriter secondError = new();

            int firstExit = HeadlessCli.Run(args, firstOutput, firstError);
            int secondExit = HeadlessCli.Run(args, secondOutput, secondError);

            Assert.Equal((int)HeadlessExitCode.Success, firstExit);
            Assert.Equal((int)HeadlessExitCode.Success, secondExit);
            Assert.Equal(string.Empty, firstError.ToString());
            Assert.Equal(string.Empty, secondError.ToString());
            string firstSummary = firstOutput.ToString();
            string secondSummary = secondOutput.ToString();
            Assert.Equal("Active", GetValue(firstSummary, "State"));
            Assert.Equal("25", GetValue(firstSummary, "CompletedTick"));
            Assert.Equal(GetValue(firstSummary, "WorldId"), GetValue(secondSummary, "WorldId"));
            Assert.Equal(GetValue(firstSummary, "CompletedTick"), GetValue(secondSummary, "CompletedTick"));
            Assert.Equal(GetValue(firstSummary, "StateHash"), GetValue(secondSummary, "StateHash"));
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void Run_SaveThenLoadContinue_MatchesFreshRunSummaryHash()
    {
        string freshRoot = CreateTempRoot();
        string snapshotRoot = CreateTempRoot();
        try
        {
            StringWriter freshOutput = new();
            StringWriter freshError = new();
            int freshExit = HeadlessCli.Run(
                new[]
                {
                    "run",
                    "--ticks",
                    "15",
                    "--seed",
                    "13",
                    "--world",
                    "cli-continuation",
                    "--snapshot-dir",
                    freshRoot,
                },
                freshOutput,
                freshError);
            Assert.Equal((int)HeadlessExitCode.Success, freshExit);
            Assert.Equal(string.Empty, freshError.ToString());

            StringWriter saveOutput = new();
            StringWriter saveError = new();
            int saveExit = HeadlessCli.Run(
                new[]
                {
                    "save",
                    "--ticks",
                    "12",
                    "--seed",
                    "13",
                    "--world",
                    "cli-continuation",
                    "--snapshot-dir",
                    snapshotRoot,
                },
                saveOutput,
                saveError);
            Assert.Equal((int)HeadlessExitCode.Success, saveExit);
            Assert.Equal(string.Empty, saveError.ToString());
            Assert.Equal("1", GetValue(saveOutput.ToString(), "SnapshotSaves"));
            Assert.Equal("12", GetValue(saveOutput.ToString(), "LastSavedTick"));

            StringWriter loadOutput = new();
            StringWriter loadError = new();
            int loadExit = HeadlessCli.Run(
                new[]
                {
                    "load",
                    "--ticks",
                    "3",
                    "--seed",
                    "13",
                    "--world",
                    "cli-continuation",
                    "--snapshot-dir",
                    snapshotRoot,
                },
                loadOutput,
                loadError);

            Assert.Equal((int)HeadlessExitCode.Success, loadExit);
            Assert.Equal(string.Empty, loadError.ToString());
            string loadSummary = loadOutput.ToString();
            Assert.Equal("Active", GetValue(loadSummary, "State"));
            Assert.Equal("15", GetValue(loadSummary, "CompletedTick"));
            Assert.Equal("1", GetValue(loadSummary, "SnapshotRestores"));
            Assert.Equal("12", GetValue(loadSummary, "LastRestoredTick"));
            Assert.Equal(GetValue(freshOutput.ToString(), "StateHash"), GetValue(loadSummary, "StateHash"));
        }
        finally
        {
            DeleteTempRoot(freshRoot);
            DeleteTempRoot(snapshotRoot);
        }
    }

    [Fact]
    public void Run_PauseAndResumeOptions_ReportsExpectedFinalStates()
    {
        string root = CreateTempRoot();
        try
        {
            StringWriter pauseOutput = new();
            StringWriter pauseError = new();
            int pauseExit = HeadlessCli.Run(
                new[]
                {
                    "run",
                    "--ticks",
                    "4",
                    "--seed",
                    "3",
                    "--world",
                    "cli-pause",
                    "--snapshot-dir",
                    root,
                    "--pause",
                },
                pauseOutput,
                pauseError);

            Assert.Equal((int)HeadlessExitCode.Success, pauseExit);
            Assert.Equal(string.Empty, pauseError.ToString());
            Assert.Equal("Paused", GetValue(pauseOutput.ToString(), "State"));
            Assert.Equal("4", GetValue(pauseOutput.ToString(), "CompletedTick"));

            StringWriter resumeOutput = new();
            StringWriter resumeError = new();
            int resumeExit = HeadlessCli.Run(
                new[]
                {
                    "run",
                    "--ticks",
                    "4",
                    "--seed",
                    "3",
                    "--world",
                    "cli-pause",
                    "--snapshot-dir",
                    root,
                    "--pause",
                    "--resume",
                },
                resumeOutput,
                resumeError);

            Assert.Equal((int)HeadlessExitCode.Success, resumeExit);
            Assert.Equal(string.Empty, resumeError.ToString());
            Assert.Equal("Active", GetValue(resumeOutput.ToString(), "State"));
            Assert.Equal("4", GetValue(resumeOutput.ToString(), "CompletedTick"));

            StringWriter resumeCommandOutput = new();
            StringWriter resumeCommandError = new();
            int resumeCommandExit = HeadlessCli.Run(
                new[]
                {
                    "resume",
                    "--ticks",
                    "2",
                    "--seed",
                    "3",
                    "--world",
                    "cli-pause",
                    "--snapshot-dir",
                    root,
                },
                resumeCommandOutput,
                resumeCommandError);

            Assert.Equal((int)HeadlessExitCode.Success, resumeCommandExit);
            Assert.Equal(string.Empty, resumeCommandError.ToString());
            Assert.Equal("Active", GetValue(resumeCommandOutput.ToString(), "State"));
            Assert.Equal("2", GetValue(resumeCommandOutput.ToString(), "CompletedTick"));
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Theory]
    [InlineData("run --ticks abc")]
    [InlineData("run --ticks")]
    [InlineData("unknown-command")]
    [InlineData("run --resume")]
    [InlineData("start --load")]
    [InlineData("run --ticks 2 --save-after 3")]
    [InlineData("run --mod invalid")]
    public void Run_InvalidArguments_ReturnsUsageErrorAndWritesDiagnostic(string commandLine)
    {
        StringWriter output = new();
        StringWriter error = new();

        int exitCode = HeadlessCli.Run(commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries), output, error);

        Assert.Equal((int)HeadlessExitCode.UsageError, exitCode);
        Assert.Contains("error:", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, output.ToString());
    }

    [Fact]
    public void Run_InvalidConfiguration_ReturnsConfigurationError()
    {
        string root = CreateTempRoot();
        try
        {
            StringWriter output = new();
            StringWriter error = new();

            int exitCode = HeadlessCli.Run(
                new[]
                {
                    "run",
                    "--ticks",
                    "1",
                    "--epoch",
                    "0",
                    "--seed",
                    "5",
                    "--world",
                    "cli-config",
                    "--snapshot-dir",
                    root,
                },
                output,
                error);

            Assert.Equal((int)HeadlessExitCode.ConfigurationError, exitCode);
            Assert.Contains("Epoch", error.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, output.ToString());
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void Run_ModRequestWithoutPackageSource_ReturnsConfigurationError()
    {
        string root = CreateTempRoot();
        try
        {
            StringWriter output = new();
            StringWriter error = new();

            int exitCode = HeadlessCli.Run(
                new[]
                {
                    "run",
                    "--ticks",
                    "1",
                    "--seed",
                    "5",
                    "--world",
                    "cli-mod",
                    "--snapshot-dir",
                    root,
                    "--mod",
                    "demo.mod@1.0.0",
                },
                output,
                error);

            Assert.Equal((int)HeadlessExitCode.ConfigurationError, exitCode);
            Assert.Contains("ModPackageSource", error.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, output.ToString());
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void Run_CancelledToken_ReturnsCancelledExitCodeWithoutTicking()
    {
        string root = CreateTempRoot();
        try
        {
            using CancellationTokenSource cancellation = new();
            cancellation.Cancel();
            StringWriter output = new();
            StringWriter error = new();

            int exitCode = HeadlessCli.Run(
                new[]
                {
                    "run",
                    "--ticks",
                    "10",
                    "--seed",
                    "5",
                    "--world",
                    "cli-cancel",
                    "--snapshot-dir",
                    root,
                },
                output,
                error,
                cancellation.Token);

            Assert.Equal((int)HeadlessExitCode.Cancelled, exitCode);
            Assert.Contains("cancelled", error.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal("0", GetValue(output.ToString(), "CompletedTick"));
            if (Directory.Exists(root))
            {
                Assert.Empty(Directory.GetFiles(root, "snapshot.*.json", SearchOption.AllDirectories));
            }
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    private static string GetValue(string output, string key)
    {
        string prefix = key + "=";
        foreach (string rawLine in output.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                return line.Substring(prefix.Length);
            }
        }

        throw new InvalidOperationException("Output did not contain key '" + key + "'.");
    }

    private static string CreateTempRoot()
    {
        return Path.Combine(Path.GetTempPath(), "gsr-host-cli-" + Guid.NewGuid().ToString("N"));
    }

    private static void DeleteTempRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
