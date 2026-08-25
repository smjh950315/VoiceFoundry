using System.Buffers;
using System.Security.Cryptography;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Hosting.Uploads;

/// <summary>Stores uploads below the configured directory using generated, content-based names.</summary>
public sealed class LocalSourceUploadService : ISourceUploadService
{
    private const int BufferSize = 1024 * 1024;
    private readonly ISourceCatalog _sourceCatalog;
    private readonly VoiceFoundryUploadOptions _options;

    public LocalSourceUploadService(
        ISourceCatalog sourceCatalog,
        VoiceFoundryUploadOptions options)
    {
        _sourceCatalog = sourceCatalog;
        _options = options;
    }

    public async Task<SourceMedia> UploadAsync(
        Stream content,
        string fileName,
        long? declaredLength = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        if (!content.CanRead)
            throw new InvalidDataException("The uploaded content cannot be read.");
        if (declaredLength is < 0 or > long.MaxValue)
            throw new InvalidDataException("The uploaded content length is invalid.");
        if (declaredLength > _options.MaxUploadBytes)
            throw new InvalidDataException($"The uploaded file exceeds the {_options.MaxUploadBytes:N0}-byte limit.");
        if (fileName.Contains('/') || fileName.Contains('\\'))
            throw new InvalidDataException("The uploaded file name must not contain a directory.");

        var safeFileName = Path.GetFileName(fileName);
        var extension = Path.GetExtension(safeFileName).ToLowerInvariant();
        if (!VoiceFoundryUploadDefaults.AllowedExtensions.Contains(extension))
        {
            var allowed = string.Join(", ", VoiceFoundryUploadDefaults.AllowedExtensions.OrderBy(value => value));
            throw new InvalidDataException($"The file type '{extension}' is not supported. Allowed types: {allowed}.");
        }

        var temporaryPath = Path.Combine(_options.UploadPath, $".uploading-{Guid.NewGuid():N}");
        string? targetPath = null;
        var createdTarget = false;

        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long totalBytes = 0;
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            try
            {
                await using var output = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    BufferSize,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);

                while (true)
                {
                    var read = await content.ReadAsync(
                        buffer.AsMemory(0, BufferSize),
                        cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                        break;

                    totalBytes = checked(totalBytes + read);
                    if (totalBytes > _options.MaxUploadBytes)
                        throw new InvalidDataException($"The uploaded file exceeds the {_options.MaxUploadBytes:N0}-byte limit.");

                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }

                if (totalBytes == 0)
                    throw new InvalidDataException("The uploaded file is empty.");

                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            var contentHash = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            var sourceId = $"source-{contentHash[..24]}-{extension.TrimStart('.')}";
            targetPath = Path.Combine(_options.UploadPath, $"{sourceId}{extension}");

            if (File.Exists(targetPath))
            {
                File.Delete(temporaryPath);
            }
            else
            {
                File.Move(temporaryPath, targetPath);
                createdTarget = true;
            }

            var source = new SourceMedia
            {
                Id = sourceId,
                Path = Path.GetFullPath(targetPath),
                FileName = safeFileName,
                ContentHash = contentHash,
            };

            await _sourceCatalog.UpsertAsync(source, cancellationToken).ConfigureAwait(false);
            return source;
        }
        catch
        {
            TryDelete(temporaryPath);
            if (createdTarget && targetPath is not null)
                TryDelete(targetPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
