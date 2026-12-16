using System.Globalization;
using Gsr.Abstractions.Results;
using Gsr.Runtime.Worlds;

namespace Gsr.Host.Headless;

internal static class Program
{
    public static int Main(string[] args)
    {
        using CancellationTokenSource cancellation = new();
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += handler;
        try
        {
            return HeadlessCli.Run(args, Console.Out, Console.Error, cancellation.Token);
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }
}

/// <summary>
/// Hand-written, reflection-free command line front end for the headless host. Commands run synchronously in
/// one process, print a deterministic summary, observe cooperative cancellation at tick boundaries, and always
/// perform a graceful shutdown before returning an exit code.
/// </summary>
public static class HeadlessCli
{
    /// <summary>
    /// Parses and executes one CLI invocation against the supplied writers. Returns the process exit code.
    /// </summary>
    public static int Run(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args is null)
        {
            error.WriteLine("error: arguments are null.");
            return (int)HeadlessExitCode.UsageError;
        }

        CliParseResult parsed = CliParser.Parse(args);
        if (!parsed.Success)
        {
            error.WriteLine("error: " + parsed.ErrorMessage);
            error.WriteLine(CliText.Usage);
            return (int)HeadlessExitCode.UsageError;
        }

        CliOptions cliOptions = parsed.Options!;
        if (cliOptions.Command == CliCommand.Help)
        {
            output.WriteLine(CliText.Usage);
            return (int)HeadlessExitCode.Success;
        }

        if (cliOptions.Command == CliCommand.Version)
        {
            output.WriteLine("Gsr.Host.Headless " + HeadlessHostConstants.CliVersion);
            return (int)HeadlessExitCode.Success;
        }

        Result<HeadlessHost> created = HeadlessHost.Create(cliOptions.ToHostOptions());
        if (!created.IsSuccess)
        {
            error.WriteLine(FormatError(created.Error));
            return (int)HeadlessExitCode.ConfigurationError;
        }

        using HeadlessHost host = created.Value;
        HeadlessOperationResult result;
        try
        {
            result = ExecutePipeline(host, cliOptions, cancellationToken);
        }
        catch (Exception exception)
        {
            GsrError unexpected = new(
                ErrorCode.InternalError,
                "Headless CLI encountered an unexpected exception.",
                exception.GetType().Name + ": " + exception.Message);
            result = new HeadlessOperationResult(
                false,
                HeadlessExitCode.RuntimeError,
                unexpected,
                host.GetSummary());
        }

        WriteSummary(output, cliOptions.Command, result.Summary);
        if (!result.Succeeded && result.Error is GsrError operationError)
        {
            error.WriteLine(FormatError(operationError));
        }

        HeadlessOperationResult shutdown = host.Shutdown();
        if (!shutdown.Succeeded && shutdown.Error is GsrError shutdownError)
        {
            error.WriteLine("error: shutdown failed: " + FormatGsrError(shutdownError));
            if (result.Succeeded)
            {
                result = shutdown;
            }
        }

        return (int)result.ExitCode;
    }

    private static HeadlessOperationResult ExecutePipeline(
        HeadlessHost host,
        CliOptions options,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Cancelled(host);
        }

        HeadlessOperationResult result = options.LoadBefore || options.Command == CliCommand.Load
            ? host.RestoreLatest()
            : host.StartNewWorld();
        if (!result.Succeeded)
        {
            return result;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Cancelled(host);
        }

        if (options.SaveAfter is int saveAfter)
        {
            if (saveAfter > 0)
            {
                result = host.RunTicks(saveAfter, cancellationToken);
                if (!result.Succeeded)
                {
                    return result;
                }
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return Cancelled(host);
            }

            result = host.SaveSnapshot();
            if (!result.Succeeded)
            {
                return result;
            }

            int remaining = options.Ticks - saveAfter;
            if (remaining > 0)
            {
                result = host.RunTicks(remaining, cancellationToken);
                if (!result.Succeeded)
                {
                    return result;
                }
            }
        }
        else if (options.Ticks > 0)
        {
            result = host.RunTicks(options.Ticks, cancellationToken);
            if (!result.Succeeded)
            {
                return result;
            }
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Cancelled(host);
        }

        if (options.Command == CliCommand.Save)
        {
            result = host.SaveSnapshot();
            if (!result.Succeeded)
            {
                return result;
            }
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Cancelled(host);
        }

        if (options.Pause || options.Command == CliCommand.Pause)
        {
            result = host.Pause();
            if (!result.Succeeded)
            {
                return result;
            }
        }

