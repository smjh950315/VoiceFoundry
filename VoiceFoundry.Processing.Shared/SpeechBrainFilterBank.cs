namespace VoiceFoundry.Processing.Shared.Audio;

/// <summary>Dependency-free approximation of SpeechBrain's 16 kHz 80-bin Fbank frontend.</summary>
public static class SpeechBrainFilterBank
{
    private const int SampleRate = 16_000;
    private const int MelBins = 80;
    private const int FftSize = 400;
    private const int FrameShift = 160;
    private const int Padding = FftSize / 2;
    private static readonly Filter[] Filters = BuildFilters();
    private static readonly double[,] Cosines = BuildCosines();
    private static readonly double[,] Sines = BuildSines();

    public static float[] Compute(float[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Length == 0)
            throw new ArgumentException("At least one audio sample is required.", nameof(samples));

        var frameCount = Math.Max(1, 1 + samples.Length / FrameShift);
        var padded = PadReflect(samples, Padding);
        var features = new float[frameCount * MelBins];
        var window = new double[FftSize];
        var power = new double[FftSize / 2 + 1];

        for (var frame = 0; frame < frameCount; frame++)
        {
            var start = frame * FrameShift;
            for (var sample = 0; sample < FftSize; sample++)
            {
                var hamming = 0.54 - 0.46 * Math.Cos(2 * Math.PI * sample / (FftSize - 1));
                window[sample] = padded[start + sample] * hamming;
            }

            for (var frequency = 0; frequency < power.Length; frequency++)
            {
                var real = 0.0;
                var imaginary = 0.0;
                for (var sample = 0; sample < FftSize; sample++)
                {
                    real += window[sample] * Cosines[frequency, sample];
                    imaginary -= window[sample] * Sines[frequency, sample];
                }
                power[frequency] = (real * real + imaginary * imaginary) / FftSize;
            }

            for (var mel = 0; mel < MelBins; mel++)
            {
                var energy = 0.0;
                var filter = Filters[mel];
                for (var frequency = filter.Start; frequency <= filter.End; frequency++)
                    energy += power[frequency] * filter.Weights[frequency - filter.Start];
                features[frame * MelBins + mel] = (float)Math.Log(Math.Max(energy, 1e-10));
            }
        }

        for (var mel = 0; mel < MelBins; mel++)
        {
            var mean = 0.0;
            for (var frame = 0; frame < frameCount; frame++)
                mean += features[frame * MelBins + mel];
            mean /= frameCount;
            for (var frame = 0; frame < frameCount; frame++)
                features[frame * MelBins + mel] -= (float)mean;
        }

        return features;
    }

    private static float[] PadReflect(float[] samples, int padding)
    {
        var padded = new float[samples.Length + padding * 2];
        for (var index = 0; index < padded.Length; index++)
        {
            var source = ReflectIndex(index - padding, samples.Length);
            padded[index] = samples[source];
        }
        return padded;
    }

    private static int ReflectIndex(int index, int length)
    {
        if (length == 1)
            return 0;

        while (index < 0 || index >= length)
            index = index < 0 ? -index : 2 * length - 2 - index;
        return index;
    }

    private static Filter[] BuildFilters()
    {
        var lowMel = HertzToMel(0);
        var highMel = HertzToMel(8_000);
        var points = new int[MelBins + 2];
        for (var index = 0; index < points.Length; index++)
        {
            var mel = lowMel + (highMel - lowMel) * index / (MelBins + 1);
            var hertz = MelToHertz(mel);
            points[index] = Math.Clamp((int)Math.Floor((FftSize + 1) * hertz / SampleRate), 0, FftSize / 2);
        }

        var filters = new Filter[MelBins];
        for (var mel = 0; mel < MelBins; mel++)
        {
            var left = points[mel];
            var center = Math.Max(points[mel + 1], left + 1);
            var right = Math.Max(points[mel + 2], center + 1);
            right = Math.Min(right, FftSize / 2);
            var weights = new float[right - left + 1];
            for (var frequency = left; frequency <= right; frequency++)
            {
                var weight = frequency < center
                    ? (frequency - left) / (double)(center - left)
                    : (right - frequency) / (double)Math.Max(1, right - center);
                weights[frequency - left] = (float)Math.Max(0, weight);
            }
            filters[mel] = new Filter(left, right, weights);
        }
        return filters;
    }

    private static double[,] BuildCosines()
    {
        var values = new double[FftSize / 2 + 1, FftSize];
        for (var frequency = 0; frequency < values.GetLength(0); frequency++)
            for (var sample = 0; sample < FftSize; sample++)
                values[frequency, sample] = Math.Cos(2 * Math.PI * frequency * sample / FftSize);
        return values;
    }

    private static double[,] BuildSines()
    {
        var values = new double[FftSize / 2 + 1, FftSize];
        for (var frequency = 0; frequency < values.GetLength(0); frequency++)
            for (var sample = 0; sample < FftSize; sample++)
                values[frequency, sample] = Math.Sin(2 * Math.PI * frequency * sample / FftSize);
        return values;
    }

    private static double HertzToMel(double hertz) => 2595.0 * Math.Log10(1 + hertz / 700.0);

    private static double MelToHertz(double mel) => 700.0 * (Math.Pow(10, mel / 2595.0) - 1);

    private sealed record Filter(int Start, int End, float[] Weights);
}
