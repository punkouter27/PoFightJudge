using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using PoFightJudge.Client.Features.Watch.Components;
using PoFightJudge.Client.Layout.Components;
using PoFightJudge.Client.Services;
using PoFightJudge.Shared.Identifiers;
using PoFightJudge.Shared.Models;
using PoFightJudge.Shared.Validators;

namespace PoFightJudge.Client.Features.Watch;

/// <summary>
/// The round loop. Lines are asked for one at a time, spoken, and answered until both sides have had their rounds;
/// then the judge rules and the match is persisted server-side. The loop lives on the client because the pace of an
/// argument is a viewing decision — a spectator can interrupt it, and a person arguing a side stops it dead until
/// they have spoken.
/// </summary>
public sealed partial class WatchPlay : IAsyncDisposable
{
    /// <summary>
    /// The pause between lines when there is no audio to wait for. Without it the whole argument would appear at
    /// once, and nobody could get a slap in edgeways.
    /// </summary>
    internal static readonly TimeSpan MinimumBeat = TimeSpan.FromSeconds(1.2);

    /// <summary>The element the stage is drawn on.</summary>
    public const string StageSelector = ".stage";

    private readonly List<WatchRoundDto> _rounds = [];
    private int _revealedRounds;
    private readonly Dictionary<int, TtsAudioDto> _clips = [];
    private readonly CancellationTokenSource _leaving = new();
    private IReadOnlyList<ProfileDto> _cast = [];
    private CancellationTokenSource? _beat;
    private DateTimeOffset? _lineEndsAt;
    private Stage _stage = Stage.Arguing;
    private string? _speaking;
    private string? _pendingInterjection;
    private bool _slapUsed;
    private bool _isFake;
    private string _line = string.Empty;
    private string? _error;
    private DateTimeOffset? _retryAt;
    private Task? _countdown;
    private VerdictResponse? _verdict;
    private string? _shareToken;
    private bool _showTranscript;
    private bool _postering;

    private enum Stage
    {
        Arguing,
        WaitingForPerson,
        Judging,
        Done,
    }

    [Inject] private IApiClient Api { get; set; } = default!;

    [Inject] private FeatureGate Features { get; set; } = default!;

    [Inject] private SimulationState Simulation { get; set; } = default!;

    [Inject] private AudioInterop Audio { get; set; } = default!;

    [Inject] private MicInterop Mic { get; set; } = default!;

    [Inject] private Preferences Prefs { get; set; } = default!;

    [Inject] private TimeProvider Clock { get; set; } = default!;

    [Inject] private NavigationManager Nav { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Inject] private IServiceProvider Services { get; set; } = default!;

    private bool IsWifeLast => _stage == Stage.Arguing && _revealedRounds > 0 && !WatchTurns.IsHusband(_rounds[_revealedRounds - 1].Speaker);

    private async Task ToggleMuteAsync()
    {
        Prefs.Muted = !Prefs.Muted;
        if (Prefs.Muted)
        {
            await Audio.StopAsync(_leaving.Token);
        }
    }

    private async Task PosterAsync()
    {
        if (_verdict is null || _postering || Simulation.Husband is null || Simulation.Wife is null)
        {
            return;
        }

        _postering = true;
        try
        {
            var match = new MatchDto(
                _verdict.MatchId,
                string.Empty,
                MatchMode.Watch,
                Clock.GetUtcNow(),
                Clock.GetUtcNow(),
                Simulation.Topic,
                Simulation.Husband,
                Simulation.Wife,
                SessionPhase.Done,
                SessionStatus.Ready,
                _verdict.Winner,
                _verdict.Verdict,
                _isFake)
            { Side1Stance = Simulation.HusbandStance };

            var turns = _rounds.Select((r, i) => new TurnDto(
                _verdict.MatchId,
                i,
                WatchTurns.IsHusband(r.Speaker) ? Speaker.Player1 : Speaker.Player2,
                TurnKind.Round,
                r.Text)
            { Mood = r.Mood }).ToList();

            var card = StoryCard.FromWatch(match, turns) with
            {
                OneScore = _verdict.HusbandScore,
                TwoScore = _verdict.WifeScore,
            };

            if (Services.GetService(typeof(SaveInterop)) is SaveInterop save)
            {
                var outcome = await save.StoryAsync(card, _leaving.Token);
                if (Services.GetService(typeof(Radzen.NotificationService)) is Radzen.NotificationService notify)
                {
                    if (outcome is "saved" or "shared")
                    {
                        notify.Notify(Radzen.NotificationSeverity.Success, "Fight poster ready", "1080×1920 Fight-Night Poster PNG saved.");
                    }
                    else if (outcome == "failed")
                    {
                        notify.Notify(Radzen.NotificationSeverity.Warning, "Poster not saved", "This browser could not draw the poster.");
                    }
                }
            }
        }
        finally
        {
            _postering = false;
        }
    }

