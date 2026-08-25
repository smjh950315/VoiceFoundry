namespace VoiceFoundry.Core.Models;

/// <summary>Lifecycle state persisted for a Web-managed pipeline job.</summary>
public enum PipelineJobStatus
{
    Queued,
    Running,
    Completed,
    Failed,
    Cancelled,
}
