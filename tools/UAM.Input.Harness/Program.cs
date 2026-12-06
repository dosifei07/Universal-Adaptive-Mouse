using System.Globalization;
using UAM.Input;

namespace UAM.Input.Harness;

/// <summary>
/// Development harness for the input transformation boundary. It feeds a
/// synthetic flick through <see cref="InputSessionRunner.RunTransformationAsync"/>
/// and prints each raw delta next to its normalized and transformed delta.
///
/// It writes nothing to a mouse, a driver or a game: the runner returns the
/// proposed deltas only. This exercises the policy gate, normalization and the
/// transformation stage, not an end-to-end interception path.
/// </summary>
internal static class Program
{
    private const double SampleIntervalMilliseconds = 8;

    private static async Task<int> Main(string[] args)
    {
        HarnessOptions options;

        try
        {
            options = HarnessOptions.Parse(args);
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            Console.Error.WriteLine();
            PrintUsage();
            return 1;
        }

        if (options.ShowHelp)
        {
            PrintUsage();
            return 0;
        }

        return await RunAsync(options);
    }

    private static async Task<int> RunAsync(HarnessOptions options)
    {
        var samples = BuildFlick();

        var mode = new InputModeConfiguration
        {
            Mode = InputOperatingMode.InputTransformation,
            UserActivatedTransformation = true,
            ApplicationBoundary = options.ApplicationBoundary,
            HasTransformationAdapter = true
        };

        // The runner normalizes with its own normalizer. A second instance on
        // the same samples reproduces the "before" column. The normalizer is
        // stateful (it carries the previous timestamp), so it is not shared.
        var normalizer = new InputNormalizer();
        var normalized = samples
            .Select(sample => normalizer.Normalize(sample, mode.Mode))
            .ToList();

        var transformer = new DirectionalGainTransformer(
            options.HorizontalGain,
            options.VerticalGain);

        InputSessionResult result;

        try
        {
            result = await new InputSessionRunner().RunTransformationAsync(
                new InMemoryMouseInputSource(samples),
                transformer,
                new InputSessionOptions { Mode = mode });
        }
        catch (InputModeRefusedException exception)
        {
            Console.Error.WriteLine("Transformation was refused:");
            Console.Error.WriteLine(exception.Evaluation.Detail);
            return 2;
        }

        PrintHeader(options, result);

        var rawPath = 0.0;
        var transformedPath = 0.0;

        for (var index = 0; index < samples.Count; index++)
        {
            var raw = samples[index];
            var before = normalized[index];
            var after = result.Observations[index];

            var rawDistance = Math.Sqrt(
                (raw.DeltaX * raw.DeltaX) + (raw.DeltaY * raw.DeltaY));
            rawPath += rawDistance;
            transformedPath += after.DistancePixels;

            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0,2}  {1,-7:0.0}  {2,-15}  {3,-17}  {4,7:0.0}  {5,-17}  {6,7:0.0}  {7}",
                index,
                index * SampleIntervalMilliseconds,
                Pair(raw.DeltaX, raw.DeltaY),
                Pair(before.DeltaXPixels, before.DeltaYPixels),
                before.DirectionDegrees,
                Pair(after.DeltaXPixels, after.DeltaYPixels),
                after.DirectionDegrees,
                after.WasTransformed ? "changed" : "-"));
        }

        Console.WriteLine();
        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "{0} samples   transformation applied: {1}   modifies input: {2}",
            result.Observations.Count,
            result.TransformationApplied,
            result.Mode.ModifiesInput));
        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "raw path {0:0.0} px   transformed path {1:0.0} px   ratio {2:0.000}",
            rawPath,
            transformedPath,
            rawPath > 0 ? transformedPath / rawPath : 0));
        Console.WriteLine();
        Console.WriteLine("Nothing was written to a device: these are proposed deltas only.");

        return 0;
    }

    private static void PrintHeader(
        HarnessOptions options,
        InputSessionResult result)
    {
        Console.WriteLine(
            "UAM input transformation harness — synthetic samples, no device I/O");
        Console.WriteLine();
        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "mode {0}   decision {1}   boundary '{2}'   gains x {3:0.00} / y {4:0.00}",
            InputOperatingMode.InputTransformation,
            result.Mode.Decision,
            options.ApplicationBoundary,
            options.HorizontalGain,
            options.VerticalGain));
        Console.WriteLine(result.Mode.Detail);
        Console.WriteLine();
        Console.WriteLine(
            "Raw deltas are what a ScreenDown adapter reports (X right, Y down).");
        Console.WriteLine(
            "Normalized and transformed deltas use UAM's convention in pixels");
        Console.WriteLine(
            "(X right, Y up), so the upward part of the flick is negative Y before");
        Console.WriteLine("normalization and positive Y after it.");
        Console.WriteLine();
        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "{0,2}  {1,-7}  {2,-15}  {3,-17}  {4,7}  {5,-17}  {6,7}  {7}",
            "#",
            "t ms",
            "raw dx,dy",
            "normalized dx,dy",
            "dir°",
            "transformed dx,dy",
            "dir°",
            "flag"));
    }

    private static string Pair(double x, double y)
    {
        // Y inversion turns a zero delta into negative zero; print it as 0.0.
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0:0.0} , {1:0.0}",
            x == 0 ? 0 : x,
            y == 0 ? 0 : y);
    }

    /// <summary>
    /// A right-then-up flick at 125 Hz in screen coordinates. The first and
    /// last samples are at rest so the "unchanged" and "changed" rows sit next
    /// to each other.
    /// </summary>
    private static List<PhysicalMouseSample> BuildFlick()
    {
        var start = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var interval = TimeSpan.FromMilliseconds(SampleIntervalMilliseconds);

        (double X, double Y)[] deltas =
        [
            (0, 0),
            (14, 2),
            (19, -3),
            (16, -7),
            (11, -9),
            (6, -8),
            (3, -5),
            (1, -2),
            (0, 0)
        ];

        var device = new InputDeviceInfo
        {
            DeviceId = "harness-mouse",
            Name = "Synthetic 125 Hz mouse",
            Dpi = 800,
            PollingRateHz = 125,
            CoordinateSystem = InputCoordinateSystem.ScreenDown
        };

        return deltas
            .Select((delta, index) => new PhysicalMouseSample
            {
                TimestampUtc = start + (interval * index),
                DeltaX = delta.X,
                DeltaY = delta.Y,
                Device = device,
                Sequence = index
            })
            .ToList();
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            "Drives the input transformation boundary with synthetic samples and");
        Console.WriteLine(
            "prints each raw delta next to its normalized and transformed delta.");
        Console.WriteLine(
            "Nothing is written to a mouse, driver or game.");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine(
            "  dotnet run --project tools/UAM.Input.Harness -- [options]");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine(
            "  --x-gain <factor>   Horizontal gain applied by the transformer (default 1.15)");
        Console.WriteLine(
            "  --y-gain <factor>   Vertical gain applied by the transformer (default 1.35)");
        Console.WriteLine(
            "  --boundary <name>   Named application boundary for the policy (default uam-lab)");
        Console.WriteLine("  --help              Show this help");
        Console.WriteLine();
        Console.WriteLine(
            "The transformer is a plain per-axis gain stand-in, not a game");
        Console.WriteLine("sensitivity model.");
    }

    private sealed record HarnessOptions
    {
        public bool ShowHelp { get; init; }

        public double HorizontalGain { get; init; } = 1.15;

        public double VerticalGain { get; init; } = 1.35;

        public string ApplicationBoundary { get; init; } = "uam-lab";

        public static HarnessOptions Parse(IReadOnlyList<string> args)
        {
            var options = new HarnessOptions();

            for (var index = 0; index < args.Count; index++)
            {
                switch (args[index])
                {
                    case "--help" or "-h":
                        options = options with { ShowHelp = true };
                        break;
                    case "--x-gain":
                        options = options with
                        {
                            HorizontalGain = ReadGain(args, ref index)
                        };
                        break;
                    case "--y-gain":
                        options = options with
                        {
                            VerticalGain = ReadGain(args, ref index)
                        };
                        break;
                    case "--boundary":
                        options = options with
                        {
                            ApplicationBoundary = ReadText(args, ref index)
                        };
                        break;
                    default:
                        throw new ArgumentException(
                            $"Unknown argument '{args[index]}'.");
                }
            }

            return options;
        }

        private static double ReadGain(IReadOnlyList<string> args, ref int index)
        {
            var text = ReadText(args, ref index);

            if (!double.TryParse(
                    text,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var gain) ||
                !double.IsFinite(gain) ||
                gain is <= 0 or > 10)
            {
                throw new ArgumentException(
                    $"Gain '{text}' must be a finite number greater than 0 and " +
                    "at most 10.");
            }

            return gain;
        }

        private static string ReadText(IReadOnlyList<string> args, ref int index)
        {
            var value = args[index];

            if (index + 1 >= args.Count)
            {
                throw new ArgumentException($"'{value}' needs a value.");
            }

            index++;
            var text = args[index];

            if (string.IsNullOrWhiteSpace(text))
            {
                throw new ArgumentException($"'{value}' needs a non-empty value.");
            }

            return text.Trim();
        }
    }

    /// <summary>
    /// A plain per-axis multiplier. A real adapter would apply the profile's
    /// directional gains here; this stand-in shows the boundary working.
    /// </summary>
    private sealed class DirectionalGainTransformer(
        double horizontalGain,
        double verticalGain) : IInputTransformer
    {
        public NormalizedInputSample Transform(NormalizedInputSample sample)
        {
            ArgumentNullException.ThrowIfNull(sample);

            var deltaX = sample.DeltaXPixels * horizontalGain;
            var deltaY = sample.DeltaYPixels * verticalGain;

            return sample with
            {
                DeltaXPixels = deltaX,
                DeltaYPixels = deltaY,
                DistancePixels = Math.Sqrt((deltaX * deltaX) + (deltaY * deltaY))
            };
        }
    }
}
