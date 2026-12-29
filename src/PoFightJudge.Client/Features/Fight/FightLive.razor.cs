using Blazored.LocalStorage;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using PoFightJudge.Client.Features.Fight.Components;
using PoFightJudge.Client.Layout.Components;
using PoFightJudge.Client.Services;
using PoFightJudge.Shared.Identifiers;
using PoFightJudge.Shared.Models;

namespace PoFightJudge.Client.Features.Fight;

/// <summary>
/// One fight, as it happens. The page joins the fight, opens the microphone, plays the host back and shows what is
/// being said; when the ruling is in it hands over to the verdict.
/// </summary>
/// <remarks>
/// Everything the fight sends arrives on a background connection, so every handler hops back onto the renderer
/// before touching state. Without that the page would update from the wrong thread and render half-written state.
/// </remarks>
public sealed partial class FightLive : ComponentBase, ILiveFightListener, IAsyncDisposable
{
    public const string StageSelector = ".stage";

    /// <summary>Where the debate clock starts running hot.</summary>
    private const int HeatFromSeconds = 30;

    private readonly CaptionLog _captions = new();

    /// <summary>Who has done the talking so far, for the tug-of-war under the scoreboard.</summary>
    private readonly FloorClock _floor = new();

    /// <summary>The same clock fed loud seconds instead of voiced ones, for the calm meter.</summary>
    private readonly FloorClock _loud = new();

    private readonly CancellationTokenSource _leaving = new();

    /// <summary>Their records and their series, for the tale of the tape before the bell.</summary>
    private FighterStatsDto? _oneStats;
    private FighterStatsDto? _twoStats;
    private HeadToHeadDto? _series;

    /// <summary>Where the choice of table mode is kept, so a phone that lives on the table opens in it next time.</summary>
    private const string TableKey = "pofightjudge:table";

    /// <summary>Table mode: the stage takes the whole screen, in words big enough to read from a chair.</summary>
    private bool _table;

    /// <summary>Whether the tale of the tape is over the stage, and the timer that takes it down.</summary>
    private bool _tape;
    private Task? _tapeDown;
    private LiveConnection? _connection;
    private FighterDto? _oneRecord;
    private FighterDto? _twoRecord;
    private DebateSnapshotDto? _snapshot;

    /// <summary>The last fallacy the host called, stamped over the captions until the next one.</summary>
    private LiveFlagDto? _flag;
    private bool _listening;
    private bool _hostSpeaking;
    private bool _reconnecting;
    private bool _ending;
    private string? _problem;
    private string? _fatal;
    private Speaker? _lastFloor;

    [Parameter] public string MatchIdText { get; set; } = string.Empty;

    [Inject] private LiveAudio Audio { get; set; } = default!;

    [Inject] private SetupMemory Memory { get; set; } = default!;

    [Inject] private LiveConnectionFactory Connections { get; set; } = default!;

    [Inject] private IApiClient Api { get; set; } = default!;

    [Inject] private NavigationManager Nav { get; set; } = default!;

    private LeaveGuard? _guard;

    [Inject] private IJSRuntime Js { get; set; } = default!;

    [Inject] private TimeProvider Clock { get; set; } = default!;

    [Inject] private ILocalStorageService Storage { get; set; } = default!;

    private SessionPhase Phase => _snapshot?.Phase ?? SessionPhase.Intro;

    private string Player1 => _snapshot?.Player1Name is { Length: > 0 } name ? name : "Fighter one";

    private string Player2 => _snapshot?.Player2Name is { Length: > 0 } name ? name : "Fighter two";

    private string HostName => HostPersonaCatalogue.For(_snapshot?.Persona ?? HostPersonaId.Referee).Name;

    private string Title => _snapshot?.Topic is { Length: > 0 } topic ? topic : "The fight";

    private string Lead => _listening
        ? "The host moderates the turns. Speak when it hands you the floor."
        : "Connecting you to the host.";

