using System.Runtime.InteropServices;

namespace CyhOrtAdapter.Native;

/// <summary>One typed tensor supplied to a neutral ONNX model session.</summary>
public sealed record NativeTensorInput(
    NativeTensorElementType ElementType,
    IReadOnlyList<long> Shape,
    byte[] Data)
{
    public static NativeTensorInput Float32(IReadOnlyList<long> shape, IReadOnlyList<float> data) => new(
        NativeTensorElementType.Float32,
        shape,
        MemoryMarshal.AsBytes(data.ToArray().AsSpan()).ToArray());

    public static NativeTensorInput Int64(IReadOnlyList<long> shape, IReadOnlyList<long> data) => new(
        NativeTensorElementType.Int64,
        shape,
        MemoryMarshal.AsBytes(data.ToArray().AsSpan()).ToArray());

    public static NativeTensorInput Bool(IReadOnlyList<long> shape, IReadOnlyList<bool> data) => new(
        NativeTensorElementType.Bool,
        shape,
        data.Select(value => value ? (byte)1 : (byte)0).ToArray());
}
