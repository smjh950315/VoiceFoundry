using System.Runtime.InteropServices;
using CyhOrt;

namespace CyhOrtAdapter.Native;

public enum NativeTensorElementType
{
    Undefined,
    Float32,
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

        _environment = new CyhOrtEnvironment(applicationId ?? "VoiceFoundry");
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
                if (modelInput.ElementType != NativeTensorElementType.Float32)
                    throw new NotSupportedException($"The ONNX model input '{modelInput.Name}' is not float32.");
                if (tensorInput.Shape.Count == 0 || tensorInput.Shape.Any(dimension => dimension <= 0))
                    throw new ArgumentException("The input tensor shape must contain positive dimensions.", nameof(tensorInputs));

                var elementCount = tensorInput.Shape.Aggregate(1L, checked((count, dimension) => count * dimension));
                if (elementCount != tensorInput.Data.Length)
                {
                    throw new ArgumentException(
                        $"Input {index} contains {tensorInput.Data.Length} values, but its requested shape contains {elementCount}.",
                        nameof(tensorInputs));
                }

                var inputBytes = MemoryMarshal.AsBytes(tensorInput.Data.AsSpan()).ToArray();
                var memory = _environment.AllocateMemory(checked((ulong)inputBytes.Length));
                memory.Write(inputBytes);
                var tensor = _environment.CreateTensor(
                    memory,
                    tensorInput.Shape.ToArray(),
                    CyhOrtTensorElementType.Float);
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
                : NativeTensorElementType.Undefined,
            value.Shape.Select(dimension => dimension.IsSymbolic ? -1 : dimension.Length).ToArray(),
            value.TypeName))
        .ToArray();

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
