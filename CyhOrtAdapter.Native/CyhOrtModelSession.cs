using System.Runtime.InteropServices;
using CyhOrt;

namespace CyhOrtAdapter.Native;

public enum NativeTensorElementType
{
    Undefined,
    Float32,
    Int64,
    Bool,
}

public sealed record NativeModelValueInfo(
    string Name,
    NativeTensorElementType ElementType,
    IReadOnlyList<long> Shape,
    string TypeName);

public sealed record NativeFloatTensor(
    IReadOnlyList<long> Shape,
    float[] Data);

/// <summary>Hides CyhOrt.NET handles and ordered tensor-array calls from stage workers.</summary>
public sealed class CyhOrtModelSession : IDisposable
{
    private readonly CyhOrtEnvironment _environment;
    private readonly IReadOnlyList<NativeModelValueInfo> _inputs;
    private readonly IReadOnlyList<NativeModelValueInfo> _outputs;
    private bool _disposed;

    public CyhOrtModelSession(string modelPath, string? applicationId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);

        var fullPath = Path.GetFullPath(modelPath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("The ONNX model was not found.", fullPath);

        _environment = new CyhOrtEnvironment(
            applicationId ?? "VoiceFoundry",
            CyhOrtLoggingLevel.Fatal);
        try
        {
            _environment.LoadModel(fullPath);
            _inputs = ReadValueInfo(_environment.GetInputInfo());
            _outputs = ReadValueInfo(_environment.GetOutputInfo());
        }
        catch
        {
            _environment.Dispose();
            throw;
        }

        if (_inputs.Count == 0 || _outputs.Count == 0)
            throw new InvalidDataException("The ONNX model has no tensor inputs or outputs.");
    }

    public IReadOnlyList<NativeModelValueInfo> Inputs => _inputs;

    public IReadOnlyList<NativeModelValueInfo> Outputs => _outputs;

    public NativeFloatTensor RunFloat32(
        ReadOnlySpan<float> input,
        IReadOnlyList<long> inputShape)
    {
        return RunFloat32(new[]
        {
            new NativeFloatTensorInput(inputShape, input.ToArray()),
        });
    }

    public NativeFloatTensor RunFloat32(IReadOnlyList<NativeFloatTensorInput> tensorInputs)
    {
        ArgumentNullException.ThrowIfNull(tensorInputs);
        return RunFloat32(tensorInputs.Select(input => NativeTensorInput.Float32(input.Shape, input.Data)).ToArray());
    }

    public NativeFloatTensor RunFloat32(IReadOnlyList<NativeTensorInput> tensorInputs)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(tensorInputs);

        if (_outputs.Count < 1)
            throw new NotSupportedException("The ONNX model has no outputs.");
        if (tensorInputs.Count != _inputs.Count)
            throw new NotSupportedException($"The ONNX model requires {_inputs.Count} inputs, but {tensorInputs.Count} were supplied.");

        using var inputs = _environment.CreateTensorArray();
        var memories = new List<IDisposable>(tensorInputs.Count);
        var tensors = new List<IDisposable>(tensorInputs.Count);
        try
        {
            for (var index = 0; index < tensorInputs.Count; index++)
            {
                var modelInput = _inputs[index];
                var tensorInput = tensorInputs[index];
                if (modelInput.ElementType != tensorInput.ElementType)
                    throw new NotSupportedException($"The ONNX model input '{modelInput.Name}' requires {modelInput.ElementType}, but {tensorInput.ElementType} was supplied.");
                if (tensorInput.Shape.Count == 0 || tensorInput.Shape.Any(dimension => dimension <= 0))
                    throw new ArgumentException("The input tensor shape must contain positive dimensions.", nameof(tensorInputs));

                var elementCount = tensorInput.Shape.Aggregate(1L, checked((count, dimension) => count * dimension));
                var bytesPerElement = tensorInput.ElementType switch
                {
                    NativeTensorElementType.Float32 => 4,
                    NativeTensorElementType.Int64 => 8,
                    NativeTensorElementType.Bool => 1,
                    _ => throw new NotSupportedException($"Tensor element type {tensorInput.ElementType} is not supported."),
                };
                var expectedBytes = checked(elementCount * bytesPerElement);
                if (expectedBytes != tensorInput.Data.Length)
                {
                    throw new ArgumentException(
                        $"Input {index} contains {tensorInput.Data.Length} bytes, but its requested shape requires {expectedBytes}.",
                        nameof(tensorInputs));
                }

                var memory = _environment.AllocateMemory(checked((ulong)tensorInput.Data.Length));
                memory.Write(tensorInput.Data);
                var tensor = _environment.CreateTensor(
                    memory,
                    tensorInput.Shape.ToArray(),
                    tensorInput.ElementType switch
                    {
                        NativeTensorElementType.Float32 => CyhOrtTensorElementType.Float,
                        NativeTensorElementType.Int64 => CyhOrtTensorElementType.Int64,
                        NativeTensorElementType.Bool => CyhOrtTensorElementType.Bool,
                        _ => throw new NotSupportedException($"Tensor element type {tensorInput.ElementType} is not supported."),
                    });
                memories.Add(memory);
                tensors.Add(tensor);
                inputs.Add(tensor);
            }

            using var outputs = _environment.Run(inputs);
            using var output = outputs.GetTensor(0);

            if (output.ElementType != CyhOrtTensorElementType.Float)
                throw new NotSupportedException("The ONNX model output is not float32.");

            var outputBytes = output.GetData();
            if (outputBytes.Length % sizeof(float) != 0)
                throw new InvalidDataException("The ONNX model output is not aligned to float32 values.");

            var outputData = MemoryMarshal.Cast<byte, float>(outputBytes).ToArray();
            return new NativeFloatTensor(output.Shape, outputData);
        }
        finally
        {
            for (var index = tensors.Count - 1; index >= 0; index--)
                tensors[index].Dispose();
            for (var index = memories.Count - 1; index >= 0; index--)
                memories[index].Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _environment.Dispose();
        GC.SuppressFinalize(this);
    }

    private static IReadOnlyList<NativeModelValueInfo> ReadValueInfo(
        IReadOnlyList<CyhOrtValueInfo> values) => values
        .Select(value => new NativeModelValueInfo(
            value.Name,
            value.ElementType == CyhOrtTensorElementType.Float
                ? NativeTensorElementType.Float32
                : value.ElementType == CyhOrtTensorElementType.Int64
                    ? NativeTensorElementType.Int64
                    : value.ElementType == CyhOrtTensorElementType.Bool
                        ? NativeTensorElementType.Bool
                : NativeTensorElementType.Undefined,
            MapShape(value.Shape),
            value.TypeName))
        .ToArray();

    private static long[] MapShape(object shape)
    {
        // CyhOrt.NET 1.0.0 packages exist with both a fixed long[] shape and
        // a newer symbolic-shape record array. Keep this adapter source-level
        // compatible with either package contract without leaking either type.
        if (shape is IEnumerable<long> fixedShape)
            return fixedShape.Select(dimension => dimension > 0 ? dimension : -1).ToArray();

        if (shape is not System.Collections.IEnumerable symbolicShape)
            return Array.Empty<long>();

        return symbolicShape.Cast<object>()
            .Select(dimension =>
            {
                var type = dimension.GetType().GetProperty("Type")?.GetValue(dimension)?.ToString();
                var length = dimension.GetType().GetProperty("Length")?.GetValue(dimension);
                return string.Equals(type, "Integer", StringComparison.Ordinal) &&
                       length is long integerLength && integerLength > 0
                    ? integerLength
                    : -1;
            })
            .ToArray();
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