        if (options.Resume || options.Command == CliCommand.Resume)
        {
            result = host.Resume();
            if (!result.Succeeded)
            {
                return result;
            }
        }

        return result;
    }

    private static HeadlessOperationResult Cancelled(HeadlessHost host)
    {
        GsrError error = new(
            ErrorCode.InvalidState,
            "Operation was cancelled by the caller.",
            "Cancellation observed at a tick boundary.");
        return new HeadlessOperationResult(
            false,
            HeadlessExitCode.Cancelled,
            error,
            host.GetSummary());
    }

    private static void WriteSummary(TextWriter output, CliCommand command, HeadlessHostSummary summary)
    {
        output.WriteLine("Command=" + command.ToString().ToLowerInvariant());
        output.WriteLine("WorldId=" + HeadlessHostConstants.FormatWorldId(summary.WorldId));
        output.WriteLine("WorldSeed=" + summary.WorldSeed.ToString(CultureInfo.InvariantCulture));
        output.WriteLine("WorldEpoch=" + summary.WorldEpoch.ToString(CultureInfo.InvariantCulture));
        output.WriteLine("State=" + summary.State);
        output.WriteLine("CompletedTick=" + summary.CompletedTick.ToString(CultureInfo.InvariantCulture));
        output.WriteLine("StateHash=" + summary.StateHash);
        output.WriteLine("CommandAccepted=" + summary.CommandAcceptedCount.ToString(CultureInfo.InvariantCulture));
        output.WriteLine("CommandRejected=" + summary.CommandRejectedCount.ToString(CultureInfo.InvariantCulture));
        output.WriteLine("DiagnosticErrors=" + summary.DiagnosticErrorCount.ToString(CultureInfo.InvariantCulture));
        output.WriteLine("Faulted=" + (summary.Faulted ? "true" : "false"));
        output.WriteLine("SnapshotDirectory=" + summary.SnapshotDirectory);
        output.WriteLine("SnapshotSaves=" + summary.SnapshotSaveCount.ToString(CultureInfo.InvariantCulture));
        output.WriteLine("SnapshotRestores=" + summary.SnapshotRestoreCount.ToString(CultureInfo.InvariantCulture));
        output.WriteLine("LastSavedTick=" + (summary.LastSavedTick?.ToString(CultureInfo.InvariantCulture) ?? "none"));
        output.WriteLine("LastRestoredTick=" + (summary.LastRestoredTick?.ToString(CultureInfo.InvariantCulture) ?? "none"));
        output.WriteLine("LoadedMods=" + summary.LoadedModCount.ToString(CultureInfo.InvariantCulture));
        output.WriteLine(
            "DiagnosticElapsedMilliseconds=" +
            summary.DiagnosticElapsedMilliseconds.ToString(CultureInfo.InvariantCulture));
        if (summary.LastFaultReportPath is not null)
        {
            output.WriteLine("FaultReport=" + summary.LastFaultReportPath);
        }

        if (summary.LastError is GsrError lastError)
        {
            output.WriteLine("LastError=" + FormatGsrError(lastError));
        }
    }

    private static string FormatError(GsrError error)
    {
        return "error: " + FormatGsrError(error);
    }

    private static string FormatGsrError(GsrError error)
    {
        string text = error.Code + ": " + error.Message;
        return string.IsNullOrWhiteSpace(error.Detail) ? text : text + " (" + error.Detail + ")";
    }
}

internal enum CliCommand
{
    Help,
    Version,
    Start,
    Run,
    Save,
    Load,
    Pause,
    Resume,
}

internal sealed record CliOptions
{
    public CliCommand Command { get; init; }

    public string WorldName { get; init; } = "default";

    public ulong Seed { get; init; } = 1;

    public ulong Epoch { get; init; } = 1;

    public string SnapshotDirectory { get; init; } = "gsr-snapshots";

    public int Ticks { get; init; }

    public bool LoadBefore { get; init; }

    public bool Pause { get; init; }

    public bool Resume { get; init; }

    public int? SaveAfter { get; init; }

    public IReadOnlyList<HeadlessModRequest> ModRequests { get; init; } = Array.Empty<HeadlessModRequest>();

    public HeadlessHostOptions ToHostOptions()
    {
        return new HeadlessHostOptions
        {
            WorldName = WorldName,
            Seed = Seed,
            Epoch = Epoch,
            SnapshotDirectory = SnapshotDirectory,
            ModRequests = ModRequests.Count == 0 ? null : ModRequests,
        };
    }
}

internal sealed class CliParseResult
{
    private CliParseResult(bool success, CliOptions? options, string? errorMessage)
    {
        Success = success;
        Options = options;
        ErrorMessage = errorMessage;
    }

