using global::Microsoft.ML.OnnxRuntime;
using global::Microsoft.ML.OnnxRuntime.Tensors;

namespace VoiceFoundry.OrtAdapter.Implementation.Microsoft;

/// <summary>Uses CPU by default. Supply a DirectML device index to enable DirectML.</summary>
public sealed class MicrosoftOrtSessionFactory(int? directMLDeviceId = null) : IOrtSessionFactory
{
    public IOrtSession Create(string modelPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        using var options = new SessionOptions();
        if (directMLDeviceId is int device)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(device, nameof(directMLDeviceId));
            options.EnableMemoryPattern = false;
            options.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
            options.AppendExecutionProvider_DML(device);
        }

        var session = new InferenceSession(modelPath, options);
        try
        {
            return new MicrosoftModelSession(session);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }
}

internal sealed class MicrosoftModelSession(InferenceSession session) : IOrtSession
{
    private bool _disposed;
    public IReadOnlyList<OrtTensorInfo> Inputs { get; } = ReadMetadata(session.InputNames, session.InputMetadata);
    public IReadOnlyList<OrtTensorInfo> Outputs { get; } = ReadMetadata(session.OutputNames, session.OutputMetadata);

    public IReadOnlyList<OrtTensor> Run(IReadOnlyList<OrtTensor> inputs) => Run(inputs, session.OutputNames);

    public OrtTensor RunFirstOutput(IReadOnlyList<OrtTensor> inputs) => Run(inputs, [Outputs[0].Name])[0];

    private IReadOnlyList<OrtTensor> Run(IReadOnlyList<OrtTensor> inputs, IReadOnlyCollection<string> outputNames)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count != Inputs.Count)
            throw new ArgumentException($"Expected {Inputs.Count} inputs but received {inputs.Count}.", nameof(inputs));

        var values = new List<OrtValue>(inputs.Count);
        try
        {
            foreach (var input in inputs)
            {
                ArgumentNullException.ThrowIfNull(input);
                var shape = input.Shape.ToArray();
                values.Add(input.Data switch
                {
                    float[] floats => OrtValue.CreateTensorValueFromMemory(floats, shape),
                    long[] integers => OrtValue.CreateTensorValueFromMemory(integers, shape),
                    bool[] flags => OrtValue.CreateTensorValueFromMemory(flags, shape),
                    _ => throw new NotSupportedException($"Unsupported tensor buffer {input.Data.GetType()}."),
                });
            }

            using var options = new RunOptions();
            using var outputs = session.Run(options, session.InputNames, values, outputNames);
            return outputs.Select(ReadOutput).ToArray();
        }
        finally
        {
            foreach (var value in values)
                value.Dispose();
        }
    }

    private static OrtTensor ReadOutput(OrtValue value)
    {
        var info = value.GetTensorTypeAndShape();
        return info.ElementDataType switch
        {
            TensorElementType.Float => new OrtTensor(value.GetTensorDataAsSpan<float>().ToArray(), info.Shape),
            TensorElementType.Int64 => new OrtTensor(value.GetTensorDataAsSpan<long>().ToArray(), info.Shape),
            TensorElementType.Bool => new OrtTensor(value.GetTensorDataAsSpan<bool>().ToArray(), info.Shape),
            _ => throw new NotSupportedException($"Unsupported output type {info.ElementDataType}."),
        };
    }

    private static IReadOnlyList<OrtTensorInfo> ReadMetadata(
        IReadOnlyList<string> names, IReadOnlyDictionary<string, NodeMetadata> metadata) =>
        Array.AsReadOnly(names.Select(name =>
        {
            var node = metadata[name];
            if (node.OnnxValueType != OnnxValueType.ONNX_TYPE_TENSOR)
                throw new NotSupportedException($"Model value '{name}' must be a dense tensor.");
            var type = node.ElementType;
            if (type != typeof(float) && type != typeof(long) && type != typeof(bool))
                throw new NotSupportedException($"Unsupported model value '{name}' of type {type}.");
            return new OrtTensorInfo(name, type, Array.AsReadOnly(Array.ConvertAll(node.Dimensions, d => (long)d)));
        }).ToArray());

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        session.Dispose();
    }
}
