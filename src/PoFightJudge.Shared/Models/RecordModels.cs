using System.Text.Json.Serialization;
using PoFightJudge.Shared.Identifiers;

namespace PoFightJudge.Shared.Models;

/// <summary>What is occupying a side of a match.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SideKind>))]
public enum SideKind
{
    /// <summary>An authored AI persona from the Profiles cast.</summary>
    Persona,

    /// <summary>A real person speaking into the microphone, identified by their fighter tag.</summary>
    Human,
}

/// <summary>
/// One side of a match: who it is, what to call them, and which kind they are. Both engines use this, because a
/// person keeps one identity whether they argue a persona or another person — their tag is the same either way.
/// </summary>
public sealed record MatchSide(string Id, string DisplayName, SideKind Kind)
{
    public bool IsHuman => Kind == SideKind.Human;

    /// <summary>An authored persona, named by its initials.</summary>
    public static MatchSide Persona(string initials, string? displayName = null) =>
        new(initials, string.IsNullOrWhiteSpace(displayName) ? initials : displayName, SideKind.Persona);

    /// <summary>A live person, named by their fighter tag. The tag is the identity; the display name is theirs to change.</summary>
    public static MatchSide Human(string tag, string? displayName = null) =>
        new(tag, string.IsNullOrWhiteSpace(displayName) ? tag : displayName, SideKind.Human);
}

/// <summary>
/// One match, either mode. The two engines meet here: a WATCH match pairs two personas, or a persona and a live
/// person; a FIGHT pairs two live people. Owner, topic, timing, outcome and whether the AI was faked are shared, so
/// history and deletion are one query and one cascade rather than two of each.
/// </summary>
public sealed record MatchDto(
    MatchId Id,
    string UserId,
    MatchMode Mode,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    string Topic,
    MatchSide Side1,
    MatchSide Side2,
    SessionPhase Phase,
    SessionStatus Status,
    string Winner,
    string? Verdict,
    bool IsFake)
{
    /// <summary>Host persona for a fight; empty for a watch.</summary>
    public string Persona { get; init; } = string.Empty;

    /// <summary>Name of the recorded audio for a fight; a watch stores audio per round instead.</summary>
    public string? AudioBlobName { get; init; }

    /// <summary>
    /// The token this ruling is readable under without signing in, or null when it is not shared. Sharing is always
    /// asked for and can always be taken back; nothing is shared by being played.
    /// </summary>
    public string? ShareToken { get; init; }

    /// <summary>Whether side one was for the topic or against it (side two is the opposite); null when no sides were chosen.</summary>
    public Stance? Side1Stance { get; init; }

    /// <summary>True when the judge called neither side.</summary>
    public bool IsDraw => string.IsNullOrEmpty(Winner);

    /// <summary>Every side a real person argued, so their record and style profile can be updated from this match.</summary>
    public IEnumerable<MatchSide> HumanSides => new[] { Side1, Side2 }.Where(s => s.IsHuman);
}

/// <summary>
/// One turn of a match. A WATCH line is <see cref="TurnKind.Round"/> and carries a mood; a live fight's turns carry
/// timings from the recording. <paramref name="Index"/> is the play order.
/// </summary>
public sealed record TurnDto(MatchId MatchId, int Index, Speaker Speaker, TurnKind Kind, string Text)
{
    public double StartSeconds { get; init; }

    public double? EndSeconds { get; init; }

    /// <summary>Register of a WATCH line; empty for a live turn.</summary>
    public string Mood { get; init; } = string.Empty;

    public string? AudioBlobName { get; init; }

    /// <summary>Wire format of the stored audio: <c>pcm</c> or <c>mp3</c>.</summary>
    public string AudioFormat { get; init; } = "pcm";
}

/// <summary>The post-fight analysis, or its progress. The report itself is JSON so the pipeline can grow without a storage migration.</summary>
public sealed record AnalysisRecordDto(MatchId MatchId, AnalysisStatus Status, string? ReportJson, string? Error, DateTimeOffset UpdatedAt)
{
    /// <summary>How many times a reading of this fight has started. A fresh request to read it starts the count again.</summary>
    public int Attempts { get; init; }
}

