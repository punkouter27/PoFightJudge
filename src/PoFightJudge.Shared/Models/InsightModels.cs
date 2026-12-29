using PoFightJudge.Shared.Identifiers;

namespace PoFightJudge.Shared.Models;

/// <summary>
/// Relationship-health lens on how somebody argued, mapped onto Gottman's Four Horsemen (Criticism, Contempt,
/// Defensiveness, Stonewalling) plus Repair Attempts. Every horseman runs 0–100 (lower is healthier); RepairAttempts
/// is a raw count of de-escalating moves; HealthScore runs 0–100 (higher is healthier).
/// </summary>
public sealed record GottmanScoreDto(
    int Criticism,
    int Contempt,
    int Defensiveness,
    int Stonewalling,
    int RepairAttempts,
    int HealthScore)
{
    public static GottmanScoreDto Empty { get; } = new(0, 0, 0, 0, 0, 100);
}

/// <summary>
/// "Did you even listen?" — lexical overlap between what the opponent just said and how this fighter answered.
/// High fidelity means they engaged with the other side's actual words; pivots are turns that ignored them.
/// </summary>
public sealed record ListeningScoreDto(
    int RebuttalFidelityPercent,
    int DirectResponses,
    int PivotCount,
    int EvaluatedTurns)
{
    public static ListeningScoreDto Empty { get; } = new(0, 0, 0, 0);

    public bool HasData => EvaluatedTurns > 0;
}

/// <summary>
/// Escalation forensics for a single fight: who turned the heat up first, when it happened, who tried to cool it
/// down, and whether the winner came from behind.
/// </summary>
public sealed record EscalationForensicsDto(
    Speaker? FirstEscalator,
    int? SparkAtSeconds,
    string? SparkQuote,
    int? PeakHeatSeconds,
    Speaker? Deescalator,
    bool WasComeback)
{
    public static EscalationForensicsDto Calm { get; } = new(null, null, null, null, null, false);
}

/// <summary>
/// Deterministic per-fight forensics attached to an <see cref="AnalysisReportDto"/>: Gottman scorecard, listening
/// fidelity, and escalation forensics. Computed without an extra AI call, and lazily derived on read for older reports.
/// </summary>
public sealed record FightForensicsDto(
    GottmanScoreDto Player1Gottman,
    GottmanScoreDto Player2Gottman,
    ListeningScoreDto Player1Listening,
    ListeningScoreDto Player2Listening,
    EscalationForensicsDto Escalation);

/// <summary>One axis of a fighter's five-dimension fighting-style signature (0–100).</summary>
public sealed record ArchetypeAxisDto(string Label, int Score, string Hint);

/// <summary>
/// Evolving rhetorical archetype derived from a fighter's career words, metrics, and results.
/// </summary>
public sealed record ArchetypeDto(
    string Title,
    string Icon,
    string Tagline,
    IReadOnlyList<ArchetypeAxisDto> Axes,
    bool IsEarly)
{
    public static ArchetypeDto None { get; } = new(
        "Unproven",
        "mic_none",
        "Argue a fight or two so your fighting style can take shape.",
        [],
        IsEarly: true);
}

/// <summary>One notably false claim from a fighter's career, kept for the Hall of Infamous Claims.</summary>
public sealed record InfamousClaimDto(
    string Claim,
    string Note,
    string Topic,
    DateTimeOffset At,
    string? SourceUrl = null);

/// <summary>
/// Career fact-check calibration across every judged fight with claims: batting average, confidence when wrong, and
/// the most memorable false claims.
/// </summary>
public sealed record FactCheckCareerDto(
    int TotalClaims,
    int TrueCount,
    int FalseCount,
    int UnverifiableCount,
    double TruthAccuracyPercent,
    double AverageConfidenceOnTrue,
    double AverageConfidenceOnFalse,
    int ConfidentlyWrongIndex,
    IReadOnlyList<InfamousClaimDto> InfamousClaims)
{
    public static FactCheckCareerDto Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, []);

    public bool HasData => TotalClaims > 0;
}

/// <summary>Career escalation patterns across analyzed fights: who starts fires, who cools rooms, and comebacks.</summary>
public sealed record EscalationCareerDto(
    int AnalyzedFights,
    int FirstToEscalateCount,
    double FirstToEscalatePercent,
    int DeescalatorCount,
    double DeescalatorPercent,
    int ComebackWins,
    double ComebackRatePercent)
{
    public static EscalationCareerDto Empty { get; } = new(0, 0, 0, 0, 0, 0, 0);

    public bool HasData => AnalyzedFights > 0;
}

/// <summary>Win/loss and average-score split for one bucket (topic category, stance, or host persona).</summary>
public sealed record SplitRowDto(
    string Label,
    int Matches,
    int Wins,
    int Losses,
    int Draws,
    double WinRate,
    double AverageScore);

/// <summary>Career win-rate and score splits by topic category, stance (For/Against), and host persona.</summary>
public sealed record SplitsCareerDto(
    IReadOnlyList<SplitRowDto> ByTopic,
    IReadOnlyList<SplitRowDto> ByStance,
    IReadOnlyList<SplitRowDto> ByHost)
{
    public static SplitsCareerDto Empty { get; } = new([], [], []);

    public bool HasData => ByTopic.Count > 0 || ByStance.Count > 0 || ByHost.Count > 0;
}

/// <summary>One measurable habit that shifts noticeably between a fighter's wins and their losses.</summary>
public sealed record FighterTellDto(
    string Metric,
    string InWins,
    string InLosses,
    string Summary,
    bool WarningInLoss);

/// <summary>Winning vs. losing behavioral fingerprint across a fighter's career.</summary>
public sealed record TellDetectorDto(
    int WinsAnalyzed,
    int LossesAnalyzed,
    IReadOnlyList<FighterTellDto> Tells)
{
    public static TellDetectorDto Empty { get; } = new(0, 0, []);

    public bool HasData => Tells.Count > 0;
}

/// <summary>
/// All computed career analytics for one fighter: archetype, Gottman health, listening fidelity, fact-check
/// calibration, escalation forensics, topic/stance/host splits, and winning-vs-losing tells.
/// </summary>
public sealed record FighterInsightsDto(
    ArchetypeDto Archetype,
    GottmanScoreDto Gottman,
    ListeningScoreDto Listening,
    FactCheckCareerDto FactChecks,
    EscalationCareerDto Escalation,
    SplitsCareerDto Splits,
    TellDetectorDto Tells)
{
    public static FighterInsightsDto Empty { get; } = new(
        ArchetypeDto.None,
        GottmanScoreDto.Empty,
        ListeningScoreDto.Empty,
        FactCheckCareerDto.Empty,
        EscalationCareerDto.Empty,
        SplitsCareerDto.Empty,
        TellDetectorDto.Empty);
}

/// <summary>One compact Tale-of-the-Tape comparison row carried on a shared Fight-Night Poster.</summary>
public sealed record PosterStatDto(string Label, int Side1, int Side2);
