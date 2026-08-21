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
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(inputShape);

        if (_inputs.Count != 1 || _outputs.Count < 1)
            throw new NotSupportedException("This façade supports one-input ONNX models with at least one output.");
        if (_inputs[0].ElementType != NativeTensorElementType.Float32)
            throw new NotSupportedException("The ONNX model input is not float32.");
        if (inputShape.Count == 0 || inputShape.Any(dimension => dimension <= 0))
            throw new ArgumentException("The input tensor shape must contain positive dimensions.", nameof(inputShape));

        var elementCount = inputShape.Aggregate(1L, checked((count, dimension) => count * dimension));
        if (elementCount != input.Length)
        {
            throw new ArgumentException(
                $"The input contains {input.Length} values, but the requested shape contains {elementCount}.",
                nameof(input));
        }

        var inputBytes = MemoryMarshal.AsBytes(input).ToArray();
        using var memory = _environment.AllocateMemory(checked((ulong)inputBytes.Length));
        memory.Write(inputBytes);
        using var tensor = _environment.CreateTensor(
            memory,
            inputShape.ToArray(),
            CyhOrtTensorElementType.Float);
        using var inputs = _environment.CreateTensorArray();
        inputs.Add(tensor);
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