/// <summary>
/// One persona's record of one WATCH match. Written per side, so a profile's whole record is a single-partition read
/// and re-judging a match overwrites rather than double-counting.
/// </summary>
public sealed record WatchResultDto(
    string Initials,
    MatchId MatchId,
    DateTimeOffset At,
    string Topic,
    string Opponent,
    bool Won,
    bool Draw,
    int Score,
    AdvancedStatsDto Stats);

/// <summary>
/// How a person argued in one debate, kept alongside their result so the style profile never has to re-read a
/// report. Everything here is derived from what they actually said; nothing they type goes in it.
/// </summary>
public sealed record StyleSnapshot(
    string Tone,
    IReadOnlyList<string> Phrases,
    IReadOnlyList<string> Fallacies,
    string Opener,
    string Cefr,
    IReadOnlyList<string> Emotions,
    string BestQuote,
    IReadOnlyList<string> Tips)
{
    public static StyleSnapshot Empty { get; } = new(string.Empty, [], [], string.Empty, string.Empty, [], string.Empty, []);
}

/// <summary>
/// One person's record of one debate they spoke in, either mode, with the style snapshot their profile is built
/// from. A person accumulates these from every match they argued in, whether the opponent was a persona or another
/// person — which is what makes the profile theirs rather than the mode's.
/// </summary>
public sealed record FighterResultDto(
    string Tag,

    /// <summary>
    /// Whose debate this was. A tag is a person and the roster is shared, but what was argued about, who said the
    /// best line and how it was scored belong to the account that ran the fight — so a record is read back per
    /// account rather than pooled across everybody who has ever used the same three letters.
    /// </summary>
    string UserId,

    MatchId MatchId,
    MatchMode Mode,
    DateTimeOffset At,
    string Topic,
    string Opponent,
    bool Won,
    bool Draw,
    int Score,
    StyleSnapshot Style);

/// <summary>A person who has argued at least once. The tag is the identity; only the display name can be edited.</summary>
/// <summary>
/// A real person on the roster. <paramref name="Role"/> is the seat their persona argues from in CPU and 1P —
/// 2P has no husband or wife of its own, so it is chosen at setup and the last choice stands.
/// </summary>
public sealed record FighterDto(string Tag, string DisplayName, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, ProfileRole Role = ProfileRole.Husband);

/// <summary>Head-to-head with one particular opponent: who they are, and how it has gone.</summary>
public sealed record RivalryDto(string Opponent, int Fights, int Wins, int Losses)
{
    public bool IsAhead => Wins > Losses;
}

/// <summary>
/// One person's record, computed from their result rows rather than accumulated on a counter. Re-reading a fight
/// overwrites its row, so nothing can be counted twice and a deleted fight simply stops existing.
/// </summary>
public sealed record FighterStatsDto(
    string Tag,
    string DisplayName,
    int Fights,
    int Wins,
    int Losses,
    int Draws,
    int Watches,
    double AverageScore,
    int BestScore,
    DateTimeOffset? LastFoughtAt,

    /// <summary>Length of the current run: positive on a winning streak, negative on a losing one.</summary>
    int Streak,

    /// <summary>How alike their scores are, 0 to 1. One is somebody who argues the same way every time.</summary>
    double Consistency,

    /// <summary>Their last few scores, oldest first, for a line that shows where they are heading.</summary>
    IReadOnlyList<int> Form,

    IReadOnlyList<string> Badges,
    RivalryDto? TopRival)
{
    /// <summary>Elo, replayed from this account's fights on read. Set by the endpoint, which has everybody's rows.</summary>
    public int Rating { get; init; }

    public double WinRate => Fights == 0 ? 0 : (double)Wins / Fights;

    public static FighterStatsDto Empty(string tag, string displayName) =>
        new(tag, displayName, 0, 0, 0, 0, 0, 0, 0, null, 0, 0, [], [], null);
}

/// <summary>
/// How somebody argues, gathered from every debate they have spoken in. Empty until they have argued; thin, and
/// honest about being thin, until they have argued a few times.
/// </summary>
public sealed record StyleProfileDto(
    string Tag,
    int Debates,
    string Tone,
    IReadOnlyList<string> Phrases,
    IReadOnlyList<string> Fallacies,
    string Opener,
    int OpenerRepeats,
    string Cefr,
    IReadOnlyList<string> Emotions,
    string BestQuote,
    IReadOnlyList<string> Tips,

    /// <summary>One line for the host to read before the fight starts. Short enough to sit in a prompt.</summary>
    string Digest)
{
    /// <summary>True while there is too little here to call it a pattern.</summary>
    public bool IsEarly => Debates < 3;

    public static StyleProfileDto Empty(string tag) =>
        new(tag, 0, string.Empty, [], [], string.Empty, 0, string.Empty, [], string.Empty, [], "First fight.");
}

