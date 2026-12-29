using Carter;
using PoFightJudge.Api.Features.Voice;
using PoFightJudge.Shared;
using PoFightJudge.Shared.Models;

namespace PoFightJudge.Api.Features.Diagnostics;

/// <summary>Feature flags read by the WASM client on boot.</summary>
public sealed class FeatureFlagEndpoints : ICarterModule
{
    public void AddRoutes(IEndpointRouteBuilder app) =>
        app.MapGet(ApiRoutes.Features.Url, (IConfiguration config, IHostEnvironment env, ITranscriptionService transcription) =>
            Results.Ok(new FeatureFlagsDto(
                UseFakeAi: DiagEndpoints.IsFakeAi(env, config),
                DevGuestEnabled: !env.IsProduction(),
                HumanInWatch: transcription.IsEnabled,
                FishVoices: false)))
            .AllowAnonymous().WithTags("Diagnostics");
}
