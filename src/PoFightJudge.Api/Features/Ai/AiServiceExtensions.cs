using PoFightJudge.Api.Features.Ai.Fakes;
using PoFightJudge.Api.Features.Diagnostics;
using PoFightJudge.Api.Features.Voice;
using PoFightJudge.Api.Features.Watch;
using PoFightJudge.Shared.Configuration;

namespace PoFightJudge.Api.Features.Ai;

/// <summary>
/// The one decision every AI seam consults: real Azure OpenAI providers or deterministic fakes.
/// </summary>
public sealed record AiMode(bool UseFakes, bool HasGeminiKey, string Reason, Uri? AzureEndpoint = null)
{
    public bool UsesAzure => !UseFakes && AzureEndpoint is not null;
}

public static class AiServiceExtensions
{
    public static AiMode AddPoAi(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var azure = Uri.TryCreate(configuration[ConfigKeys.Ai.AzureOpenAiEndpoint], UriKind.Absolute, out var endpoint) ? endpoint : null;
        var forced = configuration.GetValue<bool>(Toggles.UseFakes);
        var useFakes = DiagEndpoints.IsFakeAi(environment, configuration);

        var reason = (useFakes, forced) switch
        {
            (true, true) => $"{Toggles.UseFakes} is on",
            (true, false) => "no Azure OpenAI endpoint configured outside Production",
            (false, _) when azure is not null => $"Azure OpenAI at {azure.Host}",
            (false, _) => "Production without an Azure OpenAI endpoint — AI calls fail until configured (degraded mode)",
        };

        var mode = new AiMode(useFakes, HasGeminiKey: false, reason, azure);
        services.AddSingleton(mode);
        services.AddSingleton(GeminiModelOptions.FromConfiguration(configuration));
        services.AddSingleton<AiLatencyTracker>();
        services.AddGeminiClients(apiKey: null, azure);
        services.AddSingleton<AzureOpenAiToken>();

        if (useFakes)
        {
            services.AddSingleton<IGeminiText>(sp => new FakeGeminiText(sp.GetRequiredService<AiLatencyTracker>()));
            services.AddSingleton<ITtsProvider, FakeTts>();
            services.AddSingleton<IWatchAi>(_ => new FakeWatchAi());
        }
        else
        {
            services.AddSingleton<IGeminiText, AzureOpenAiText>();
            services.AddSingleton<ITtsProvider, AzureTtsService>();
            services.AddSingleton<IWatchAi, WatchAi>();
        }

        return mode;
    }
}