/// <summary>Everything one fighter's page shows: who they are, their record, and how they argue.</summary>
/// <summary>
/// What one person's whole speaking history adds up to, counted rather than read. The style profile is a model's
/// opinion of how somebody argues; this is arithmetic on the words themselves, so it cannot flatter anybody.
/// </summary>
/// <remarks>
/// Everything here is computed from stored text, which carries no word timings — so pace, pauses, interruptions and
/// share of the room stay per-debate, where the timed transcript still exists. Rates are per hundred words so a
/// regular's twentieth fight is comparable with somebody's first.
/// </remarks>
public sealed record CareerWordsDto(
    int Debates,
    int Words,

    /// <summary>Flesch-Kincaid over everything they have said: roughly the school year needed to follow them.</summary>
    double ReadingGrade,

    /// <summary>Swearing as a percentage of every word spoken.</summary>
    double OffensivePercent,

    double BlamePer100,
    double ApologyPer100,
    double NameCallingPer100,

    /// <summary>Numbers, money, days and times: how often they argue with specifics instead of generalities.</summary>
    double ReceiptsPer100,

    double IntensifierPer100,

    /// <summary>
    /// How the time-marked language splits. Shares of the markers found, not of every word — most words point at no
    /// particular time, and counting those would flatten all three towards nothing.
    /// </summary>
    double PastShare,
    double PresentShare,
    double FutureShare,

    /// <summary>Phrases they have used in more than one debate. A phrase repeated inside a single argument is a mood.</summary>
    IReadOnlyList<string> Catchphrases,

    /// <summary>Distinct words they have ever used, and how many of those were first said in their latest debate.</summary>
    int VocabularySize,
    int NewWordsLatest,

    /// <summary>Reading grade per debate, oldest first, for a sparkline.</summary>
    IReadOnlyList<double> GradeTrend,

    /// <summary>Questions with an edge on them, against questions that wanted an answer.</summary>
    int Challenges,
    int GenuineQuestions)
{
    public static CareerWordsDto Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, [], 0, 0, [], 0, 0);

    /// <summary>Nothing said yet, so nothing to show. Keeps the profile from rendering a wall of zeroes.</summary>
    public bool IsEmpty => Words == 0;
}

public sealed record FighterProfileDto(FighterDto Fighter, FighterStatsDto Stats, StyleProfileDto Style, IReadOnlyList<FighterResultDto> Results, CareerWordsDto Words)
{
    /// <summary>Deep career analytics computed on read: archetype, Gottman health, listening, fact-checks, escalation, splits, and tells.</summary>
    public FighterInsightsDto? Insights { get; init; }

    /// <summary>True when this profile represents an authored cast persona rather than a human fighter tag.</summary>
    public bool IsCast { get; init; }

    /// <summary>True when a portrait is stored under <c>GET /api/profiles/{tag}/face</c>.</summary>
    public bool HasFace { get; init; }
}

/// <summary>One row of the leaderboard: a person, or a member of the cast.</summary>
public sealed record LeaderboardRowDto(string Id, string DisplayName, int Matches, int Wins, double WinRate, double AverageScore)
{
    /// <summary>Elo, replayed from the same rows the board is counted from. The board is ranked on it.</summary>
    public int Rating { get; init; }

    /// <summary>True for a person who argued at the microphone (their tag); false for a persona from the cast.</summary>
    public bool IsPerson { get; init; }

    /// <summary>True when a portrait image exists for this cast persona.</summary>
    public bool HasFace { get; init; }
}

/// <summary>What a fighter may change about themselves: the name, never the tag.</summary>
public sealed record RenameFighterRequest(string? DisplayName);

