using VoiceFoundry.Processing.Shared.Audio;

namespace VoiceFoundry.Processing.Transcription.WhisperOnnx;

internal static class WhisperFeatureExtractor
{
    private const int SampleRate = 16_000;
    private const int FftSize = 400;
    private const int HopSize = 160;
    private const int MelBins = 128;
    private const int FrameCount = 3000;
    private const int PaddedSampleCount = FrameCount * HopSize;
    private static readonly double[] Window = BuildWindow();
    private static readonly double[][] MelFilters = BuildMelFilters();
    private static readonly double[,] Dft25Real = BuildDftTable(25, imaginary: false);
    private static readonly double[,] Dft25Imaginary = BuildDftTable(25, imaginary: true);
    private static readonly double[,] Dft400Real = BuildDftTable(FftSize, 16, imaginary: false);
    private static readonly double[,] Dft400Imaginary = BuildDftTable(FftSize, 16, imaginary: true);

    public static float[] LoadAudio(string path)
    {
        var input = WaveAudioReader.ReadMono(path, out var sampleRate);
        return WaveAudioReader.ResampleLinear(input, sampleRate, SampleRate);
    }

    public static float[] Extract(float[] samples, double startSeconds, double endSeconds)
    {
        var result = new float[MelBins * FrameCount];
        ExtractInto(samples, startSeconds, endSeconds, result, 0);
        return result;
    }

    public static void ExtractInto(
        float[] samples,
        double startSeconds,
        double endSeconds,
        float[] destination,
        int destinationOffset)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(destination);
        if (destinationOffset < 0 || destination.Length - destinationOffset < MelBins * FrameCount)
            throw new ArgumentOutOfRangeException(nameof(destinationOffset));
        var start = Math.Clamp((int)Math.Floor(startSeconds * SampleRate), 0, samples.Length);
        var end = Math.Clamp((int)Math.Ceiling(endSeconds * SampleRate), start, samples.Length);
        var clipLength = Math.Min(PaddedSampleCount, Math.Max(0, end - start));

        Array.Fill(destination, -10f, destinationOffset, MelBins * FrameCount);
        var real = new double[FftSize];
        var imaginary = new double[FftSize];
        var stageReal = new double[FftSize];
        var stageImaginary = new double[FftSize];
        var spectrum = new double[FftSize / 2 + 1];
        var logMaximum = -10.0;
        var activeFrameCount = Math.Min(
            FrameCount,
            Math.Max(1, checked((int)Math.Ceiling((clipLength + FftSize / 2.0) / HopSize))));

        for (var frame = 0; frame < activeFrameCount; frame++)
        {
            Array.Clear(real);
            Array.Clear(imaginary);
            var offset = frame * HopSize - FftSize / 2;
            for (var index = 0; index < FftSize; index++)
            {
                var sampleIndex = ReflectIndex(offset + index, PaddedSampleCount);
                var sample = sampleIndex < clipLength ? samples[start + sampleIndex] : 0f;
                real[index] = sample * Window[index];
            }

            Fft400(real, imaginary, stageReal, stageImaginary);
            for (var bin = 0; bin < spectrum.Length; bin++)
                spectrum[bin] = real[bin] * real[bin] + imaginary[bin] * imaginary[bin];

            for (var mel = 0; mel < MelBins; mel++)
            {
                var energy = 0.0;
                for (var bin = 0; bin < spectrum.Length; bin++)
                    energy += spectrum[bin] * MelFilters[mel][bin];
                var log = Math.Log10(Math.Max(energy, 1e-10));
                destination[destinationOffset + mel * FrameCount + frame] = (float)log;
                logMaximum = Math.Max(logMaximum, log);
            }
        }

