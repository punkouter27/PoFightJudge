namespace PoFightJudge.Api.Features.Analysis;

public sealed record GeminiFile(string Name, string Uri, string State, string MimeType);

/// <summary>Temp recording lifetime contract used by <see cref="AnalysisPipeline"/> (implemented by <see cref="AzureRecordingFiles"/> and fakes).</summary>
public interface IGeminiFilesClient
{
    Task<GeminiFile> UploadAsync(Stream content, long length, string mimeType, string displayName, CancellationToken ct);

    Task<GeminiFile> GetAsync(string name, CancellationToken ct);

    Task DeleteAsync(string name, CancellationToken ct) => Task.CompletedTask;

    async Task<GeminiFile> UploadAndWaitAsync(Stream content, long length, string mimeType, string displayName, TimeProvider clock, CancellationToken ct)
    {
        var file = await UploadAsync(content, length, mimeType, displayName, ct);
        var backoff = new PollBackoff(TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30), clock);
        while (string.Equals(file.State, "PROCESSING", StringComparison.Ordinal) && await backoff.WaitAsync(ct))
        {
            file = await GetAsync(file.Name, ct);
        }

        return string.Equals(file.State, "ACTIVE", StringComparison.Ordinal)
            ? file
            : throw new InvalidOperationException($"Recording file {file.Name} is {file.State}.");
    }
}