/// <summary>
/// A ruling as somebody who was not in it sees it. Deliberately thin: the topic, who argued, who took it and what was
/// said about why. No audio, no clips, no metrics and no account — a link that is passed around should carry the
/// result of the argument, not a dossier on the two people who had it.
/// </summary>
public sealed record SharedMatchDto(
    MatchMode Mode,
    DateTimeOffset StartedAt,
    string Topic,
    string Side1Name,
    string Side2Name,
    string Winner,
    string? Verdict,
    bool IsFake,
    IReadOnlyList<string> Reasons)
{
    public bool IsDraw => string.IsNullOrEmpty(Winner);

    public int? Side1Score { get; init; }

    public int? Side2Score { get; init; }

    public double? Side1TalkShare { get; init; }

    public double? Side2TalkShare { get; init; }

    public Stance? Side1Stance { get; init; }

    public string? BestQuote { get; init; }

    public string? BestQuoteSpeaker { get; init; }

    public string? TopFallacy { get; init; }

    public string? TopFallacyQuote { get; init; }

    public IReadOnlyList<PosterStatDto>? TaleOfTheTape { get; init; }
}

/// <summary>What sharing a ruling gives back: the token, and the path it is readable at.</summary>
public sealed record ShareResponse(string Token, string Path);

/// <summary>One time the two of them argued, with both scores side by side.</summary>
public sealed record MeetingDto(
    MatchId MatchId,
    MatchMode Mode,
    DateTimeOffset At,
    string Topic,
    string Winner,
    int Score,
    int OpponentScore)
{
    public bool IsDraw => string.IsNullOrEmpty(Winner);
}

/// <summary>
/// Two people, every time they have argued. Computed from the same result rows a record is, so it can never disagree
/// with either of their pages: a fight deleted from one side is gone from here in the same read.
/// </summary>
public sealed record HeadToHeadDto(
    string Tag,
    string DisplayName,
    string OpponentTag,
    string OpponentDisplayName,
    int Meetings,
    int Wins,
    int Losses,
    int Draws,
    double AverageScore,
    double OpponentAverageScore,
    IReadOnlyList<MeetingDto> Recent)
{
    /// <summary>True when the first of the two is ahead on the series. A tie on wins is not being ahead.</summary>
    public bool IsAhead => Wins > Losses;

    /// <summary>True when neither has been in a fight with the other; the page says so rather than showing zeroes.</summary>
    public bool NeverMet => Meetings == 0;
}

/// <summary>The orders a history list can be read in. Newest first is what anybody means until they say otherwise.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<MatchSort>))]
public enum MatchSort
{
    Newest,
    Oldest,
    TopicAscending,
    TopicDescending,
}

/// <summary>
/// How a history list is narrowed. Every part is optional; all of them together are an AND. The text runs over the
/// topic, both sides and the winner, because those are the four things somebody remembers about an argument.
/// </summary>
public sealed record MatchQuery(
    MatchMode? Mode = null,
    string? Text = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    int Skip = 0,
    int Take = MatchQuery.DefaultTake,
    MatchSort Sort = MatchSort.Newest)
{
    public const int DefaultTake = 15;

    /// <summary>A ceiling on what one request can ask for, so a hand-written URL cannot pull the whole table.</summary>
    public const int MaxTake = 100;

    /// <summary>The list in the order this query asks for. One place, so the table and the test stand-in cannot disagree.</summary>
    public IOrderedEnumerable<MatchDto> Order(IEnumerable<MatchDto> matches) => Sort switch
    {
        MatchSort.Oldest => matches.OrderBy(m => m.StartedAt),
        MatchSort.TopicAscending => matches.OrderBy(m => m.Topic, StringComparer.OrdinalIgnoreCase).ThenByDescending(m => m.StartedAt),
        MatchSort.TopicDescending => matches.OrderByDescending(m => m.Topic, StringComparer.OrdinalIgnoreCase).ThenByDescending(m => m.StartedAt),
        _ => matches.OrderByDescending(m => m.StartedAt),
    };

    /// <summary>The same query with its numbers forced into range: a negative skip and a take of a million are both refusals.</summary>
    public MatchQuery Sane() => this with
    {
        Skip = Math.Max(0, Skip),
        Take = Math.Clamp(Take, 1, MaxTake),
    };
}

/// <summary>One page of history, and how much there is behind it.</summary>
public sealed record MatchPageDto(IReadOnlyList<MatchDto> Matches, int Total, int Skip, int Take);
