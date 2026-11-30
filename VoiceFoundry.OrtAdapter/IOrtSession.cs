namespace VoiceFoundry.OrtAdapter;

/// <summary>Opens model sessions using the backend and execution provider chosen by the host.</summary>
public interface IOrtSessionFactory
{
    IOrtSession Create(string modelPath);
}

/// <summary>Describes a dense model tensor. A dynamic dimension is -1 and a scalar has an empty shape.</summary>
public sealed record OrtTensorInfo(string Name, Type ElementType, IReadOnlyList<long> Shape);

public interface IOrtSession : IDisposable
{
    IReadOnlyList<OrtTensorInfo> Inputs { get; }
    IReadOnlyList<OrtTensorInfo> Outputs { get; }

    /// <summary>Supplies tensors in Inputs order and returns managed tensors in Outputs order.
    /// Each result remains valid after the session is disposed. Use one call at a time per session.</summary>
    IReadOnlyList<OrtTensor> Run(IReadOnlyList<OrtTensor> inputs);

    /// <summary>Returns the first model output. Workers use this to avoid copying auxiliary outputs.</summary>
    OrtTensor RunFirstOutput(IReadOnlyList<OrtTensor> inputs) => Run(inputs)[0];
}
