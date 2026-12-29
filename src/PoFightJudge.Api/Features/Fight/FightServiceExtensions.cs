using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PoFightJudge.Api.Features.Ai;
using PoFightJudge.Api.Features.Ai.Fakes;
using PoFightJudge.Api.Features.Live;

namespace PoFightJudge.Api.Features.Fight;

public static partial class FightServiceExtensions
{
    public static IServiceCollection AddPoFight(this IServiceCollection services, IConfiguration configuration, AiMode ai)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(ai);

        services.Configure<DebateOptions>(configuration.GetSection(DebateOptions.Section));
        services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<DebateOptions>>().Value);
        services.AddSingleton(LiveOptions.FromConfiguration(configuration));
        services.AddSingleton<LiveSocketConnector>(_ => LiveSockets.ConnectAsync);

        services.AddSingleton<LiveClientFactory>(sp => ai.UseFakes || ai.AzureEndpoint is null
            ? () => new FakeLiveClient(sp.GetRequiredService<TimeProvider>())
            : () => new AzureRealtimeClient(
                ct => AzureRealtimeClient.ConnectAsync(
                    AzureRealtimeClient.AddressFor(ai.AzureEndpoint, sp.GetRequiredService<GeminiModelOptions>().Live),
                    sp.GetRequiredService<AzureOpenAiToken>(),
                    ct),
                sp.GetRequiredService<LiveOptions>(),
                sp.GetRequiredService<GeminiModelOptions>(),
                sp.GetRequiredService<ILogger<AzureRealtimeClient>>()));

        services.AddSingleton<LiveSinkFactory>(sp =>
            matchId => new HubClientSink(sp.GetRequiredService<IHubContext<LiveHub>>(), matchId));

        services.TryAddSingleton<IAnalysisIntake, UnreadAnalysisIntake>();
        services.AddSingleton<SessionRegistry>();
        services.AddHostedService(sp => sp.GetRequiredService<SessionRegistry>());
        services.AddSignalR(hub => hub.EnableDetailedErrors = false).AddMessagePackProtocol();
        return services;
    }

    private sealed partial class UnreadAnalysisIntake(ILogger<UnreadAnalysisIntake> logger) : IAnalysisIntake
    {
        public ValueTask SubmitAsync(string userId, Shared.Identifiers.MatchId matchId, CancellationToken ct)
        {
            LogNotAnalysed(logger, matchId.Value);
            return ValueTask.CompletedTask;
        }

        [LoggerMessage(EventId = 4110, Level = LogLevel.Information, Message = "Fight {MatchId} is recorded but there is no analysis pipeline to read it yet")]
        private static partial void LogNotAnalysed(ILogger logger, string matchId);
    }
}
