using VoiceFoundry.Processing.Shared.Audio;

namespace VoiceFoundry.Processing.Transcription.WhisperOnnx;

internal static class WhisperFeatureExtractor
{
    private const int SampleRate = 16_000;
    private const int WindowSize = 400;
    private const int HopSize = 160;
    private const int FftSize = 512;
    private const int MelBins = 128;
    private const int FrameCount = 3000;

    public static float[] Extract(string path, double startSeconds, double endSeconds)
    {
        var input = WaveAudioReader.ReadMono(path, out var sampleRate);
        var samples = WaveAudioReader.ResampleLinear(input, sampleRate, SampleRate);
        var start = Math.Clamp((int)Math.Floor(startSeconds * SampleRate), 0, samples.Length);
        var end = Math.Clamp((int)Math.Ceiling(endSeconds * SampleRate), start, samples.Length);
        var clip = new float[Math.Min(FrameCount * HopSize, Math.Max(0, end - start))];
        Array.Copy(samples, start, clip, 0, Math.Min(clip.Length, end - start));

        var padded = new float[FrameCount * HopSize + WindowSize];
        Array.Copy(clip, padded, clip.Length);
        var filters = BuildMelFilters();
        var result = new float[MelBins * FrameCount];
        var real = new double[FftSize];
        var imaginary = new double[FftSize];
        var spectrum = new double[FftSize / 2 + 1];
        var logMaximum = double.MinValue;

        for (var frame = 0; frame < FrameCount; frame++)
        {
            Array.Clear(real);
            Array.Clear(imaginary);
            var offset = frame * HopSize;
            for (var index = 0; index < WindowSize; index++)
            {
                var window = 0.5 - 0.5 * Math.Cos(2 * Math.PI * index / WindowSize);
                real[index] = padded[offset + index] * window;
            }

            Fft(real, imaginary);
            for (var bin = 0; bin < spectrum.Length; bin++)
                spectrum[bin] = real[bin] * real[bin] + imaginary[bin] * imaginary[bin];

            for (var mel = 0; mel < MelBins; mel++)
            {
                var energy = 0.0;
                for (var bin = 0; bin < spectrum.Length; bin++)
                    energy += spectrum[bin] * filters[mel][bin];
                var log = Math.Log10(Math.Max(energy, 1e-10));
                result[mel * FrameCount + frame] = (float)log;
                logMaximum = Math.Max(logMaximum, log);
            }
        }

        for (var index = 0; index < result.Length; index++)
            result[index] = (result[index] < logMaximum - 8f ? (float)logMaximum - 8f : result[index] + 4f) / 4f;
        return result;
    }

    private static List<double[]> BuildMelFilters()
    {
        var filters = new List<double[]>(MelBins);
        var points = new int[MelBins + 2];
        for (var index = 0; index < points.Length; index++)
        {
            var mel = 2595 * Math.Log10(1 + (8000.0 / 700) * index / (points.Length - 1));
            points[index] = Math.Clamp((int)Math.Floor((FftSize + 1) * (700 * (Math.Pow(10, mel / 2595) - 1)) / SampleRate), 0, FftSize / 2);
        }

        for (var mel = 0; mel < MelBins; mel++)
        {
            var filter = new double[FftSize / 2 + 1];
            var left = points[mel];
            var center = points[mel + 1];
            var right = points[mel + 2];
            for (var bin = left; bin < center; bin++)
                if (center > left) filter[bin] = (bin - left) / (double)(center - left);
            for (var bin = center; bin < right; bin++)
                if (right > center) filter[bin] = (right - bin) / (double)(right - center);
            filters.Add(filter);
        }
        return filters;
    }

    private static void Fft(double[] real, double[] imaginary)
    {
        for (var i = 1; i < real.Length; i++)
        {
            var j = 0;
            var bit = real.Length >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imaginary[i], imaginary[j]) = (imaginary[j], imaginary[i]);
            }
        }

        for (var length = 2; length <= real.Length; length <<= 1)
        {
            var angle = -2 * Math.PI / length;
            var wLengthReal = Math.Cos(angle);
            var wLengthImaginary = Math.Sin(angle);
            for (var start = 0; start < real.Length; start += length)
            {
                var wReal = 1.0;
                var wImaginary = 0.0;
                for (var index = 0; index < length / 2; index++)
                {
                    var even = start + index;
                    var odd = even + length / 2;
                    var oddReal = real[odd] * wReal - imaginary[odd] * wImaginary;
                    var oddImaginary = real[odd] * wImaginary + imaginary[odd] * wReal;
                    real[odd] = real[even] - oddReal;
                    imaginary[odd] = imaginary[even] - oddImaginary;
                    real[even] += oddReal;
                    imaginary[even] += oddImaginary;
                    (wReal, wImaginary) = (wReal * wLengthReal - wImaginary * wLengthImaginary, wReal * wLengthImaginary + wImaginary * wLengthReal);
                }
            }
        }
    }
}
