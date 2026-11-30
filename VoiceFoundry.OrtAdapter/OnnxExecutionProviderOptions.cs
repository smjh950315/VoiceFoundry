namespace VoiceFoundry.OrtAdapter;

/// <summary>Execution providers supported by the VoiceFoundry CyhOrt adapter.</summary>
public enum OnnxExecutionProviderKind
{
    Cpu,
    OpenVino,
}

/// <summary>Validated settings used to create one ONNX model session.</summary>
public sealed record OnnxExecutionProviderOptions
{
    public static OnnxExecutionProviderOptions Cpu { get; } = new();

    public OnnxExecutionProviderKind Provider { get; init; } = OnnxExecutionProviderKind.Cpu;

    /// <summary>Provider-specific device. OpenVINO currently accepts CPU or GPU.</summary>
    public string? Device { get; init; }

    public string ProviderName => Provider switch
    {
        OnnxExecutionProviderKind.Cpu => "cpu",
        OnnxExecutionProviderKind.OpenVino => "openvino",
        _ => throw new InvalidOperationException($"Unsupported ONNX execution provider '{Provider}'."),
    };

    public OnnxExecutionProviderOptions NormalizeAndValidate(string settingName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingName);

        return Provider switch
        {
            OnnxExecutionProviderKind.Cpu when string.IsNullOrWhiteSpace(Device) => this with { Device = null },
            OnnxExecutionProviderKind.Cpu => throw new InvalidOperationException(
                $"{settingName}:Device is valid only when Provider is 'openvino'."),
            OnnxExecutionProviderKind.OpenVino when
                string.Equals(Device, "CPU", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Device, "GPU", StringComparison.OrdinalIgnoreCase) =>
                    this with { Device = Device!.Trim().ToUpperInvariant() },
            OnnxExecutionProviderKind.OpenVino => throw new InvalidOperationException(
                $"{settingName}:Device must be explicitly set to 'CPU' or 'GPU' when Provider is 'openvino'."),
            _ => throw new InvalidOperationException(
                $"{settingName}:Provider '{Provider}' is unsupported."),
        };
    }

    public static OnnxExecutionProviderOptions Parse(
        string? provider,
        string? device,
        string settingName)
    {
        var kind = string.IsNullOrWhiteSpace(provider) ||
            provider.Equals("cpu", StringComparison.OrdinalIgnoreCase)
                ? OnnxExecutionProviderKind.Cpu
                : provider.Equals("openvino", StringComparison.OrdinalIgnoreCase)
                    ? OnnxExecutionProviderKind.OpenVino
                    : throw new InvalidOperationException(
                        $"{settingName}:Provider '{provider}' is unsupported. Expected 'cpu' or 'openvino'.");

        return new OnnxExecutionProviderOptions
        {
            Provider = kind,
            Device = device,
        }.NormalizeAndValidate(settingName);
    }
}
