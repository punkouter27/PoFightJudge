using Microsoft.AspNetCore.Components;
using PoFightJudge.Client.Features.Fight.Components;
using PoFightJudge.Client.Features.Stats;
using PoFightJudge.Client.Layout.Components;
using PoFightJudge.Client.Services;
using PoFightJudge.Shared.Identifiers;
using PoFightJudge.Shared.Models;

namespace PoFightJudge.Client.Features.Fight;

/// <summary>
/// What a fight came to. Polls until the analysis report is ready, then displays the ruling, forensics, highlights,
/// claims, metrics, and coaching tips immediately with zero ceremony delay.
/// </summary>
public sealed partial class Verdict : ComponentBase, IDisposable
{
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);
    internal static readonly TimeSpan ListeningInterval = TimeSpan.FromSeconds(20);
    internal static readonly TimeSpan PollLimit = TimeSpan.FromMinutes(5);

    private readonly CancellationTokenSource _leaving = new();
    private AnalysisReportDto? _report;
    private IReadOnlyList<TurnDto> _turns = [];
    private HighlightReel? _reel;
    private MatchDto? _match;
    private AnalysisStatus _status = AnalysisStatus.Queued;
    private string? _problem;
    private bool _retrying;
    private int _tab;
    private AnalysisSignal? _signal;
    private TaskCompletionSource _nudge = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _storying;
    private string? _storyNote;
    private string? _rematchProblem;
    private bool _rematching;

    [Parameter] public string MatchIdText { get; set; } = string.Empty;

    [Inject] private IApiClient Api { get; set; } = default!;

    [Inject] private TimeProvider Clock { get; set; } = default!;

    [Inject] private NavigationManager Nav { get; set; } = default!;

    [Inject] private SetupMemory Memory { get; set; } = default!;

    [Inject] private SaveInterop Save { get; set; } = default!;

    [Inject] private AudioInterop Audio { get; set; } = default!;

    [Inject] private IServiceProvider Services { get; set; } = default!;

    [Inject] private Preferences Prefs { get; set; } = default!;

    private string Title => _report is null ? "Reading it back" : _report.Topic is { Length: > 0 } topic ? topic : "The ruling";

    private string Lead => _report is null
        ? "The fight is over. Somebody is going through it."
        : "What was measured, what was made of it, and who took it.";

    private string Waiting => _status switch
    {
        AnalysisStatus.Diarizing => "Working out who said what.",
        AnalysisStatus.Judging => "Reading the argument.",
        _ => "Queued.",
    };

    private string? Winner => _report is not { Overall.Ruled: true }
        ? null
        : _report.Overall.Overall == Speaker.Player1 ? _report.Player1.Name : _report.Player2.Name;

    private Stance? WinningSide => _report is not { Overall.Ruled: true } || _match?.Side1Stance is not { } first
        ? null
        : _report.Overall.Overall == Speaker.Player1 ? first : first.Opposite();

    public static string Mark(string verdict) => verdict switch
    {
        "True" => "✅",
        "False" => "❌",
        _ => "⚠️",
    };

    private IEnumerable<(Speaker Side, PlayerReportDto Report)> Sides =>
        _report is null ? [] : [(Speaker.Player1, _report.Player1), (Speaker.Player2, _report.Player2)];

    private static string GroupName(StatGroup group) => group switch
    {
        StatGroup.Floor => "Holding the floor",
        StatGroup.Words => "The words",
        _ => "The manner",
    };

    protected override async Task OnInitializedAsync()
    {
        if (!MatchId.TryParse(MatchIdText, null, out var id))
        {
            _problem = "That is not a fight.";
            return;
        }

        try
        {
            _match = await Api.GetMatchAsync(id, _leaving.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (HttpRequestException)
        {
            _match = null;
        }

        if (Services.GetService<LiveConnectionFactory>() is { } connections)
        {
            _signal = connections.CreateSignal();
            await _signal.ListenAsync(id, Nudge, _leaving.Token);
        }

        await PollAsync(id);
    }

    private void Nudge() => Interlocked.Exchange(ref _nudge, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    private async Task<IReadOnlyList<TurnDto>> TurnsAsync(MatchId id)
    {
        try
        {
            return await Api.GetMatchTurnsAsync(id, _leaving.Token);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            return [];
        }
    }

    private async Task HearAsync(int index)
    {
        if (_reel is not null)
        {
            await _reel.HearAsync(index);
        }
    }

    public static FightCard RematchCard(MatchDto match, FightCard? last)
    {
        var one = match.Side1.Id;
        var two = match.Side2.Id;
        var persona = Enum.TryParse<HostPersonaId>(match.Persona, ignoreCase: true, out var hosted) ? hosted : HostPersonaId.Referee;

        var (oneRole, twoRole) = (ProfileRole.Husband, ProfileRole.Wife);
        if (last is not null)
        {
            if (Same(last.One, one) && Same(last.Two, two))
            {
                (oneRole, twoRole) = (last.OneRole, last.TwoRole);
            }
            else if (Same(last.One, two) && Same(last.Two, one))
            {
                (oneRole, twoRole) = (last.TwoRole, last.OneRole);
            }
        }

        return new FightCard(one, two, match.Topic, oneRole, twoRole, persona) { Device = last?.Device ?? string.Empty, OneStance = match.Side1Stance };

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    public static StoryCard Story(AnalysisReportDto report, bool rehearsal, Stance? side1Stance = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        var ruled = report.Overall.Ruled;
        var oneWon = report.Overall.Overall == Speaker.Player1;
        var winner = !ruled ? null : oneWon ? report.Player1.Name : report.Player2.Name;
        var winnerReport = !ruled ? report.Player1 : oneWon ? report.Player1 : report.Player2;
        var loser = !ruled ? null : oneWon ? report.Player2 : report.Player1;
        var slip = (loser?.Assessment.Fallacies ?? [])
            .Concat(report.Player1.Assessment.Fallacies)
            .Concat(report.Player2.Assessment.Fallacies)
            .FirstOrDefault();

        var p1Score = ArgumentScore(report.Player1.Assessment);
        var p2Score = ArgumentScore(report.Player2.Assessment);
        var bestQuote = CleanQuote(winnerReport.Assessment.BestMomentQuote)
            ?? CleanQuote(report.Player1.Assessment.BestMomentQuote)
            ?? CleanQuote(report.Player2.Assessment.BestMomentQuote);
        var bestSpeaker = CleanQuote(winnerReport.Assessment.BestMomentQuote) is not null
            ? winnerReport.Name
            : CleanQuote(report.Player1.Assessment.BestMomentQuote) is not null
                ? report.Player1.Name
                : bestQuote is not null ? report.Player2.Name : null;

        IReadOnlyList<PosterStatDto> tape =
        [
            new("Logic", report.Player1.Assessment.Logic * 10, report.Player2.Assessment.Logic * 10),
            new("Persuasion", report.Player1.Assessment.Persuasiveness * 10, report.Player2.Assessment.Persuasiveness * 10),
            new("Evidence", report.Player1.Assessment.EvidenceUse * 10, report.Player2.Assessment.EvidenceUse * 10),
            new("Listening", report.Player1.Assessment.Listening * 10, report.Player2.Assessment.Listening * 10),
        ];

        return new StoryCard(
            RulingCard.Headline(winner),
            report.Topic,
            report.Player1.Name,
            report.Player2.Name,
            report.Player1.Metrics.TalkShare,
            report.Player2.Metrics.TalkShare,
            report.Overall.Summary,
            slip?.Name,
            slip?.Quote,
            rehearsal,
            report.GeneratedAt.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture),
            SaveInterop.FileName(report.Topic, "ruling", "png"))
        {
            OneScore = ruled ? p1Score : null,
            TwoScore = ruled ? p2Score : null,
            OneStance = side1Stance?.ToString().ToUpperInvariant(),
            TwoStance = side1Stance?.Opposite().ToString().ToUpperInvariant(),
            BestQuote = bestQuote,
            BestQuoteSpeaker = bestSpeaker,
            Stats = ruled ? tape : null,
        };
    }

    private static int ArgumentScore(PlayerAssessmentDto a) =>
        Math.Clamp((a.Logic + a.Clarity + a.Persuasiveness + a.EvidenceUse + a.RebuttalQuality) * 2, 0, 100);

    private static string? CleanQuote(string? quote) =>
        string.IsNullOrWhiteSpace(quote) || string.Equals(quote.Trim(), "N/A", StringComparison.OrdinalIgnoreCase)
            ? null
            : quote.Trim();

    private async Task CallAsync()
    {
        var spoken = await Audio.SayAsync(_report!.Overall.Recap!);
        _storyNote = spoken ? null : "This browser has no voice to read the call with.";
    }

    private async Task StoryAsync()
    {
        if (_report is null || _storying)
        {
            return;
        }

        _storying = true;
        _storyNote = null;
        try
        {
            _storyNote = await Save.StoryAsync(Story(_report, _match?.IsFake ?? false, _match?.Side1Stance), _leaving.Token) switch
            {
                "saved" => "Saved 1080×1920 Fight-Night Poster PNG.",
                "failed" => "This browser would not draw the picture.",
                _ => null,
            };
        }
        finally
        {
            _storying = false;
        }
    }

    private async Task RematchAsync()
    {
        if (_match is null || _rematching)
        {
            return;
        }

        _rematching = true;
        _rematchProblem = null;
        try
        {
            var card = RematchCard(_match, await Memory.LastFightAsync());
            var started = await Api.StartFightAsync(
                new CreateFightRequest(card.Persona, card.One, card.Two, card.Topic.Length > 0 ? card.Topic : null, card.OneRole, card.TwoRole, card.OneStance),
                _leaving.Token);
            await Memory.RememberAsync(card);
            Nav.NavigateTo($"fight/{started.MatchId.Value}");
        }
        catch (Exception ex) when (ApiFailure.Describe(ex, "The rematch could not be started") is { } why)
        {
            _rematchProblem = why;
        }
        finally
        {
            _rematching = false;
        }
    }

    private void OnShareChanged(string? token)
    {
        if (_match is not null)
        {
            _match = _match with { ShareToken = token };
        }
    }

    private async Task PollAsync(MatchId id)
    {
        var started = Clock.GetUtcNow();
        while (!_leaving.IsCancellationRequested)
        {
            try
            {
                var answer = await Api.GetAnalysisAsync(id, _leaving.Token);
                _status = answer.Status;

                if (answer.Report is not null)
                {
                    _turns = await TurnsAsync(id);
                    _report = answer.Report;
                    _problem = null;
                    StateHasChanged();
                    return;
                }

                if (answer.Status == AnalysisStatus.Failed)
                {
                    _problem = answer.Error ?? "It could not be read.";
                    StateHasChanged();
                    return;
                }
            }
            catch (ApiException ex)
            {
                _problem = ex.Status == 404 ? "That fight is not here." : ex.Summary;
                StateHasChanged();
                return;
            }
            catch (HttpRequestException)
            {
            }

            if (Clock.GetUtcNow() - started > PollLimit)
            {
                _problem = "This is taking longer than it should. Try reading it again.";
                StateHasChanged();
                return;
            }

            StateHasChanged();
            try
            {
                var wait = Task.Delay(_signal is { IsListening: true } ? ListeningInterval : PollInterval, Clock, _leaving.Token);
                await Task.WhenAny(wait, Volatile.Read(ref _nudge).Task);
                _leaving.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task RetryAsync()
    {
        if (_retrying || !MatchId.TryParse(MatchIdText, null, out var id))
        {
            return;
        }

        _retrying = true;
        _problem = null;
        _status = AnalysisStatus.Queued;
        StateHasChanged();

        try
        {
            await Api.RetryAnalysisAsync(id, _leaving.Token);
            await PollAsync(id);
        }
        catch (Exception ex) when (ApiFailure.Describe(ex, "It could not be sent back to be read") is { } why)
        {
            _problem = why;
        }
        finally
        {
            _retrying = false;
        }
    }

    public void Dispose()
    {
        _leaving.Cancel();
        _ = _signal?.DisposeAsync().AsTask();
        _ = Audio.HushAsync().AsTask();
    }
}
