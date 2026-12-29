using PoFightJudge.Shared.Models;

namespace PoFightJudge.Api.Features.Analysis;

/// <summary>Diarized transcription of a whole recording, implemented by <see cref="AzureTranscribeClient"/> and fakes.</summary>
public interface IGeminiTranscribeClient
{
    Task<TranscriptDto> TranscribeAsync(string fileUri, string mimeType, CancellationToken ct);
}
