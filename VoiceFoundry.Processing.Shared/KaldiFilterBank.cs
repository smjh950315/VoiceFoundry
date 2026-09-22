namespace VoiceFoundry.Processing.Shared.Audio;

public static class KaldiFilterBank
{
    private const int SampleRate = 16_000;
    private const int MelBins = 80;
    private const int FrameLength = 400;
    private const int FrameShift = 160;
    private const int FftSize = 512;
    private const double PreEmphasis = 0.97;
    private const double FloatMachineEpsilon = 1.1920928955078125e-07;
    private static readonly Filter[] MelFilters = BuildMelFilters();

    public static float[] Compute(float[] samples, int frameCount)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (frameCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(frameCount));

        var requiredSamples = FrameLength + (frameCount - 1) * FrameShift;
        var input = new float[requiredSamples];
        Array.Copy(samples, input, Math.Min(samples.Length, input.Length));
        var features = new float[frameCount * MelBins];
        var real = new double[FftSize];
        var imaginary = new double[FftSize];
        var power = new double[FftSize / 2 + 1];

        for (var frame = 0; frame < frameCount; frame++)
        {
            Array.Clear(real);
            Array.Clear(imaginary);
            Array.Clear(power);
            var start = frame * FrameShift;
            var mean = 0.0;
            for (var sample = 0; sample < FrameLength; sample++)
                mean += input[start + sample] * 32_768.0;
            mean /= FrameLength;

            var previous = input[start] * 32_768.0 - mean;
            for (var sample = 0; sample < FrameLength; sample++)
            {
                var current = input[start + sample] * 32_768.0 - mean;
                var emphasized = sample == 0
                    ? (1.0 - PreEmphasis) * current
                    : current - PreEmphasis * previous;
                previous = current;
                var window = 0.54 - 0.46 * Math.Cos(2 * Math.PI * sample / (FrameLength - 1));
                real[sample] = emphasized * window;
            }

            Fft(real, imaginary);
            for (var bin = 0; bin < power.Length; bin++)
                power[bin] = real[bin] * real[bin] + imaginary[bin] * imaginary[bin];

            for (var mel = 0; mel < MelBins; mel++)
            {
                var energy = 0.0;
                for (var bin = 0; bin < MelFilters[mel].Weights.Length; bin++)
                    energy += power[bin] * MelFilters[mel].Weights[bin];
                features[frame * MelBins + mel] = (float)Math.Log(Math.Max(energy, FloatMachineEpsilon));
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

    private static Filter[] BuildMelFilters()
    {
        var lowMel = HertzToMel(20);
        var highMel = HertzToMel(SampleRate / 2);
        var filters = new Filter[MelBins];
        var melStep = (highMel - lowMel) / (MelBins + 1);
        var fftBinWidth = SampleRate / (double)FftSize;
        var fftBinCount = FftSize / 2;
        for (var mel = 0; mel < MelBins; mel++)
        {
            var left = lowMel + mel * melStep;
            var center = lowMel + (mel + 1) * melStep;
            var right = lowMel + (mel + 2) * melStep;
            var weights = new float[fftBinCount];
            for (var bin = 0; bin < fftBinCount; bin++)
            {
                var frequency = HertzToMel(bin * fftBinWidth);
                if (frequency > left && frequency < right)
                {
                    weights[bin] = (float)(frequency <= center
                        ? (frequency - left) / (center - left)
                        : (right - frequency) / (right - center));
                }
            }
            filters[mel] = new Filter(weights);
        }
        return filters;
    }

    private static void Fft(double[] real, double[] imaginary)
    {
        for (var index = 1; index < FftSize; index++)
        {
            var reversed = BitReverse(index);
            if (index >= reversed)
                continue;
            (real[index], real[reversed]) = (real[reversed], real[index]);
            (imaginary[index], imaginary[reversed]) = (imaginary[reversed], imaginary[index]);
        }

        for (var length = 2; length <= FftSize; length <<= 1)
        {
            var angle = -2 * Math.PI / length;
            var wLengthReal = Math.Cos(angle);
            var wLengthImaginary = Math.Sin(angle);
            for (var start = 0; start < FftSize; start += length)
            {
                var wReal = 1.0;
                var wImaginary = 0.0;
                for (var offset = 0; offset < length / 2; offset++)
                {
                    var even = start + offset;
                    var odd = even + length / 2;
                    var oddReal = real[odd] * wReal - imaginary[odd] * wImaginary;
                    var oddImaginary = real[odd] * wImaginary + imaginary[odd] * wReal;
                    real[odd] = real[even] - oddReal;
                    imaginary[odd] = imaginary[even] - oddImaginary;
                    real[even] += oddReal;
                    imaginary[even] += oddImaginary;
                    (wReal, wImaginary) =
                    (wReal * wLengthReal - wImaginary * wLengthImaginary,
                     wReal * wLengthImaginary + wImaginary * wLengthReal);
                }
            }
        }
    }

    private static int BitReverse(int value)
    {
        var reversed = 0;
        for (var bit = 0; bit < 9; bit++)
        {
            reversed = (reversed << 1) | (value & 1);
            value >>= 1;
        }
        return reversed;
    }

    private static double HertzToMel(double hertz) => 1127.0 * Math.Log(1 + hertz / 700.0);

    private sealed record Filter(float[] Weights);
}
