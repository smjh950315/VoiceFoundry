namespace CyhOrtAdapter.Native;

/// <summary>Result of validating one model through its configured execution provider.</summary>
public sealed record OnnxModelContractProbeResult(bool Ready, string Message);

/// <summary>
/// Creates and validates one configured model session, caching the result by model fingerprint and
/// execution-provider selection.
/// </summary>
public sealed class OnnxModelContractProbe
{
    private readonly string _displayName;
    private readonly string? _modelPath;
    private readonly string _profile;
    private readonly string _applicationId;
    private readonly IOnnxSessionFactory _sessionFactory;
    private readonly Action<CyhOrtModelSession> _validate;
    private readonly object _sync = new();
    private long _cachedLength = -1;
    private DateTime _cachedLastWriteUtc;
    private string? _cachedProvider;
    private string? _cachedDevice;
    private OnnxModelContractProbeResult? _cachedResult;

    public OnnxModelContractProbe(
        string displayName,
        string? modelPath,
        string profile,
        string applicationId,
        IOnnxSessionFactory sessionFactory,
        Action<CyhOrtModelSession> validate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        ArgumentNullException.ThrowIfNull(sessionFactory);
        ArgumentNullException.ThrowIfNull(validate);

        _displayName = displayName;
        _modelPath = string.IsNullOrWhiteSpace(modelPath) ? null : Path.GetFullPath(modelPath);
        _profile = profile;
        _applicationId = applicationId;
        _sessionFactory = sessionFactory;
        _validate = validate;
    }

    public OnnxModelContractProbeResult Check(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var options = _sessionFactory.GetOptions(_profile);
        var provider = options.ProviderName;
        var device = options.Device;
        var providerDisplay = device is null ? provider : $"{provider}/{device}";
        if (_modelPath is null || !File.Exists(_modelPath))
        {
            return new OnnxModelContractProbeResult(
                false,
                $"{_displayName} model was not found for profile {_profile} ({providerDisplay}).");
        }

        long fileLength;
        DateTime lastWriteUtc;
        try
        {
            var file = new FileInfo(_modelPath);
            fileLength = file.Length;
            lastWriteUtc = file.LastWriteTimeUtc;
        }
        catch (Exception exception)
        {
            return new OnnxModelContractProbeResult(
                false,
                $"{_displayName} model cannot be inspected for profile {_profile} ({providerDisplay}): {exception.Message}");
        }

        lock (_sync)
        {
            if (_cachedResult is not null &&
                _cachedLength == fileLength &&
                _cachedLastWriteUtc == lastWriteUtc &&
                string.Equals(_cachedProvider, provider, StringComparison.Ordinal) &&
                string.Equals(_cachedDevice, device, StringComparison.Ordinal))
            {
                return _cachedResult;
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var session = _sessionFactory.Create(_modelPath, _profile, _applicationId);
                _validate(session);
                _cachedResult = new OnnxModelContractProbeResult(
                    true,
                    $"{_displayName} contract validated with {providerDisplay}.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _cachedResult = new OnnxModelContractProbeResult(
                    false,
                    $"{_displayName} is incompatible with {providerDisplay}: {exception.Message}");
            }

            _cachedLength = fileLength;
            _cachedLastWriteUtc = lastWriteUtc;
            _cachedProvider = provider;
            _cachedDevice = device;
            return _cachedResult;
        }
    }
}