    private LeaveGuard? _guard;

    /// <summary>The side a real person is arguing, when there is one.</summary>
    private MatchSide? Person => Simulation.Human;

    /// <summary>What to wait when a 429 arrives without a header to say. One window of the server's limit.</summary>
    private static readonly TimeSpan DefaultThrottleWait = TimeSpan.FromSeconds(30);

    private string Headline => Simulation.Topic.Length == 0 ? "The argument" : Simulation.Topic;

    /// <summary>Whole seconds left of a throttle, or zero when there is nothing to wait for.</summary>
    private int RetrySeconds =>
        _retryAt is { } at && at > Clock.GetUtcNow() ? (int)Math.Ceiling((at - Clock.GetUtcNow()).TotalSeconds) : 0;

    private string Lead =>
        _stage == Stage.Done ? "The judge has ruled. The match is on the record."
        : Person is not null ? "You are in this one. Answer when it is your turn."
        : "Three rounds each, then the judge rules.";

    protected override async Task OnInitializedAsync()
    {
        if (!Simulation.IsReady && !await RecallMatchupAsync())
        {
            // Nothing to play, and nothing this tab remembers: a shared link, or a tab opened fresh.
            Nav.NavigateTo("watch");
            return;
        }

        await RememberMatchupAsync();
        await LoadCastAsync();
        await RunAsync();
    }

    /// <summary>
    /// Portraits for the personas on the stage, and which ways of speaking a turn are open. A failure here costs a
    /// face and the microphone button, not the match: the line can always be typed.
    /// </summary>
    private async Task LoadCastAsync()
    {
        try
        {
            if (!Features.Loaded)
            {
                // The gate is loaded in Program.cs; this is the browser that booted while the API was down.
                await Features.LoadAsync(_leaving.Token);
            }

            _cast = await Api.GetProfilesAsync(_leaving.Token) ?? [];
        }
        catch (ApiException)
        {
            _cast = [];
        }
        catch (HttpRequestException)
        {
            _cast = [];
        }
    }

