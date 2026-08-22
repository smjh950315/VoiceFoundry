namespace CyhOrtAdapter.Native;

/// <summary>One ordered float tensor supplied to a neutral ONNX model session.</summary>
public sealed record NativeFloatTensorInput(
    IReadOnlyList<long> Shape,
    float[] Data);
