using System.Globalization;
using Gsr.Host.Headless;

namespace Gsr.Sample.HeadlessWorld;

internal static class Program
{
    private const string Usage =
        "Usage: Gsr.Sample.HeadlessWorld [options]\n" +
        "\n" +
        "Options:\n" +
        "  --ticks <N>           Ticks to run (default 1000, non-negative).\n" +
        "  --seed <U>            Deterministic seed (default 42).\n" +
        "  --world <name>        Deterministic world name (default \"sample\").\n" +
        "  --snapshot-dir <dir>  Snapshot directory (default under the system temp directory).\n" +
        "  --help, -h            Show help.\n" +
        "  --version             Show version.";

    public static int Main(string[] args)
    {
        string worldName = "sample";
        ulong seed = 42;
        int ticks = 1000;
        string? snapshotDirectory = null;

        for (int index = 0; index < args.Length; index++)
        {
            string token = args[index];
            switch (token)
            {
                case "--help":
                case "-h":
                    Console.WriteLine(Usage);
                    return (int)HeadlessExitCode.Success;
                case "--version":
                    Console.WriteLine("Gsr.Sample.HeadlessWorld 1.0.0");
                    return (int)HeadlessExitCode.Success;
                case "--ticks":
                    if (!TryReadValue(args, ref index, token, out string ticksValue, out string? ticksError) ||
                        !int.TryParse(ticksValue, NumberStyles.None, CultureInfo.InvariantCulture, out ticks) ||
                        ticks < 0)
                    {
                        return UsageFailure(ticksError ?? "Invalid --ticks value '" + args[index] + "'.");
                    }

                    break;
                case "--seed":
                    if (!TryReadValue(args, ref index, token, out string seedValue, out string? seedError) ||
                        !ulong.TryParse(seedValue, NumberStyles.None, CultureInfo.InvariantCulture, out seed))
                    {
                        return UsageFailure(seedError ?? "Invalid --seed value '" + args[index] + "'.");
                    }

                    break;
                case "--world":
                    if (!TryReadValue(args, ref index, token, out string worldValue, out string? worldError))
                    {
                        return UsageFailure(worldError!);
                    }

                    if (string.IsNullOrWhiteSpace(worldValue))
                    {
                        return UsageFailure("--world requires a non-empty value.");
                    }

                    worldName = worldValue;
                    break;
                case "--snapshot-dir":
                    if (!TryReadValue(args, ref index, token, out string snapshotValue, out string? snapshotError))
                    {
                        return UsageFailure(snapshotError!);
                    }

                    if (string.IsNullOrWhiteSpace(snapshotValue))
                    {
                        return UsageFailure("--snapshot-dir requires a non-empty value.");
                    }

                    snapshotDirectory = snapshotValue;
                    break;
                default:
                    return UsageFailure("Unknown argument '" + token + "'.");
            }
        }

        snapshotDirectory ??= Path.Combine(Path.GetTempPath(), "gsr-sample-headless");
        HeadlessHostOptions options = new()
        {
            WorldName = worldName,
            Seed = seed,
            SnapshotDirectory = snapshotDirectory,
        };
        Gsr.Abstractions.Results.Result<HeadlessHost> created = HeadlessHost.Create(options);
        if (!created.IsSuccess)
        {
            Console.Error.WriteLine(
                "error: " +
                created.Error.Code + ": " + created.Error.Message +
                (string.IsNullOrWhiteSpace(created.Error.Detail) ? string.Empty : " (" + created.Error.Detail + ")"));
            return (int)HeadlessExitCode.ConfigurationError;
        }

        using CancellationTokenSource cancellation = new();
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancelHandler;
        HeadlessHost host = created.Value;
        try
        {
            HeadlessOperationResult result = host.StartNewWorld();
            if (!ReportResult(result, "started"))
            {
                return Finish(host, result.ExitCode);
            }

            int firstBatch = ticks / 2;
            int secondBatch = ticks - firstBatch;
            if (firstBatch > 0)
            {
                result = host.RunTicks(firstBatch, cancellation.Token);
                if (!ReportResult(result, "run-first"))
                {
                    return Finish(host, result.ExitCode);
                }
            }

            result = host.Pause();
            if (!ReportResult(result, "paused"))
            {
                return Finish(host, result.ExitCode);
            }

            result = host.Resume();
            if (!ReportResult(result, "resumed"))
            {
                return Finish(host, result.ExitCode);
            }

            if (secondBatch > 0)
            {
                result = host.RunTicks(secondBatch, cancellation.Token);
                if (!ReportResult(result, "run-second"))
                {
                    return Finish(host, result.ExitCode);
                }
            }

            result = host.SaveSnapshot();
            if (!ReportResult(result, "saved"))
            {
                return Finish(host, result.ExitCode);
            }

            HeadlessHostSummary savedSummary = result.Summary;
            result = host.RestoreLatest();
            if (!ReportResult(result, "restored"))
            {
                return Finish(host, result.ExitCode);
            }

            HeadlessHostSummary restoredSummary = result.Summary;
            if (restoredSummary.CompletedTick != savedSummary.CompletedTick ||
                !string.Equals(restoredSummary.StateHash, savedSummary.StateHash, StringComparison.Ordinal))
            {
                Console.Error.WriteLine(
                    "error: restored world state diverged from the saved snapshot: " +
                    "savedTick=" + savedSummary.CompletedTick.ToString(CultureInfo.InvariantCulture) +
                    " restoredTick=" + restoredSummary.CompletedTick.ToString(CultureInfo.InvariantCulture) +
                    " savedHash=" + savedSummary.StateHash +
                    " restoredHash=" + restoredSummary.StateHash);
                return Finish(host, HeadlessExitCode.RuntimeError);
            }

            Console.WriteLine(
                "headless-sample: verified deterministic continuation " +
                "(tick=" + restoredSummary.CompletedTick.ToString(CultureInfo.InvariantCulture) +
                ", hash=" + restoredSummary.StateHash + ")");
            return Finish(host, HeadlessExitCode.Success);
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    private static bool ReportResult(HeadlessOperationResult result, string phase)
    {
        HeadlessHostSummary summary = result.Summary;
        Console.WriteLine(
            "phase=" + phase +
            " state=" + summary.State +
            " completedTick=" + summary.CompletedTick.ToString(CultureInfo.InvariantCulture) +
            " epoch=" + summary.WorldEpoch.ToString(CultureInfo.InvariantCulture) +
            " stateHash=" + summary.StateHash +
            " diagnosticErrors=" + summary.DiagnosticErrorCount.ToString(CultureInfo.InvariantCulture) +
            " elapsedMs=" + summary.DiagnosticElapsedMilliseconds.ToString(CultureInfo.InvariantCulture));
        if (result.Succeeded)
        {
            return true;
        }

        if (result.Error is Gsr.Abstractions.Results.GsrError error)
        {
            Console.Error.WriteLine(
                "error: " +
                error.Code + ": " + error.Message +
                (string.IsNullOrWhiteSpace(error.Detail) ? string.Empty : " (" + error.Detail + ")"));
        }
        else
        {
            Console.Error.WriteLine("error: operation failed during phase '" + phase + "'.");
        }

        return false;
    }

    private static int Finish(HeadlessHost host, HeadlessExitCode exitCode)
    {
        HeadlessOperationResult shutdown = host.Shutdown();
        if (!shutdown.Succeeded && shutdown.Error is Gsr.Abstractions.Results.GsrError error)
        {
            Console.Error.WriteLine("error: shutdown failed: " + error.Code + ": " + error.Message);
            return (int)HeadlessExitCode.RuntimeError;
        }

        return (int)exitCode;
    }

    private static int UsageFailure(string message)
    {
        Console.Error.WriteLine("error: " + message);
        Console.Error.WriteLine(Usage);
        return (int)HeadlessExitCode.UsageError;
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
}
