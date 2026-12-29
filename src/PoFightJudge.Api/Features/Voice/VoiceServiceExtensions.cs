using PoFightJudge.Api.Features.Ai;
using PoFightJudge.Api.Features.Ai.Fakes;
using PoFightJudge.Shared.Configuration;

namespace PoFightJudge.Api.Features.Voice;

/// <summary>Registers the voice slice: caching TTS in front of Azure OpenAI TTS (or fake) and Azure transcription (or fake).</summary>
public static class VoiceServiceExtensions
{
    public static IServiceCollection AddPoVoice(this IServiceCollection services, IConfiguration configuration, AiMode mode)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(mode);

        services.AddSingleton(new TtsRoutingOptions(
            WireFormat: TtsAudioFormats.Normalize(configuration[ConfigKeys.Ai.TtsWireFormat]),
            CacheEnabled: configuration.GetValue<bool>(Toggles.TtsCache)));

        if (configuration.GetValue<bool>(Toggles.TtsCache))
        {
            services.AddSingleton<ITtsCache, BlobTtsCache>();
        }
        else
        {
            services.AddSingleton<ITtsCache, NullTtsCache>();
        }

        services.AddSingleton<CachingTtsService>();

        if (mode.UseFakes)
        {
            services.AddSingleton<ITranscriptionService, FakeTranscription>();
        }
        else
        {
            services.AddSingleton<ITranscriptionService, AzureTranscriptionService>();
        }

        return services;
    }
}
