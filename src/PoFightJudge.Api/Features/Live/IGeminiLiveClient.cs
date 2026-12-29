using System.Threading.Channels;

namespace PoFightJudge.Api.Features.Live;

/// <summary>One live audio conversation with the host model (implemented by <see cref="AzureRealtimeClient"/> and fakes).</summary>
public interface IGeminiLiveClient : IAsyncDisposable
{
    ChannelReader<LiveServerEvent> Events { get; }

    string? ResumptionHandle { get; }

    Task ConnectAsync(LiveSessionConfig config, CancellationToken ct);

    Task SendAudioAsync(ReadOnlyMemory<byte> pcm16k, CancellationToken ct);

    Task SendTextAsync(string text, CancellationToken ct);

    Task SendToolResponseAsync(string id, string name, object result, CancellationToken ct);

    Task CloseAsync(CancellationToken ct);
}

/// <summary>Makes one client per connection; reconnecting means asking for another.</summary>
public delegate IGeminiLiveClient LiveClientFactory();
