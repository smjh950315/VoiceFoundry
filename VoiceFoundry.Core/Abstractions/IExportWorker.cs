using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Exports approved and authorized segments into a dataset manifest and audio artifacts.</summary>
public interface IExportWorker : IVoiceFoundryWorker<ExportArguments, ExportedDataset>
{
}
