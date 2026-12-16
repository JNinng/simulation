using System.Globalization;

namespace Gsr.Benchmarks.Harness;

/// <summary>Parsed command-line options shared by all benchmark executables.</summary>
public sealed record CliOptions
{
    public string Profile { get; init; } = "p0";

    public string Scenario { get; init; } = "all";

    public long? Ticks { get; init; }

    public ulong Seed { get; init; } = 0x5EEDUL;

    public int? Warmup { get; init; }

    public int? Measure { get; init; }

    public string? Output { get; init; }

    public string? MarkdownOutput { get; init; }

    public string? Baseline { get; init; }

    public bool UpdateBaseline { get; init; }

    public bool NoMarkdown { get; init; }

    public bool Verify { get; init; }

    public bool ShowHelp { get; init; }

    public bool Aggregate { get; init; }

    public string[] AggregateInputs { get; init; } = [];
}

/// <summary>Strict argument parser; unknown or malformed options fail with a descriptive error.</summary>
public static class CliParser
{
    public static bool TryParse(string[] args, out CliOptions options, out string error)
    {
        string profile = "p0";
        string scenario = "all";
        long? ticks = null;
        ulong seed = 0x5EEDUL;
        int? warmup = null;
        int? measure = null;
        string? output = null;
        string? markdownOutput = null;
        string? baseline = null;
        bool updateBaseline = false;
        bool noMarkdown = false;
        bool verify = false;
        bool showHelp = false;
        bool aggregate = false;
        List<string> aggregateInputs = new();

        for (int index = 0; index < args.Length; index++)
        {
            string argument = args[index];
            switch (argument)
            {
                case "--help":
                case "-h":
                    showHelp = true;
                    break;
                case "--verify":
                    verify = true;
                    break;
                case "--update-baseline":
                    updateBaseline = true;
                    break;
                case "--no-markdown":
                    noMarkdown = true;
                    break;
                case "--aggregate":
                    aggregate = true;
                    if (index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        index++;
                        string[] parts = args[index].Split(
                            ',',
                            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        for (int partIndex = 0; partIndex < parts.Length; partIndex++)
                        {
                            aggregateInputs.Add(parts[partIndex]);
                        }
                    }

                    break;
                case "--profile":
                    if (!TryTakeValue(args, ref index, argument, out string profileValue, out error))
                    {
                        options = new CliOptions();
                        return false;
                    }

                    profile = profileValue;
                    break;
                case "--scenario":
                    if (!TryTakeValue(args, ref index, argument, out string scenarioValue, out error))
                    {
                        options = new CliOptions();
                        return false;
                    }

                    scenario = scenarioValue;
                    break;
                case "--output":
                    if (!TryTakeValue(args, ref index, argument, out string outputValue, out error))
                    {
                        options = new CliOptions();
                        return false;
                    }

                    output = outputValue;
                    break;
                case "--markdown-output":
                    if (!TryTakeValue(args, ref index, argument, out string markdownValue, out error))
                    {
                        options = new CliOptions();
                        return false;
                    }

                    markdownOutput = markdownValue;
                    break;
                case "--baseline":
                    if (!TryTakeValue(args, ref index, argument, out string baselineValue, out error))
                    {
                        options = new CliOptions();
                        return false;
                    }

                    baseline = baselineValue;
                    break;
                case "--ticks":
                    if (!TryTakeValue(args, ref index, argument, out string ticksValue, out error) ||
                        !long.TryParse(ticksValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticksParsed) ||
                        ticksParsed <= 0)
                    {
                        error = "--ticks requires a positive integer.";
                        options = new CliOptions();
                        return false;
                    }

                    ticks = ticksParsed;
                    break;
                case "--seed":
                    if (!TryTakeValue(args, ref index, argument, out string seedValue, out error) ||
                        !TryParseUInt64(seedValue, out ulong seedParsed))
                    {
                        error = "--seed requires an unsigned 64-bit integer (decimal or 0x prefix).";
                        options = new CliOptions();
                        return false;
                    }

                    seed = seedParsed;
                    break;
                case "--warmup":
                    if (!TryTakeValue(args, ref index, argument, out string warmupValue, out error) ||
                        !int.TryParse(warmupValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int warmupParsed) ||
                        warmupParsed < 0)
                    {
                        error = "--warmup requires a non-negative integer.";
                        options = new CliOptions();
                        return false;
                    }

                    warmup = warmupParsed;
                    break;
                case "--measure":
                    if (!TryTakeValue(args, ref index, argument, out string measureValue, out error) ||
                        !int.TryParse(measureValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int measureParsed) ||
                        measureParsed <= 0)
                    {
                        error = "--measure requires a positive integer.";
                        options = new CliOptions();
                        return false;
                    }

                    measure = measureParsed;
                    break;
                default:
                    error = "Unknown argument: " + argument;
                    options = new CliOptions();
                    return false;
            }
        }

        options = new CliOptions
        {
            Profile = profile.ToLowerInvariant(),
            Scenario = scenario,
            Ticks = ticks,
            Seed = seed,
            Warmup = warmup,
            Measure = measure,
            Output = output,
            MarkdownOutput = markdownOutput,
            Baseline = baseline,
            UpdateBaseline = updateBaseline,
            NoMarkdown = noMarkdown,
            Verify = verify,
            ShowHelp = showHelp,
            Aggregate = aggregate,
            AggregateInputs = aggregateInputs.ToArray(),
        };
        error = string.Empty;
        return true;
    }

    public static bool IsSupportedProfile(string profile)
    {
        return profile is "smoke" or "p0" or "p1" or "p2" or "soak";
    }

    private static bool TryTakeValue(
        string[] args,
        ref int index,
        string option,
        out string value,
        out string error)
    {
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            value = string.Empty;
            error = option + " requires a value.";
            return false;
        }

        index++;
        value = args[index];
        error = string.Empty;
        return true;
    }

    private static bool TryParseUInt64(string value, out ulong result)
    {
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ulong.TryParse(
                value.AsSpan(2),
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out result);
        }

        return ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
    }
}
