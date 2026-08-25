using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Application.Management;

/// <summary>Read-only data used by the management dashboard.</summary>
public sealed record ManagementOverview
{
    public required IReadOnlyList<SourceMedia> Sources { get; init; }
    public required IReadOnlyList<ExportedDataset> Datasets { get; init; }
    public DateTimeOffset GeneratedAt { get; init; }
}
