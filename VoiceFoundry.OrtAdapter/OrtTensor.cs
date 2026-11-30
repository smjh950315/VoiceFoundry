namespace VoiceFoundry.OrtAdapter;

/// <summary>A dense row-major tensor backed by the supplied float[], long[], or bool[].</summary>
public sealed class OrtTensor
{
    public OrtTensor(float[] data, params long[] shape) : this((Array)data, shape) { }
    public OrtTensor(long[] data, params long[] shape) : this((Array)data, shape) { }
    public OrtTensor(bool[] data, params long[] shape) : this((Array)data, shape) { }

    private OrtTensor(Array data, long[] shape)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(shape);
        if (shape.Any(dimension => dimension < 0))
            throw new ArgumentOutOfRangeException(nameof(shape), "Tensor dimensions must be non-negative.");
        var length = shape.Contains(0L) ? 0L : shape.Aggregate(1L, checked((count, dimension) => count * dimension));
        if (length != data.LongLength)
            throw new ArgumentException($"Tensor shape requires {length} elements but received {data.LongLength}.", nameof(data));

        Shape = Array.AsReadOnly((long[])shape.Clone());
        Data = data;
    }

    public IReadOnlyList<long> Shape { get; }
    public Array Data { get; }

    public T[] GetData<T>() where T : unmanaged => Data as T[] ??
        throw new InvalidDataException($"Expected {typeof(T).Name} tensor data but received {Data.GetType().GetElementType()!.Name}.");
}