    public bool Success { get; }

    public CliOptions? Options { get; }

    public string? ErrorMessage { get; }

    public static CliParseResult Ok(CliOptions options)
    {
        return new CliParseResult(true, options, null);
    }

    public static CliParseResult Fail(string message)
    {
        return new CliParseResult(false, null, message);
    }
}

internal static class CliParser
{
    public static CliParseResult Parse(string[] args)
    {
        if (args.Length == 0)
        {
            return CliParseResult.Fail("No command specified.");
        }

        string first = args[0];
        if (IsHelpToken(first))
        {
            return CliParseResult.Ok(new CliOptions { Command = CliCommand.Help });
        }

        if (IsVersionToken(first))
        {
            return CliParseResult.Ok(new CliOptions { Command = CliCommand.Version });
        }

        CliCommand command;
        switch (first.ToLowerInvariant())
        {
            case "start":
                command = CliCommand.Start;
                break;
            case "run":
                command = CliCommand.Run;
                break;
            case "save":
                command = CliCommand.Save;
                break;
            case "load":
                command = CliCommand.Load;
                break;
            case "pause":
                command = CliCommand.Pause;
                break;
            case "resume":
                command = CliCommand.Resume;
                break;
            case "help":
                command = CliCommand.Help;
                break;
            case "version":
                command = CliCommand.Version;
                break;
            default:
                return CliParseResult.Fail("Unknown command '" + first + "'.");
        }

        if (command == CliCommand.Help)
        {
            return CliParseResult.Ok(new CliOptions { Command = CliCommand.Help });
        }

        if (command == CliCommand.Version)
        {
            return CliParseResult.Ok(new CliOptions { Command = CliCommand.Version });
        }

        string worldName = "default";
        ulong seed = 1;
        ulong epoch = 1;
        string snapshotDirectory = "gsr-snapshots";
        int ticks = 0;
        int? saveAfter = null;
        bool loadBefore = false;
        bool pause = false;
        bool resume = false;
        List<HeadlessModRequest> mods = new();

        for (int index = 1; index < args.Length; index++)
        {
            string token = args[index];
            switch (token)
            {
                case "--help":
                case "-h":
                    return CliParseResult.Ok(new CliOptions { Command = CliCommand.Help });
                case "--version":
                    return CliParseResult.Ok(new CliOptions { Command = CliCommand.Version });
                case "--ticks":
                    {
                        if (!TryReadValue(args, ref index, token, out string value, out string? error) ||
                            !TryParseNonNegativeInt(value, out ticks))
                        {
                            return CliParseResult.Fail(error ?? "Invalid --ticks value '" + args[index] + "'.");
                        }

                        break;
                    }

                case "--seed":
                    {
                        if (!TryReadValue(args, ref index, token, out string value, out string? error) ||
                            !ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out seed))
                        {
                            return CliParseResult.Fail(error ?? "Invalid --seed value '" + args[index] + "'.");
                        }

                        break;
                    }

                case "--world":
                    {
                        if (!TryReadValue(args, ref index, token, out string value, out string? error))
                        {
                            return CliParseResult.Fail(error!);
                        }

                        if (string.IsNullOrWhiteSpace(value))
                        {
                            return CliParseResult.Fail("--world requires a non-empty value.");
                        }

                        worldName = value;
                        break;
                    }

                case "--epoch":
                    {
                        if (!TryReadValue(args, ref index, token, out string value, out string? error) ||
                            !ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out epoch))
                        {
                            return CliParseResult.Fail(error ?? "Invalid --epoch value '" + args[index] + "'.");
                        }

                        break;
                    }

                case "--snapshot-dir":
                    {
                        if (!TryReadValue(args, ref index, token, out string value, out string? error))
                        {
                            return CliParseResult.Fail(error!);
                        }

                        if (string.IsNullOrWhiteSpace(value))
                        {
                            return CliParseResult.Fail("--snapshot-dir requires a non-empty value.");
                        }

                        snapshotDirectory = value;
                        break;
                    }

                case "--save-after":
                    {
                        if (!TryReadValue(args, ref index, token, out string value, out string? error) ||
                            !TryParseNonNegativeInt(value, out int parsedSaveAfter))
                        {
                            return CliParseResult.Fail(error ?? "Invalid --save-after value '" + args[index] + "'.");
                        }

                        saveAfter = parsedSaveAfter;
                        break;
                    }

                case "--load":
                    loadBefore = true;
                    break;
                case "--pause":
                    pause = true;
                    break;
                case "--resume":
                    resume = true;
                    break;
                case "--mod":
                    {
                        if (!TryReadValue(args, ref index, token, out string value, out string? error))
                        {
                            return CliParseResult.Fail(error!);
                        }

                        int separator = value.IndexOf('@');
                        if (separator <= 0 || separator == value.Length - 1)
                        {
                            return CliParseResult.Fail("--mod value must have the form <id>@<version>.");
                        }

                        string modId = value.Substring(0, separator).Trim();
                        string version = value.Substring(separator + 1).Trim();
                        if (modId.Length == 0 || version.Length == 0)
                        {
                            return CliParseResult.Fail("--mod value must have the form <id>@<version>.");
                        }

                        mods.Add(new HeadlessModRequest(modId, version));
                        break;
                    }

                default:
                    return CliParseResult.Fail(
                        token.StartsWith("-", StringComparison.Ordinal)
                            ? "Unknown option '" + token + "'."
                            : "Unexpected argument '" + token + "'.");
            }
        }

        if (command == CliCommand.Start && loadBefore)
        {
            return CliParseResult.Fail("start does not accept --load; use the load command.");
        }

        if (command == CliCommand.Pause)
        {
            pause = true;
        }

        if (command == CliCommand.Resume)
        {
            pause = true;
            resume = true;
        }

        if (resume && !pause)
        {
            return CliParseResult.Fail("--resume requires --pause or the resume command.");
        }

        if (saveAfter is int saveAfterValue && saveAfterValue > ticks)
        {
            return CliParseResult.Fail("--save-after must be between 0 and --ticks.");
        }

        return CliParseResult.Ok(new CliOptions
        {
            Command = command,
            WorldName = worldName,
            Seed = seed,
            Epoch = epoch,
            SnapshotDirectory = snapshotDirectory,
            Ticks = ticks,
            LoadBefore = loadBefore,
            Pause = pause,
            Resume = resume,
            SaveAfter = saveAfter,
            ModRequests = Array.AsReadOnly(mods.ToArray()),
        });
    }

    private static bool IsHelpToken(string token)
    {
        return string.Equals(token, "--help", StringComparison.Ordinal) ||
            string.Equals(token, "-h", StringComparison.Ordinal);
    }

    private static bool IsVersionToken(string token)
    {
        return string.Equals(token, "--version", StringComparison.Ordinal);
    }

    private static bool TryReadValue(
        string[] args,
        ref int index,
        string option,
        out string value,
        out string? error)
    {
        if (index + 1 >= args.Length)
        {
            value = string.Empty;
            error = option + " requires a value.";
            return false;
        }

        value = args[index + 1];
        index++;
        error = null;
        return true;
    }

    private static bool TryParseNonNegativeInt(string value, out int parsed)
    {
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed) && parsed >= 0;
    }
}