        for (var index = 0; index < MelBins * FrameCount; index++)
        {
            var destinationIndex = destinationOffset + index;
            destination[destinationIndex] = (float)((Math.Max(destination[destinationIndex], logMaximum - 8.0) + 4.0) / 4.0);
        }
    }

    private static double[] BuildWindow()
    {
        var window = new double[FftSize];
        for (var index = 0; index < window.Length; index++)
            window[index] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * index / FftSize);
        return window;
    }

    private static double[][] BuildMelFilters()
    {
        var filters = new double[MelBins][];
        var points = new double[MelBins + 2];
        var minimumMel = HertzToSlaneyMel(0);
        var maximumMel = HertzToSlaneyMel(SampleRate / 2.0);
        for (var index = 0; index < points.Length; index++)
            points[index] = SlaneyMelToHertz(minimumMel + (maximumMel - minimumMel) * index / (points.Length - 1));

        for (var mel = 0; mel < MelBins; mel++)
        {
            var filter = new double[FftSize / 2 + 1];
            var left = points[mel];
            var center = points[mel + 1];
            var right = points[mel + 2];
            var normalization = 2.0 / (right - left);
            for (var bin = 0; bin < filter.Length; bin++)
            {
                var frequency = bin * (double)SampleRate / FftSize;
                var lower = (frequency - left) / (center - left);
                var upper = (right - frequency) / (right - center);
                filter[bin] = Math.Max(0, Math.Min(lower, upper)) * normalization;
            }
            filters[mel] = filter;
        }
        return filters;
    }

    private static double HertzToSlaneyMel(double frequency)
    {
        const double linearScale = 200.0 / 3.0;
        const double logarithmicThreshold = 1000.0;
        const double logarithmicStep = 0.06875177742094912; // log(6.4) / 27
        return frequency < logarithmicThreshold
            ? frequency / linearScale
            : 15.0 + Math.Log(frequency / logarithmicThreshold) / logarithmicStep;
    }

    private static double SlaneyMelToHertz(double mel)
    {
        const double linearScale = 200.0 / 3.0;
        const double logarithmicStep = 0.06875177742094912;
        return mel < 15.0
            ? mel * linearScale
            : 1000.0 * Math.Exp(logarithmicStep * (mel - 15.0));
    }

    private static int ReflectIndex(int index, int length)
    {
        if (index < 0)
            return -index;
        if (index >= length)
            return 2 * length - index - 2;
        return index;
    }

    private static double[,] BuildDftTable(int size, bool imaginary) => BuildDftTable(size, size, imaginary);

    private static double[,] BuildDftTable(int transformSize, int inputCount, bool imaginary)
    {
        var table = new double[transformSize, inputCount];
        for (var frequency = 0; frequency < transformSize; frequency++)
        {
            for (var input = 0; input < inputCount; input++)
            {
                var angle = -2 * Math.PI * frequency * input / transformSize;
                table[frequency, input] = imaginary ? Math.Sin(angle) : Math.Cos(angle);
            }
        }
        return table;
    }

    // Exact length-400 DFT factored as 16 x 25. This preserves Whisper's n_fft=400
    // contract without the frequency shift introduced by zero-padding to 512.
    private static void Fft400(double[] real, double[] imaginary, double[] stageReal, double[] stageImaginary)
    {
        for (var first = 0; first < 16; first++)
        {
            for (var frequency = 0; frequency < 25; frequency++)
            {
                var sumReal = 0.0;
                var sumImaginary = 0.0;
                for (var second = 0; second < 25; second++)
                {
                    var input = first + 16 * second;
                    sumReal += real[input] * Dft25Real[frequency, second];
                    sumImaginary += real[input] * Dft25Imaginary[frequency, second];
                }
                stageReal[first * 25 + frequency] = sumReal;
                stageImaginary[first * 25 + frequency] = sumImaginary;
            }
        }

        for (var frequency = 0; frequency < FftSize; frequency++)
        {
            var secondFrequency = frequency % 25;
            var sumReal = 0.0;
            var sumImaginary = 0.0;
            for (var first = 0; first < 16; first++)
            {
                var source = first * 25 + secondFrequency;
                var twiddleReal = Dft400Real[frequency, first];
                var twiddleImaginary = Dft400Imaginary[frequency, first];
                sumReal += stageReal[source] * twiddleReal - stageImaginary[source] * twiddleImaginary;
                sumImaginary += stageReal[source] * twiddleImaginary + stageImaginary[source] * twiddleReal;
            }
            real[frequency] = sumReal;
            imaginary[frequency] = sumImaginary;
        }
    }
}