    /// <summary>
    /// Plays the argument out from wherever it stands. It returns at three points: the person's turn, the verdict,
    /// and a failure — each of which needs something to happen before there can be another line.
    /// </summary>
    private async Task RunAsync()
    {
        var ct = _leaving.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (WatchTurns.IsComplete(_rounds.Select(r => r.Speaker)) || _rounds.Count >= WatchTurns.MaxLines)
                {
                    await JudgeAsync(ct);
                    return;
                }

                var speaker = WatchTurns.NextSpeaker(_rounds.Count, _slapUsed);
                if (SideOf(speaker).IsHuman)
                {
                    _stage = Stage.WaitingForPerson;
                    _speaking = null;
                    StateHasChanged();

                    await BeginListeningAsync();
                    return;
                }

                if (!await SpeakAsync(speaker, ct))
                {
                    return;
                }

                await BeatAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
            // The page is being left; the argument goes no further.
        }
    }

    /// <summary>Asks for one line, shows it, and speaks it. False when it could not be generated.</summary>
    private async Task<bool> SpeakAsync(string speaker, CancellationToken ct)
    {
        _stage = Stage.Arguing;
        _error = null;
        _speaking = speaker;
        StateHasChanged();

        var thrown = _pendingInterjection;
        _pendingInterjection = null;

        GenerateRoundResponse response;
        try
        {
            response = await NextLineAsync(speaker, thrown, ct);
        }
        catch (ApiException ex)
        {
            return Failed(ex);
        }
        catch (HttpRequestException ex)
        {
            return Failed($"The line could not be fetched ({ex.Message}).");
        }
        finally
        {
            // Whatever happened to it, the line is no longer arriving: the round below replaces it, and a failure
            // must not leave half a sentence on the page under a Try again.
            ClearArriving();
        }

        var round = new WatchRoundDto(speaker, response.Text, WatchTurns.NormalizeMood(response.Mood));
        _rounds.Add(round);
        _isFake |= response.IsFake;
        StateHasChanged();

        // The next line is asked for while this one is still being spoken, so the pause between them is the pause
        // a viewer expects rather than the round trip.
        StartPrefetch(ct);
        await PlayAsync(round, SideOf(speaker), ct);
        return true;
    }

    /// <summary>Fetches and plays a line's audio. A voiceless line is still a line, so a failure here is swallowed.</summary>
    private async Task PlayAsync(WatchRoundDto round, MatchSide side, CancellationToken ct)
    {
        if (side.IsHuman)
        {
            _revealedRounds = _rounds.Count;
            await InvokeAsync(StateHasChanged);
            return;
        }

        var revealed = false;
        void Reveal()
        {
            if (!revealed)
            {
                revealed = true;
                _revealedRounds = _rounds.Count;
            }
        }

        try
        {
            // Clause by clause: each one is scheduled the moment it arrives, so the line starts on its first phrase
            // rather than after the last one is synthesized. PoAudio butts them up against each other, so what the
            // listener hears is still one continuous utterance.
            var clauses = new List<TtsAudioDto>();

            // Mirrors PoAudio's own schedule clock: a clause starts where the previous one ends, or now if
            // synthesis fell behind playback. Accumulating durations onto "now" instead would push the end of the
            // line further out with every clause that arrived late, and the argument would sit through the drift.
            var endsAt = Clock.GetUtcNow();

            // The voice fetched ahead of this line, if there is one for these exact words. It is already whole, so
            // its clauses go straight onto the schedule; otherwise they are scheduled as they arrive.
#pragma warning disable VSTHRD003 // StartPrefetch started it, one turn earlier in this same loop.
            var ahead = TryTakePrefetchedAudio(out var waiting) ? await waiting : null;
#pragma warning restore VSTHRD003

            // Only for these exact words: a voice fetched for a line a slap threw away must never be played over
            // the line that replaced it.
            if (ahead is not null
                && string.Equals(ahead.SpeakerId, side.Id, StringComparison.Ordinal)
                && string.Equals(ahead.Text, round.Text, StringComparison.Ordinal))
            {
                foreach (var clause in ahead.Clauses)
                {
                    await ScheduleAsync(clause);
                }
            }
            else
            {
                await foreach (var chunk in Api.StreamRoundAudioAsync(new RoundAudioRequest(ProfileId.From(side.Id), round.Text), ct))
                {
                    await ScheduleAsync(chunk.Audio);
                }
            }

            async Task ScheduleAsync(TtsAudioDto clause)
            {
                if (clause.IsEmpty)
                {
                    return;
                }

                clauses.Add(clause);
                var spoken = Prefs.Muted
                    ? TimeSpan.Zero
                    : await Audio.EnqueueAsync(clause, AudioInterop.PanFor(WatchTurns.IsHusband(round.Speaker)), ct);
                var now = Clock.GetUtcNow();
                endsAt = (endsAt > now ? endsAt : now) + spoken;

                // Re-read on every clause: the first is already playing while the rest are still being made, and
                // the beat has to know how long the whole line runs, not how long its first phrase did.
                _lineEndsAt = endsAt;

                // Reveal text in lockstep with the voice starting.
                Reveal();

                // The line is being spoken now rather than merely written, and the stage says so — the speaking
                // corner, the meter and the caret all read state this loop is the only thing moving. Through the
                // dispatcher, because a clause arrives on whatever thread its continuation landed on.
                await InvokeAsync(StateHasChanged);
            }

            // Kept as well as played: the same bytes are what the verdict archives and a replay plays back.
            var index = _rounds.IndexOf(round);
            if (index >= 0 && TtsAudioDto.Join(clauses) is { } whole)
            {
                _clips[index] = whole;
            }
        }
        catch (ApiException)
        {
            // The voice chain is down; the line stays on screen and the argument carries on.
        }
        catch (HttpRequestException)
        {
        }
        finally
        {
            // If the audio was voiceless, empty, or failed, ensure the line is still shown.
            Reveal();
            await InvokeAsync(StateHasChanged);
        }
    }

    /// <summary>Holds the argument for as long as the line takes to speak, or a readable beat when it is silent.</summary>
    private async Task BeatAsync(CancellationToken ct)
    {
        using var beat = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _beat = beat;
        try
        {
            var pending = await Audio.PendingAsync(beat.Token);
            var remaining = _lineEndsAt is { } ends ? ends - Clock.GetUtcNow() : TimeSpan.Zero;
            var wait = Max(Max(pending, remaining), MinimumBeat);
            await Task.Delay(wait, Clock, beat.Token);

            static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // A slap landed mid-sentence: the reaction starts now rather than after the line finishes.
        }
        finally
        {
            _beat = null;
            _lineEndsAt = null;
        }
    }

    /// <summary>Takes the interjection, cuts the speaker off, and lets the loop pick the reaction up.</summary>
    private async Task ThrowAsync(Interjection heckle)
    {
        if (_slapUsed || _stage != Stage.Arguing)
        {
            return;
        }

        _slapUsed = true;
        _pendingInterjection = heckle.Key;
        DropPrefetch();

        try
        {
            await JS.InvokeVoidAsync("navigator.vibrate", _leaving.Token, 70);
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
        }

        await Audio.StopAsync(_leaving.Token);
        if (_beat is { } interrupted)
        {
            await interrupted.CancelAsync();
        }
    }

    private async Task OnLineTypedAsync(ChangeEventArgs e)
    {
        _line = e.Value?.ToString() ?? string.Empty;
        await StopListeningAsync();
    }

    /// <summary>The person's line, typed. Their spoken turn arrives with the microphone.</summary>
    private async Task SayAsync()
    {
        // Sending is the end of the turn however the words got there, so an open microphone is let go rather than
        // standing in the way: whoever typed this is finished, and the pause that ends a spoken turn is not coming.
        await StopListeningAsync();

        var said = _line.Trim();
        if (said.Length == 0 || _stage != Stage.WaitingForPerson)
        {
            return;
        }

        // What register they said it in is read from their words when the match is analysed, not guessed here; the
        // default is the middle of the scale, exactly as the server treats a line whose mood it does not know.
        var speaker = WatchTurns.NextSpeaker(_rounds.Count, _slapUsed);
        _rounds.Add(new WatchRoundDto(speaker, said, WatchTurns.NormalizeMood(null)));
        _revealedRounds = _rounds.Count;
        _line = string.Empty;
        _stage = Stage.Arguing;
        await RunAsync();
    }

    private async Task JudgeAsync(CancellationToken ct)
    {
        _stage = Stage.Judging;
        _speaking = null;
        StateHasChanged();

        try
        {
            var topic = Simulation.Topic.Length == 0 ? null : Simulation.Topic;
            _verdict = await Api.VerdictAsync(new VerdictRequest(Simulation.Husband!, Simulation.Wife!, WithClips(), topic, HusbandStance: Simulation.HusbandStance), ct);
            _stage = Stage.Done;
            _error = null;
            StateHasChanged();
            await ReadRulingAsync(_verdict, ct);
        }
        catch (ApiException ex)
        {
            Failed(ex);
        }
        catch (HttpRequestException ex)
        {
            Failed($"The judge could not be reached ({ex.Message}).");
        }

        StateHasChanged();
    }

    /// <summary>
    /// The judge reads the ruling out from the middle of the stage, in a voice that is neither side's (no speaker on
    /// the request). A voice that fails leaves the ruling on the card, which is where it was going to be anyway.
    /// </summary>
    private async Task ReadRulingAsync(VerdictResponse verdict, CancellationToken ct)
    {
        var winner = verdict.Winner.Length == 0 ? null : NameOfSide(verdict.Winner);
        var said = $"{RulingCard.Headline(winner)} {verdict.Verdict}".Trim();
        if (said.Length > WatchLimits.MaxLineLength)
        {
            said = said[..WatchLimits.MaxLineLength];
        }

        try
        {
            await foreach (var chunk in Api.StreamRoundAudioAsync(new RoundAudioRequest(null, said), ct))
            {
                if (!Prefs.Muted)
                {
                    await Audio.EnqueueAsync(chunk.Audio, AudioInterop.Centre, ct);
                }
            }
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            // The ruling is printed; the voice is a bonus.
        }
    }

    private async Task RetryAsync()
    {
        _error = null;
        _stage = _rounds.Count == 0 ? Stage.Arguing : _stage;
        StateHasChanged();
        await RunAsync();
    }

    private async Task RematchAsync()
    {
        await Audio.StopAsync(_leaving.Token);
        _rounds.Clear();
        _revealedRounds = 0;
        _clips.Clear();
        _verdict = null;
        _shareToken = null;
        _showTranscript = false;
        _error = null;
        _slapUsed = false;
        _pendingInterjection = null;
        _isFake = false;
        _stage = Stage.Arguing;
        DropPrefetch();
        await RunAsync();
    }

    private void Leave()
    {
        _guard?.Allow();
        Nav.NavigateTo("watch");
    }

    /// <summary>
    /// The matchup, kept for the life of the tab. The page holds it in memory, so a reload used to land on the setup
    /// screen with the argument gone; now a reload starts the same two over on the same topic.
    /// </summary>
    private const string MatchupKey = "po-watch-matchup";

    private sealed record Matchup(MatchSide Husband, MatchSide Wife, string Topic, Stance? HusbandStance = null);

    private async Task RememberMatchupAsync()
    {
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(new Matchup(Simulation.Husband!, Simulation.Wife!, Simulation.Topic, Simulation.HusbandStance), System.Text.Json.JsonSerializerOptions.Web);
            await JS.InvokeVoidAsync("sessionStorage.setItem", _leaving.Token, MatchupKey, json);
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            // Storage is blocked, or there is no browser here. A reload goes back to setup, as it always did.
        }
    }

    private async Task<bool> RecallMatchupAsync()
    {
        try
        {
            var json = await JS.InvokeAsync<string?>("sessionStorage.getItem", _leaving.Token, MatchupKey);
            if (string.IsNullOrEmpty(json) || System.Text.Json.JsonSerializer.Deserialize<Matchup>(json, System.Text.Json.JsonSerializerOptions.Web) is not { Husband: not null, Wife: not null } kept)
            {
                return false;
            }

            Simulation.Set(kept.Husband, kept.Wife, kept.Topic);
            return true;
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException or System.Text.Json.JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// The argument with each line's audio attached, for the one request that archives it. A line nobody spoke —
    /// a person's turn, or one the voice chain could not manage — simply travels without a clip.
    /// </summary>
    private IReadOnlyList<WatchRoundDto> WithClips() =>
        [.. _rounds.Select((round, index) => _clips.TryGetValue(index, out var clip) ? round with { Audio = clip } : round)];

    /// <summary>Records a failure and stops the loop. Always false, so a caller can return it directly.</summary>
    private bool Failed(string message)
    {
        _error = message;
        _speaking = null;
        StateHasChanged();
        return false;
    }

    /// <summary>
    /// The same, for an answer from the API. A throttle is held apart from a fault: it carries a wait, and until that
    /// wait is up there is nothing to try again.
    /// </summary>
    private bool Failed(ApiException ex)
    {
        if (ex.IsThrottled)
        {
            StartCountdown(ex.RetryAfter ?? DefaultThrottleWait);
        }

        return Failed(ex.Summary);
    }

    /// <summary>Ticks once a second so the wait counts down on screen, and clears itself when the window is up.</summary>
    private void StartCountdown(TimeSpan wait)
    {
        _retryAt = Clock.GetUtcNow() + wait;
        _countdown = CountDownAsync();
    }

    private async Task CountDownAsync()
    {
        while (!_leaving.IsCancellationRequested && RetrySeconds > 0)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), Clock, _leaving.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            StateHasChanged();
        }

        _retryAt = null;
        StateHasChanged();
    }

    private MatchSide SideOf(string speaker) =>
        WatchTurns.IsHusband(speaker) ? Simulation.Husband! : Simulation.Wife!;

    private bool IsSpeaking(string speaker) => string.Equals(_speaking, speaker, StringComparison.Ordinal);

    private string NameOf(string speaker) => SideOf(speaker).DisplayName;

    /// <summary>The display name behind a side id, for the ruling.</summary>
    private string NameOfSide(string id) =>
        string.Equals(Simulation.Husband?.Id, id, StringComparison.OrdinalIgnoreCase) ? Simulation.Husband!.DisplayName
        : string.Equals(Simulation.Wife?.Id, id, StringComparison.OrdinalIgnoreCase) ? Simulation.Wife!.DisplayName
        : id;

    private ProfileDto? ProfileFor(MatchSide? side) =>
        side is null || side.IsHuman
            ? null
            : _cast.FirstOrDefault(p => string.Equals(p.Persona.Initials, side.Id, StringComparison.OrdinalIgnoreCase));

    public async ValueTask DisposeAsync()
    {
        await _leaving.CancelAsync();
        DropPrefetch();
        await Mic.CancelAsync(CancellationToken.None);
        _beat?.Dispose();
        _beat = null;
        _countdown = null;
        StopLevelWatch();
        _leaving.Dispose();
        await Audio.StopAsync(CancellationToken.None);
    }
}