    protected override async Task OnInitializedAsync()
    {
        if (!MatchId.TryParse(MatchIdText, null, out var id))
        {
            _fatal = "That is not a fight.";
            return;
        }

        try
        {
            _table = string.Equals((await Storage.GetItemAsStringAsync(TableKey))?.Trim('"'), "on", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
        }

        _connection = Connections.Create();
        try
        {
            await _connection.ConnectAsync(id, this);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _fatal = $"This fight could not be joined ({ex.Message}). It may have already ended.";
            return;
        }

        // The microphone opens only once the fight is joined, so nothing is recorded into nowhere.
        // The microphone chosen and tested at setup, so the fight opens the one that was proved to work.
        var started = await Audio.StartCaptureAsync(_connection, await Memory.MicAsync());
        if (!started.Started)
        {
            _fatal = MicError.Describe(started.Error);
            return;
        }

        _listening = true;
    }

    public void OnHostAudio(byte[] pcm24k) => Dispatch(async () =>
    {
        _hostSpeaking = true;
        await Audio.PlayAsync(pcm24k);
    });

    public void OnHostInterrupted() => Dispatch(async () =>
    {
        _hostSpeaking = false;
        await Audio.ClearPlaybackAsync();
    });

    /// <summary>
    /// A caption fragment. These arrive several times a second while a line is being rewritten, and they say
    /// nothing about the phase, the clock, the host or the scoreboard — CaptionFeed subscribes to the log and
    /// redraws itself, so the page is only redrawn for the one fragment that does change something up here.
    /// </summary>
    public void OnCaption(CaptionDto caption)
    {
        _captions.Add(caption);

        // The host has finished a sentence; anything still queued is the tail of it.
        if (caption is { Speaker: Speaker.Host, Final: true } && _hostSpeaking)
        {
            Dispatch(() =>
            {
                _hostSpeaking = false;
                return Task.CompletedTask;
            });
        }
    }

    public void OnSnapshot(DebateSnapshotDto snapshot) => Dispatch(async () =>
    {
        var first = _snapshot is null;
        var flag = NewFlag(_snapshot, snapshot);
        _snapshot = snapshot;
        if (flag is not null)
        {
            _flag = flag;
        }

        // The tags are only known once the first snapshot lands, so their records are read then and not before.
        if (first)
        {
            await LoadRecordsAsync(snapshot);
        }

        // The bell takes the card down if the host gets there before the timer does.
        if (snapshot.Phase is not (SessionPhase.Intro or SessionPhase.Setup))
        {
            _tape = false;
        }

        if (_lastFloor != snapshot.Speaking)
        {
            var had = _lastFloor;
            _lastFloor = snapshot.Speaking;
            if (snapshot.Speaking is not null && had is not null && _table)
            {
                await BuzzAsync();
            }
        }

        if (await VoicedAsync() is { } heard)
        {
            _floor.Tick(snapshot.Speaking, _hostSpeaking, heard.Voiced);
            _loud.Tick(snapshot.Speaking, _hostSpeaking, heard.Loud);
        }
    });

    /// <summary>The fallacy the host has just called, when this snapshot carries one the last did not.</summary>
    public static LiveFlagDto? NewFlag(DebateSnapshotDto? before, DebateSnapshotDto now) =>
        (now.Flags?.Count ?? 0) > (before?.Flags?.Count ?? 0) ? now.Flags![^1] : null;

    /// <summary>What <c>PoLive.voiced</c> answers.</summary>
    private sealed record Heard(double Voiced, double Loud);

    /// <summary>Seconds of voice the microphone has heard, and how many were loud, counted by the browser. Null when it will not say.</summary>
    private async Task<Heard?> VoicedAsync()
    {
        try
        {
            return await Js.InvokeAsync<Heard>("PoLive.voiced");
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>How hot the fight runs, 0 to 1, climbing through the last half-minute of arguing.</summary>
    public static double HeatFor(SessionPhase phase, int remainingSeconds) => phase switch
    {
        SessionPhase.Debate when remainingSeconds is > 0 and <= HeatFromSeconds =>
            (HeatFromSeconds - remainingSeconds) / (double)HeatFromSeconds,
        SessionPhase.Probe or SessionPhase.Verdict => 0.5,
        _ => 0,
    };

    /// <summary>The clock readings a riser announces: half a minute to go, and ten seconds.</summary>
    private static readonly int[] RiserMarks = [HeatFromSeconds, 10];

    /// <summary>
    /// Whether the clock has just crossed one of <see cref="RiserMarks"/>, going from <paramref name="before"/> to
    /// <paramref name="now"/> seconds left. Once per mark, only while they are arguing, and never on the zero — the
    /// bell has that. Public because it is the whole decision.
    /// </summary>
    public static bool RiserDue(SessionPhase phase, int before, int now) =>
        phase == SessionPhase.Debate && now > 0 && RiserMarks.Any(mark => before > mark && now <= mark);

    /// <summary>
    /// What each of them has done before, and how it went between them, for the scoreboard and the tale of the tape.
    /// Missing records are simply absent; the fight does not need them, and a card that could not be read is a card
    /// that is not shown.
    /// </summary>
    private async Task LoadRecordsAsync(DebateSnapshotDto snapshot)
    {
        if (!FighterId.TryParse(snapshot.Player1Name, null, out var one) || !FighterId.TryParse(snapshot.Player2Name, null, out var two))
        {
            return;
        }

        try
        {
            var first = await Api.GetFighterProfileAsync(one);
            var second = await Api.GetFighterProfileAsync(two);
            (_oneRecord, _oneStats) = (first?.Fighter, first?.Stats);
            (_twoRecord, _twoStats) = (second?.Fighter, second?.Stats);
            _series = await Api.GetHeadToHeadAsync(one, two);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            // The records are decoration on a fight, never a reason to stop one.
        }

        // Only before the arguing starts: a card over the stage once they are at it would be in the way.
        if (snapshot.Phase is SessionPhase.Intro or SessionPhase.Setup)
        {
            _tape = true;
            _tapeDown = TakeTapeDownAsync();
        }
    }

    /// <summary>The card stays up while the host introduces them, and no longer than this.</summary>
    private static readonly TimeSpan TapeFor = TimeSpan.FromSeconds(7);

    private async Task TakeTapeDownAsync()
    {
        try
        {
            await Task.Delay(TapeFor, Clock, _leaving.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await InvokeAsync(() =>
        {
            _tape = false;
            StateHasChanged();
        });
    }

    private void SkipTape() => _tape = false;

    /// <summary>
    /// Into or out of table mode. Fullscreen is asked for on this click, the only moment a browser allows it; the
    /// takeover itself is CSS, so a phone that will not go fullscreen still gets the whole page. Remembered, so it
    /// opens that way next time — without fullscreen, which only a click can ask for.
    /// </summary>
    private async Task TableAsync(bool on)
    {
        _table = on;
        try
        {
            await Storage.SetItemAsStringAsync(TableKey, on ? "on" : "off");
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
        }
    }

    /// <summary>Two short pulses: the floor has changed hands.</summary>
    private static readonly int[] Buzz = [40, 60, 40];

    /// <summary>A phone lying flat buzzes on the table when the floor changes hands. Nowhere else has a motor.</summary>
    private async Task BuzzAsync()
    {
        try
        {
            await Js.InvokeVoidAsync("navigator.vibrate", Buzz);
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
        }
    }

    public void OnEnded(string matchId) => Dispatch(async () =>
    {
        _listening = false;
        await Audio.StopAsync();
        _guard?.Allow();
        Nav.NavigateTo($"verdict/{matchId}");
    });

    public void OnProblem(string message) => Dispatch(() =>
    {
        _problem = message;
        return Task.CompletedTask;
    });

    public void OnConnectionLost(string? reason) => Dispatch(() =>
    {
        _reconnecting = true;
        return Task.CompletedTask;
    });

    public void OnConnectionAbandoned(string reason) => Dispatch(async () =>
    {
        _reconnecting = false;
        _listening = false;
        _fatal = reason;
        await Audio.StopAsync();
    });

    private async Task StopAsync()
    {
        if (_ending || _connection is null)
        {
            return;
        }

        _ending = true;
        try
        {
            await _connection.EndFightAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _problem = $"The fight could not be stopped cleanly ({ex.Message}).";
            _ending = false;
        }
    }

    /// <summary>Runs a handler on the renderer and redraws. Everything the fight sends arrives off it.</summary>
    private void Dispatch(Func<Task> work) => _ = InvokeAsync(async () =>
    {
        // A reconnected fight is a connected fight, whatever else the update was about.
        _reconnecting = false;
        try
        {
            await work();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _problem = ex.Message;
        }

        StateHasChanged();
    });

    public async ValueTask DisposeAsync()
    {
        await _leaving.CancelAsync();
        _tapeDown = null;
        _leaving.Dispose();
        await Audio.StopAsync(CancellationToken.None);
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
    }
}
