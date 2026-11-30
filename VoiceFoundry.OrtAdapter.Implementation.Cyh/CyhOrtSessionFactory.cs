using System.Runtime.InteropServices;
using CyhOrt;
using CyhOrt.Extension;

namespace VoiceFoundry.OrtAdapter.Implementation.Cyh;

/// <summary>Uses CPU by default. Supply an OpenVINO device name to enable OpenVINO.</summary>
public sealed class CyhOrtSessionFactory(string? openVinoDevice = null, string? applicationId = null) : IOrtSessionFactory
{
    public static IOnnxSessionFactory ForPolicy(OnnxSessionPolicy policy) =>
        new ConfiguredOnnxSessionFactory(policy, (options, appId) => options.Provider switch
        {
            OnnxExecutionProviderKind.Cpu => new CyhOrtSessionFactory(applicationId: appId),
            OnnxExecutionProviderKind.OpenVino => new CyhOrtSessionFactory(options.Device, appId),
            _ => throw new NotSupportedException($"Unsupported CyhOrt provider '{options.Provider}'."),
        });

    public IOrtSession Create(string modelPath)
    {
        var session = OpenSession(modelPath);
        try
        {
            return new CyhModelSession(session);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    /// <summary>Reads native model metadata, including value types outside the inference contract.</summary>
    public (IReadOnlyList<CyhOrtValueInfo> Inputs, IReadOnlyList<CyhOrtValueInfo> Outputs) Inspect(string modelPath)
    {
        using var session = OpenSession(modelPath);
        return (session.GetInputInfo(), session.GetOutputInfo());
    }

    private CyhOrtSession OpenSession(string modelPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        var fullPath = Path.GetFullPath(modelPath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("The ONNX model was not found.", fullPath);
        using var environment = new CyhOrtEnvironment(applicationId ?? "VoiceFoundry", CyhOrtLoggingLevel.Fatal);
        return openVinoDevice is null
            ? environment.CreateSession(fullPath)
            : environment.CreateSession_OpenVINO(fullPath, openVinoDevice);
    }
}

internal sealed class CyhModelSession(CyhOrtSession session) : IOrtSession
{
    public IReadOnlyList<OrtTensorInfo> Inputs { get; } = ReadMetadata(session.GetInputInfo());
    public IReadOnlyList<OrtTensorInfo> Outputs { get; } = ReadMetadata(session.GetOutputInfo());

    public IReadOnlyList<OrtTensor> Run(IReadOnlyList<OrtTensor> inputs) => Run(inputs, Outputs.Count);

    public OrtTensor RunFirstOutput(IReadOnlyList<OrtTensor> inputs) => Run(inputs, 1)[0];

    private IReadOnlyList<OrtTensor> Run(IReadOnlyList<OrtTensor> inputs, int outputCount)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count != Inputs.Count)
            throw new ArgumentException($"Expected {Inputs.Count} inputs but received {inputs.Count}.", nameof(inputs));

        using var nativeInputs = session.CreateTensorArray();
        foreach (var input in inputs)
        {
            ArgumentNullException.ThrowIfNull(input);
            var shape = input.Shape.ToArray();
            switch (input.Data)
            {
                case float[] floats:
                    AddTensor(nativeInputs, shape, MemoryMarshal.AsBytes(floats.AsSpan()), CyhOrtTensorElementType.Float);
                    break;
                case long[] integers:
                    AddTensor(nativeInputs, shape, MemoryMarshal.AsBytes(integers.AsSpan()), CyhOrtTensorElementType.Int64);
                    break;
                case bool[] flags:
                    AddTensor(nativeInputs, shape, MemoryMarshal.AsBytes(flags.AsSpan()), CyhOrtTensorElementType.Bool);
                    break;
                default:
                    throw new NotSupportedException($"Unsupported tensor buffer {input.Data.GetType()}.");
            }
        }

        using var outputs = session.Run(nativeInputs);
        var results = new OrtTensor[outputCount];
        for (var index = 0; index < results.Length; index++)
        {
            using var output = outputs.GetTensor(index);
            var bytes = output.GetData().AsSpan();
            var shape = output.Shape;
            results[index] = output.ElementType switch
            {
                CyhOrtTensorElementType.Float => new OrtTensor(MemoryMarshal.Cast<byte, float>(bytes).ToArray(), shape),
                CyhOrtTensorElementType.Int64 => new OrtTensor(MemoryMarshal.Cast<byte, long>(bytes).ToArray(), shape),
                CyhOrtTensorElementType.Bool => new OrtTensor(MemoryMarshal.Cast<byte, bool>(bytes).ToArray(), shape),
                _ => throw new NotSupportedException($"Unsupported output type {output.ElementType}."),
            };
        }
        return results;
    }

    private void AddTensor(CyhOrtTensorArray inputs, long[] shape, ReadOnlySpan<byte> bytes, CyhOrtTensorElementType type)
    {
        // CyhOrt requires a nonzero allocation even for an empty tensor.
        using var memory = session.AllocateMemory((ulong)Math.Max(1, bytes.Length));
        memory.Write(bytes);
        using var tensor = session.CreateTensor(memory, shape, type);
        inputs.Add(tensor);
    }

    private static IReadOnlyList<OrtTensorInfo> ReadMetadata(IReadOnlyList<CyhOrtValueInfo> values) =>
        Array.AsReadOnly(values.Select(value =>
        {
            var type = value.ElementType switch
            {
                CyhOrtTensorElementType.Float => typeof(float),
                CyhOrtTensorElementType.Int64 => typeof(long),
                CyhOrtTensorElementType.Bool => typeof(bool),
                _ => throw new NotSupportedException($"Unsupported model value '{value.Name}' of type {value.TypeName}."),
            };
            if (value.ValueType != CyhOrtValueType.Tensor)
                throw new NotSupportedException($"Model value '{value.Name}' must be a dense tensor.");
            var shape = value.Shape.Select(dimension => dimension.IsSymbolic ? -1L : dimension.Length).ToArray();
            return new OrtTensorInfo(value.Name, type, Array.AsReadOnly(shape));
        }).ToArray());

    public void Dispose() => session.Dispose();
}