internal static class CliText
{
    public const string Usage =
        "Usage:\n" +
        "  gsr-headless <command> [options]\n" +
        "\n" +
        "Commands:\n" +
        "  start     Start a new deterministic world and optionally run ticks.\n" +
        "  run       Start a new world (or load with --load) and optionally run ticks.\n" +
        "  save      Start/load, optionally run ticks, then save a snapshot.\n" +
        "  load      Restore the latest snapshot for the configured world.\n" +
        "  pause     Start/load, optionally run ticks, then pause the world.\n" +
        "  resume    Start/load, optionally run ticks, then pause and resume the world.\n" +
        "  help      Show this help text.\n" +
        "  version   Show the host version.\n" +
        "\n" +
        "Options:\n" +
        "  --ticks <N>           Ticks to run (default 0, non-negative).\n" +
        "  --seed <U>            Deterministic world seed (default 1).\n" +
        "  --world <name>        Deterministic world name (default \"default\").\n" +
        "  --epoch <U>           Initial world epoch for a new world (default 1).\n" +
        "  --snapshot-dir <dir>  Snapshot root directory (default \"gsr-snapshots\").\n" +
        "  --load                Restore the latest snapshot instead of starting a new world.\n" +
        "  --save-after <N>      Save a snapshot after N ticks (0 <= N <= ticks).\n" +
        "  --pause               Pause after ticks/save.\n" +
        "  --resume              Resume after a pause (requires --pause or resume command).\n" +
        "  --mod <id@version>    Request a mod package load (requires a configured package source).\n" +
        "  --help, -h            Show help.\n" +
        "  --version             Show version.\n" +
        "\n" +
        "Exit codes: 0 success, 2 configuration, 3 usage, 4 world faulted, 5 runtime, 6 snapshot, 7 restore, 130 cancelled.";
}
