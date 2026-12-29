using PoFightJudge.Api.Features.Ai;
using PoFightJudge.Api.Features.Ai.Fakes;
using PoFightJudge.Api.Features.Fight;

namespace PoFightJudge.Api.Features.Analysis;

public static class AnalysisServiceExtensions
{
    public static IServiceCollection AddPoAnalysis(this IServiceCollection services, IConfiguration configuration, AiMode ai)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(ai);

        services.Configure<AnalysisOptions>(configuration.GetSection(AnalysisOptions.Section));

        if (ai.UseFakes)
        {
            services.AddSingleton<IGeminiFilesClient, FakeAnalysisClients.Files>();
            services.AddSingleton<IGeminiTranscribeClient, FakeAnalysisClients.Transcriber>();
            services.AddSingleton<IGeminiJudgeClient, FakeAnalysisClients.Judge>();
        }
        else
        {
            services.AddSingleton<IGeminiFilesClient, AzureRecordingFiles>();
            services.AddSingleton<IGeminiTranscribeClient, AzureTranscribeClient>();
            services.AddSingleton<IGeminiJudgeClient, AzureJudgeClient>();
            services.AddSingleton<IClaimChecker, AzureClaimChecker>();
        }

        services.AddSingleton<AnalysisPipeline>();
        services.AddSingleton<IAnalysisIntake>(sp => sp.GetRequiredService<AnalysisPipeline>());
        services.AddHostedService(sp => sp.GetRequiredService<AnalysisPipeline>());
        services.AddScoped<AnalysisResumer>();
        services.AddHostedService<AnalysisResumeService>();
        return services;
    }
}
