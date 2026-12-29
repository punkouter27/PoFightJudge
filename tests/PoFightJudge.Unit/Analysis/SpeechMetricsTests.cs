using PoFightJudge.Api.Features.Analysis;
using PoFightJudge.Shared.Identifiers;
using PoFightJudge.Shared.Models;

namespace PoFightJudge.Unit.Analysis;

/// <summary>
/// What can be counted rather than judged. These numbers are the half of a report that survives a failed judge
/// call, so they are computed from the transcript and the turn timeline and nothing else.
/// </summary>
/// <summary>
/// What can be counted rather than judged. These numbers are the half of a report that survives a failed judge
/// call, so they are computed from the transcript and the turn timeline and nothing else.
/// </summary>
public class SpeechMetricsTests
{
    private static readonly MatchId Match = MatchId.New();

    private static MappedTranscript Transcript(params (string Text, Speaker Speaker, double Start, double End)[] words) =>
        new([.. words.Select(w => new MappedWord(w.Text, w.Speaker, w.Start, w.End))], false, string.Empty);

    /// <summary>Lays a sentence down as one word per fifth of a second from <paramref name="start"/>.</summary>
    private static MappedWord[] Said(string sentence, Speaker speaker, double start)
    {
        var words = sentence.Split(' ');
        return [.. words.Select((w, i) => new MappedWord(w, speaker, start + (i * 0.2), start + (i * 0.2) + 0.2))];
    }

    private static TurnDto Turn(Speaker speaker, double start, double end, TurnKind kind = TurnKind.Talk) =>
        new(Match, 0, speaker, kind, string.Empty) { StartSeconds = start, EndSeconds = end };

    [Fact]
    public void Words_and_pace_are_measured_from_what_that_fighter_actually_said()
    {
        var words = Said("you never listen to a word I say", Speaker.Player1, 10)
            .Concat(Said("rubbish", Speaker.Player2, 20))
            .ToArray();
        var transcript = new MappedTranscript(words, false, string.Empty);

        var metrics = SpeechMetrics.Compute(Speaker.Player1, transcript, [Turn(Speaker.Player1, 10, 12)]);

        metrics.Words.Should().Be(8, "only their own words count");
        metrics.WordsPerMinute.Should().BeGreaterThan(0);
        metrics.LongestWord.Should().Be("listen");
        metrics.SecondPersonRatio.Should().BeGreaterThan(0, "\"you\" is the whole shape of this argument");

        // Fight forensics: Gottman Four Horsemen + Repair, "Did You Even Listen?" echo/pivot, and Escalation Forensics.
        var harsh = FightForensics.ComputeGottman("You always blame me, whatever, oh please you are so childish and lazy. It's not my fault!");
        var healthy = FightForensics.ComputeGottman("Fair point, I hear you. Sorry, my mistake — let's meet in the middle and fix this together.");
        harsh.Criticism.Should().BeGreaterThan(healthy.Criticism);
        harsh.Contempt.Should().BeGreaterThan(healthy.Contempt);
        harsh.Defensiveness.Should().BeGreaterThan(healthy.Defensiveness);
        harsh.Stonewalling.Should().BeGreaterThan(healthy.Stonewalling);
        healthy.RepairAttempts.Should().BeGreaterThan(0);
        healthy.HealthScore.Should().BeGreaterThan(harsh.HealthScore);

        var exchangeTurns = new List<TurnDto>
        {
            new(Match, 0, Speaker.Player1, TurnKind.Talk, "The thermostat bill jumped forty dollars because you cranked the heat overnight.") { StartSeconds = 5, EndSeconds = 12 },
            new(Match, 1, Speaker.Player2, TurnKind.Talk, "Wait, the thermostat only jumped because the kitchen window was left open overnight.") { StartSeconds = 13, EndSeconds = 20 },
            new(Match, 2, Speaker.Player1, TurnKind.Talk, "Anyway my bowling league starts Thursday and parking downtown is terrible.") { StartSeconds = 21, EndSeconds = 28 },
        };
        var (p1Listen, p2Listen) = FightForensics.ComputeListening(exchangeTurns);
        p2Listen.DirectResponses.Should().Be(1, "Player 2 engaged directly with thermostat/overnight");
        p2Listen.RebuttalFidelityPercent.Should().BeGreaterThan(p1Listen.RebuttalFidelityPercent);
        p1Listen.PivotCount.Should().Be(1, "Player 1 ignored the window point and pivoted to bowling");

        var p1Assess = new PlayerAssessmentDto(
            "B2", "clear", 0, [], 7, 7, 8, [], 7, 7, 8, 80, [],
            new EmotionProfileDto(20, 30, 30, 20, 0, 0),
            [new EmotionPointDto(15, "angry", 80), new EmotionPointDto(60, "calm", 30)],
            "I never said that!", ["intense"], "fast", "high", "varied",
            8, 4, 8, 5, "Best line", "Worst line", ["Slow down"]);
        var p2Assess = new PlayerAssessmentDto(
            "B2", "calm", 0, [], 7, 8, 7, [], 6, 7, 7, 75, [],
            new EmotionProfileDto(70, 20, 5, 0, 0, 5),
            [new EmotionPointDto(20, "calm", 25), new EmotionPointDto(65, "calm", 20)],
            "Let's breathe.", ["calm"], "steady", "even", "varied",
            7, 9, 2, 8, "Calm best", "Calm worst", ["Stay sharp"]);
        var report = new AnalysisReportDto(
            Match,
            "the thermostat",
            new PlayerReportDto("AL", metrics, p1Assess),
            new PlayerReportDto("SM", metrics, p2Assess),
            new OverallVerdictDto(Speaker.Player1, Speaker.Player1, Speaker.Player1, ["stronger"], "AL won."),
            null, false, string.Empty, 2.0, DateTimeOffset.UnixEpoch);

        var forensics = FightForensics.Compute(report, exchangeTurns);
        forensics.Escalation.FirstEscalator.Should().Be(Speaker.Player1);
        forensics.Escalation.SparkAtSeconds.Should().Be(15);
        forensics.Escalation.Deescalator.Should().Be(Speaker.Player2);
        forensics.Escalation.WasComeback.Should().BeTrue("Player 1 escalated early then cooled down and won");
    }
}
