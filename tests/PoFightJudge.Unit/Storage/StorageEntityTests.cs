using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using PoFightJudge.Api.Common;
using PoFightJudge.Api.Features.Storage;
using PoFightJudge.Shared.Configuration;
using PoFightJudge.Shared.Identifiers;
using PoFightJudge.Shared.Models;

namespace PoFightJudge.Unit.Storage;

public class StorageEntityTests
{
    private static readonly DateTimeOffset At = new(2026, 9, 6, 20, 41, 0, TimeSpan.Zero);

    private static MatchDto Match(MatchMode mode = MatchMode.Watch) => new(
        MatchId.New(),
        "user-1",
        mode,
        At,
        At.AddMinutes(4),
        "the thermostat",
        mode == MatchMode.Watch ? MatchSide.Persona("MAH", "Matthew") : MatchSide.Human("AB", "Alex"),
        mode == MatchMode.Watch ? MatchSide.Persona("KSH", "Kimberly") : MatchSide.Human("CD", "Casey"),
        SessionPhase.Done,
        SessionStatus.Ready,
        "MAH",
        "He held the point.",
        IsFake: true)
    {
        Persona = "Referee",
        AudioBlobName = "audio/x.wav",
    };

    [Fact]
    public void An_analysis_report_is_chunked_across_properties_and_rejoins_intact()
    {
        var id = MatchId.New();
        var report = string.Concat(Enumerable.Range(0, 90_000).Select(i => (char)('a' + (i % 26))));
        var dto = new AnalysisRecordDto(id, AnalysisStatus.Ready, report, null, At);

        var entity = AnalysisEntity.From(dto);

        entity.RowKey.Should().Be(AnalysisEntity.FixedRowKey);
        entity.Json0!.Length.Should().Be(AnalysisEntity.ChunkSize, "a Table property caps at 64 KB, so the report is split");
        entity.Json2.Should().NotBeNullOrEmpty();
        entity.Json3.Should().BeNull("only as many chunks as the report needs are written");
        entity.ToDto().Should().Be(dto);

        // Real Azure Storage is required locally and in Azure; Azurite / emulator endpoints and toggles are refused.
        foreach (var forbidden in new[]
                 {
                     "UseDevelopmentStorage=true",
                     "https://127.0.0.1:10002/devstoreaccount1",
                     "https://127.0.0.1:12002/devstoreaccount1",
                     "http://localhost:10000/devstoreaccount1",
                     "https://azurite.local/table",
                 })
        {
            var cfg = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal) { [ConfigKeys.Storage.TableEndpoint] = forbidden })
                .Build();
            var act = () => StorageServiceExtensions.EndpointOrPlaceholder(cfg, ConfigKeys.Storage.TableEndpoint, "table");
            act.Should().Throw<InvalidOperationException>($"emulator value '{forbidden}' must be refused");
        }

        var toggleCfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal) { [$"{Toggles.Section}:UseAzurite"] = "true" })
            .Build();
        var env = Substitute.For<IHostEnvironment>();
        env.EnvironmentName.Returns(Environments.Development);
        var addStorage = () => new ServiceCollection().AddPoStorage(toggleCfg, env);
        addStorage.Should().Throw<InvalidOperationException>("legacy UseAzurite toggle must be refused");

        var realCfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [ConfigKeys.Storage.TableEndpoint] = "https://stpofightjudge2.table.core.windows.net/",
            })
            .Build();
        StorageServiceExtensions.EndpointOrPlaceholder(realCfg, ConfigKeys.Storage.TableEndpoint, "table")
            .Should().Be(new Uri("https://stpofightjudge2.table.core.windows.net/"));
    }
}
