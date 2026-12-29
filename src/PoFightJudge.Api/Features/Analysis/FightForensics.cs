using PoFightJudge.Shared.Models;

namespace PoFightJudge.Api.Features.Analysis;

/// <summary>
/// Deterministic per-fight forensics: Gottman's Four Horsemen + Repair, "Did You Even Listen?" echo/pivot
/// fidelity, and Escalation Forensics ("Who Lit the Match?"). Zero extra AI calls — computed from transcripts,
/// turns, metrics, and assessments so both live reports and older stored reports get them consistently.
/// </summary>
public static class FightForensics
{
    private static readonly HashSet<string> HeatedEmotions = new(StringComparer.OrdinalIgnoreCase)
    {
        "angry", "frustrated", "furious", "hostile", "hateful",
    };

    private static readonly HashSet<string> CoolEmotions = new(StringComparer.OrdinalIgnoreCase)
    {
        "calm", "amused", "humble", "apologetic",
    };

    private static readonly string[] AcknowledgmentOpeners =
    [
        "yes", "no", "true", "fair", "right", "wait", "actually", "sure", "okay", "ok",
        "but", "well", "exactly", "disagree", "agree", "hear", "point", "said",
    ];

    /// <summary>Computes full per-fight forensics from a completed report, its turns, and optionally the timed transcript.</summary>
    public static FightForensicsDto Compute(
        AnalysisReportDto report,
        IReadOnlyList<TurnDto> turns,
        MappedTranscript? transcript = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(turns);

        var p1Text = SpeakerText(Speaker.Player1, turns, transcript);
        var p2Text = SpeakerText(Speaker.Player2, turns, transcript);

        var p1Gottman = ComputeGottman(p1Text, report.Player1.Metrics, report.Player1.Assessment);
        var p2Gottman = ComputeGottman(p2Text, report.Player2.Metrics, report.Player2.Assessment);

        var (p1Listen, p2Listen) = ComputeListening(turns, transcript);
        var escalation = ComputeEscalation(report, turns, p1Gottman, p2Gottman);

        return new FightForensicsDto(p1Gottman, p2Gottman, p1Listen, p2Listen, escalation);
    }

    /// <summary>
    /// Computes Gottman's Four Horsemen (0–100, lower is better) + Repair Attempts + HealthScore (0–100, higher is
    /// better) from spoken text plus optional fight metrics &amp; judge assessment.
    /// </summary>
    public static GottmanScoreDto ComputeGottman(
        string text,
        PlayerMetricsDto? metrics = null,
        PlayerAssessmentDto? assessment = null)
    {
        var tokens = Lexicon.Tokenize(text);
        var words = Math.Max(tokens.Count, metrics?.Words ?? 0);
        if (words == 0 && assessment is null)
        {
            return GottmanScoreDto.Empty;
        }

        var lower = text.ToLowerInvariant().Replace('’', '\'');
        var denom = Math.Max(1, words);

        var blameHits = CountPhrases(lower, Lexicon.Blame);
        var absolutes = metrics?.Absolutes ?? tokens.Count(Lexicon.Absolutes.Contains);
        var nameCalling = tokens.Count(Lexicon.NameCalling.Contains);
        var contemptPhrases = CountPhrases(lower, Lexicon.ContemptMarkers);
        var profanity = metrics?.Profanity ?? tokens.Count(Lexicon.Profanity.Contains);
        var defensivePhrases = CountPhrases(lower, Lexicon.DefensivenessMarkers);
        var hedges = metrics?.Hedges ?? CountPhrases(lower, Lexicon.Hedges);
        var stonewallPhrases = CountPhrases(lower, Lexicon.StonewallingMarkers);
        var apologies = CountPhrases(lower, Lexicon.Apologies);
        var repairs = CountPhrases(lower, Lexicon.RepairMarkers);

        // Rates per 100 words, scaled cleanly into 0..100, blended with judge assessment when present.
        var blameRate = 100.0 * blameHits / denom;
        var absRate = 100.0 * absolutes / denom;
        var criticismRaw = (blameRate * 14.0) + (absRate * 6.0) + ((metrics?.SecondPersonRatio ?? 0) * 80.0);
        if (assessment is not null)
        {
            criticismRaw = (criticismRaw * 0.65) + (assessment.Aggression * 3.5);
        }

        var nameRate = 100.0 * nameCalling / denom;
        var contemptRate = 100.0 * contemptPhrases / denom;
        var profanityRate = 100.0 * profanity / denom;
        var contemptRaw = (nameRate * 22.0) + (contemptRate * 20.0) + (profanityRate * 12.0);
        if (assessment is not null)
        {
            contemptRaw = (contemptRaw * 0.7) + ((10 - assessment.Politeness) * 3.0);
        }

        var defRate = 100.0 * defensivePhrases / denom;
        var hedgeRate = 100.0 * hedges / denom;
        var defensivenessRaw = (defRate * 22.0) + (hedgeRate * 5.0);
        if (assessment is not null)
        {
            var defensiveFallacies = assessment.Fallacies.Count(f =>
                f.Name.Contains("tu quoque", StringComparison.OrdinalIgnoreCase)
                || f.Name.Contains("whatabout", StringComparison.OrdinalIgnoreCase)
                || f.Name.Contains("deflect", StringComparison.OrdinalIgnoreCase)
                || f.Name.Contains("straw", StringComparison.OrdinalIgnoreCase)
                || f.Name.Contains("red herring", StringComparison.OrdinalIgnoreCase));
            defensivenessRaw += defensiveFallacies * 14.0;
        }

        var stoneRate = 100.0 * stonewallPhrases / denom;
        var stonewallingRaw = stoneRate * 24.0;
        if (assessment is not null)
        {
            stonewallingRaw = (stonewallingRaw * 0.6) + ((10 - assessment.Listening) * 4.0);
        }

        var repairAttempts = apologies + repairs;
        if (assessment is { Emotions.Amused: >= 15 })
        {
            repairAttempts++;
        }

        var criticism = ClampScore(criticismRaw);
        var contempt = ClampScore(contemptRaw);
        var defensiveness = ClampScore(defensivenessRaw);
        var stonewalling = ClampScore(stonewallingRaw);

        // Weighted health index: Contempt is Gottman's strongest negative predictor, repairs lift health back up.
        var penalty = (criticism * 0.25) + (contempt * 0.35) + (defensiveness * 0.20) + (stonewalling * 0.20);
        var repairLift = Math.Min(20.0, repairAttempts * 4.0);
        var health = ClampScore(100.0 - penalty + repairLift);

        return new GottmanScoreDto(criticism, contempt, defensiveness, stonewalling, repairAttempts, health);
    }

    /// <summary>
    /// Measures "Did you even listen?" across alternating turns: for each turn where a fighter follows their opponent,
    /// checks how many content words (or explicit rebuttal/acknowledgment openers) connect back to what the opponent
    /// just said, versus ignoring it and pivoting to a fresh script.
    /// </summary>
    public static (ListeningScoreDto Player1, ListeningScoreDto Player2) ComputeListening(
        IReadOnlyList<TurnDto> turns,
        MappedTranscript? transcript = null)
    {
        var exchanges = BuildExchanges(turns, transcript);
        if (exchanges.Count < 2)
        {
            return (ListeningScoreDto.Empty, ListeningScoreDto.Empty);
        }

        return (EvaluateSpeaker(Speaker.Player1, exchanges), EvaluateSpeaker(Speaker.Player2, exchanges));
    }

    /// <summary>Aggregates multiple per-match listening scores into one career listening profile.</summary>
    public static ListeningScoreDto CombineListening(IEnumerable<ListeningScoreDto> scores)
    {
        var valid = scores.Where(s => s.EvaluatedTurns > 0).ToList();
        if (valid.Count == 0)
        {
            return ListeningScoreDto.Empty;
        }

        var totalTurns = valid.Sum(s => s.EvaluatedTurns);
        var weightedFidelity = valid.Sum(s => (double)s.RebuttalFidelityPercent * s.EvaluatedTurns) / totalTurns;
        return new ListeningScoreDto(
            RebuttalFidelityPercent: ClampScore(weightedFidelity),
            DirectResponses: valid.Sum(s => s.DirectResponses),
            PivotCount: valid.Sum(s => s.PivotCount),
            EvaluatedTurns: totalTurns);
    }

    /// <summary>
    /// Pinpoints who escalated first, when the spark happened, who de-escalated best, and whether the winner won
    /// after trailing early in composure/heat.
    /// </summary>
    public static EscalationForensicsDto ComputeEscalation(
        AnalysisReportDto report,
        IReadOnlyList<TurnDto> turns,
        GottmanScoreDto p1Gottman,
        GottmanScoreDto p2Gottman)
    {
        ArgumentNullException.ThrowIfNull(report);

        var p1Sparks = HeatedPoints(Speaker.Player1, report.Player1.Assessment.EmotionTimeline);
        var p2Sparks = HeatedPoints(Speaker.Player2, report.Player2.Assessment.EmotionTimeline);
        var allSparks = p1Sparks.Concat(p2Sparks).OrderBy(s => s.AtSeconds).ThenByDescending(s => s.Intensity).ToList();

        Speaker? firstEscalator = null;
        int? sparkAt = null;
        string? sparkQuote = null;
        int? peakAt = null;

        if (allSparks.Count > 0)
        {
            var first = allSparks[0];
            firstEscalator = first.Speaker;
            sparkAt = first.AtSeconds;
            sparkQuote = QuoteNear(turns, first.Speaker, first.AtSeconds)
                ?? (first.Speaker == Speaker.Player1 ? report.Player1.Assessment.PeakMomentQuote : report.Player2.Assessment.PeakMomentQuote);

            var peak = allSparks.OrderByDescending(s => s.Intensity).ThenBy(s => s.AtSeconds).First();
            peakAt = peak.AtSeconds;
        }
        else
        {
            // Fallback when emotion timeline is sparse: compare interruptions + aggression + heat.
            var p1Heat = (report.Player1.Metrics.InterruptionsMade * 12) + (report.Player1.Assessment.Aggression * 8) + report.Player1.Assessment.Emotions.Angry + report.Player1.Assessment.Emotions.Frustrated;
            var p2Heat = (report.Player2.Metrics.InterruptionsMade * 12) + (report.Player2.Assessment.Aggression * 8) + report.Player2.Assessment.Emotions.Angry + report.Player2.Assessment.Emotions.Frustrated;
            if (Math.Max(p1Heat, p2Heat) >= 55 && Math.Abs(p1Heat - p2Heat) >= 10)
            {
                firstEscalator = p1Heat > p2Heat ? Speaker.Player1 : Speaker.Player2;
                sparkQuote = firstEscalator == Speaker.Player1
                    ? NonPlaceholder(report.Player1.Assessment.PeakMomentQuote)
                    : NonPlaceholder(report.Player2.Assessment.PeakMomentQuote);
            }
        }

        // De-escalator: higher repairs + cool emotion share + politeness, provided they genuinely brought calm.
        var p1Cool = (p1Gottman.RepairAttempts * 15) + report.Player1.Assessment.Emotions.Calm + report.Player1.Assessment.Emotions.Amused + (report.Player1.Assessment.Politeness * 4);
        var p2Cool = (p2Gottman.RepairAttempts * 15) + report.Player2.Assessment.Emotions.Calm + report.Player2.Assessment.Emotions.Amused + (report.Player2.Assessment.Politeness * 4);
        Speaker? deescalator = null;
        if (Math.Max(p1Cool, p2Cool) >= 40 && Math.Abs(p1Cool - p2Cool) >= 8)
        {
            deescalator = p1Cool > p2Cool ? Speaker.Player1 : Speaker.Player2;
        }

        // Comeback: winner had a rocky opening (heated early or trailed early composure) and recovered to take it.
        var wasComeback = false;
        if (report.Overall.Ruled)
        {
            var winner = report.Overall.Overall;
            var winnerTimeline = (winner == Speaker.Player1 ? report.Player1 : report.Player2).Assessment.EmotionTimeline;
            var loserTimeline = (winner == Speaker.Player1 ? report.Player2 : report.Player1).Assessment.EmotionTimeline;
            var winnerEarlyHeat = EarlyHeat(winnerTimeline);
            var loserEarlyHeat = EarlyHeat(loserTimeline);
            var winnerLateCool = LateCool(winnerTimeline);

            wasComeback = (firstEscalator == winner && winnerLateCool)
                || (winnerEarlyHeat > loserEarlyHeat + 15 && winnerLateCool)
                || (winner == Speaker.Player1 && report.Player1.Metrics.TalkShare < 0.42 && report.Player1.Assessment.Logic > report.Player2.Assessment.Logic)
                || (winner == Speaker.Player2 && report.Player2.Metrics.TalkShare < 0.42 && report.Player2.Assessment.Logic > report.Player1.Assessment.Logic);
        }

        return new EscalationForensicsDto(firstEscalator, sparkAt, NonPlaceholder(sparkQuote), peakAt, deescalator, wasComeback);
    }

    private static ListeningScoreDto EvaluateSpeaker(Speaker speaker, List<(Speaker Speaker, string Text)> exchanges)
    {
        var evaluated = 0;
        var direct = 0;
        var pivots = 0;
        double fidelitySum = 0;

        for (var i = 1; i < exchanges.Count; i++)
        {
            var prev = exchanges[i - 1];
            var curr = exchanges[i];
            if (curr.Speaker != speaker || prev.Speaker == speaker)
            {
                continue;
            }

            var prevContent = ContentWords(prev.Text);
            var currTokens = Lexicon.Tokenize(curr.Text);
            var currContent = ContentWords(curr.Text);

            if (prevContent.Count == 0 || currTokens.Count == 0)
            {
                continue;
            }

            evaluated++;
            var shared = prevContent.Count(w => currContent.Contains(w) || StemMatches(w, currContent));
            var overlapRatio = (double)shared / Math.Min(6, prevContent.Count);

            var opensWithAck = currTokens.Take(3).Any(t => Array.IndexOf(AcknowledgmentOpeners, t) >= 0);
            var referencesOther = currTokens.Any(Lexicon.SecondPerson.Contains);

            var turnScore = Math.Min(1.0, (overlapRatio * 1.45) + (opensWithAck ? 0.22 : 0.0) + (referencesOther ? 0.12 : 0.0));
            fidelitySum += turnScore * 100.0;

            if (shared >= 1 || (opensWithAck && referencesOther))
            {
                direct++;
            }
            else
            {
                pivots++;
            }
        }

        if (evaluated == 0)
        {
            return ListeningScoreDto.Empty;
        }

        return new ListeningScoreDto(
            RebuttalFidelityPercent: ClampScore(fidelitySum / evaluated),
            DirectResponses: direct,
            PivotCount: pivots,
            EvaluatedTurns: evaluated);
    }

    private static List<(Speaker Speaker, string Text)> BuildExchanges(IReadOnlyList<TurnDto> turns, MappedTranscript? transcript)
    {
        var fromTurns = turns
            .Where(t => t.Speaker is Speaker.Player1 or Speaker.Player2 && !string.IsNullOrWhiteSpace(t.Text))
            .OrderBy(t => t.Index)
            .Select(t => (t.Speaker, t.Text))
            .ToList();

        if (fromTurns.Count >= 2)
        {
            return MergeAdjacent(fromTurns);
        }

        if (transcript is null || transcript.Words.Count == 0)
        {
            return [];
        }

        var runs = new List<(Speaker Speaker, string Text)>();
        var currentSpeaker = transcript.Words[0].Speaker;
        var bucket = new List<string>();
        foreach (var word in transcript.Words.OrderBy(w => w.Start))
        {
            if (word.Speaker != currentSpeaker)
            {
                if (bucket.Count > 0 && currentSpeaker is Speaker.Player1 or Speaker.Player2)
                {
                    runs.Add((currentSpeaker, string.Join(' ', bucket)));
                }

                currentSpeaker = word.Speaker;
                bucket.Clear();
            }

            bucket.Add(word.Text);
        }

        if (bucket.Count > 0 && currentSpeaker is Speaker.Player1 or Speaker.Player2)
        {
            runs.Add((currentSpeaker, string.Join(' ', bucket)));
        }

        return MergeAdjacent(runs);
    }

    private static List<(Speaker Speaker, string Text)> MergeAdjacent(List<(Speaker Speaker, string Text)> raw)
    {
        var merged = new List<(Speaker Speaker, string Text)>();
        foreach (var item in raw)
        {
            if (merged.Count > 0 && merged[^1].Speaker == item.Speaker)
            {
                merged[^1] = (item.Speaker, $"{merged[^1].Text} {item.Text}");
            }
            else
            {
                merged.Add(item);
            }
        }

        return merged;
    }

    private static HashSet<string> ContentWords(string text) =>
        Lexicon.Tokenize(text)
            .Where(t => t.Length >= 4 && !Lexicon.StopWords.Contains(t))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Light prefix match (e.g., "spend"/"spending", "chore"/"chores") without needing a stemmer library.</summary>
    private static bool StemMatches(string word, HashSet<string> pool)
    {
        if (word.Length < 5)
        {
            return false;
        }

        var prefix = word[..4];
        return pool.Any(other => other.Length >= 5 && other.StartsWith(prefix, StringComparison.Ordinal));
    }

    private static string SpeakerText(Speaker speaker, IReadOnlyList<TurnDto> turns, MappedTranscript? transcript)
    {
        if (transcript is not null)
        {
            var words = transcript.For(speaker).OrderBy(w => w.Start).Select(w => w.Text).ToList();
            if (words.Count > 0)
            {
                return string.Join(' ', words);
            }
        }

        return string.Join(' ', turns.Where(t => t.Speaker == speaker && !string.IsNullOrWhiteSpace(t.Text)).OrderBy(t => t.Index).Select(t => t.Text));
    }

    private static List<(Speaker Speaker, int AtSeconds, int Intensity)> HeatedPoints(Speaker speaker, IReadOnlyList<EmotionPointDto> timeline) =>
        [.. timeline
            .Where(p => HeatedEmotions.Contains(p.Dominant) && p.Intensity >= 60)
            .Select(p => (speaker, p.AtSeconds, p.Intensity))];

    private static int EarlyHeat(IReadOnlyList<EmotionPointDto> timeline)
    {
        if (timeline.Count == 0)
        {
            return 0;
        }

        var firstHalf = timeline.Take(Math.Max(1, timeline.Count / 2));
        return (int)Math.Round(firstHalf.Where(p => HeatedEmotions.Contains(p.Dominant)).Select(p => (double)p.Intensity).DefaultIfEmpty(0).Average());
    }

    private static bool LateCool(IReadOnlyList<EmotionPointDto> timeline)
    {
        if (timeline.Count < 2)
        {
            return false;
        }

        var secondHalf = timeline.Skip(timeline.Count / 2).ToList();
        return secondHalf.Any(p => CoolEmotions.Contains(p.Dominant) || p.Intensity <= 45);
    }

    private static string? QuoteNear(IReadOnlyList<TurnDto> turns, Speaker speaker, int atSeconds)
    {
        var match = turns
            .Where(t => t.Speaker == speaker && !string.IsNullOrWhiteSpace(t.Text))
            .OrderBy(t => Math.Abs(t.StartSeconds - atSeconds))
            .FirstOrDefault();

        if (match is null)
        {
            return null;
        }

        var trimmed = match.Text.Trim();
        return trimmed.Length <= 140 ? trimmed : trimmed[..140].TrimEnd() + "…";
    }

    private static string? NonPlaceholder(string? quote) =>
        string.IsNullOrWhiteSpace(quote) || string.Equals(quote.Trim(), "N/A", StringComparison.OrdinalIgnoreCase)
            ? null
            : quote.Trim();

    private static int CountPhrases(string lower, IEnumerable<string> phrases) =>
        phrases.Sum(p => Occurrences(lower, p));

    private static int Occurrences(string haystack, string needle)
    {
        if (needle.Length == 0)
        {
            return 0;
        }

        var count = 0;
        var at = 0;
        while ((at = haystack.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
        {
            var opensOnLetter = char.IsLetterOrDigit(needle[0]);
            var closesOnLetter = char.IsLetterOrDigit(needle[^1]);
            var end = at + needle.Length;

            var startsCleanly = !opensOnLetter || at == 0 || !char.IsLetterOrDigit(haystack[at - 1]);
            var endsCleanly = !closesOnLetter || end >= haystack.Length || !char.IsLetterOrDigit(haystack[end]);

            if (startsCleanly && endsCleanly)
            {
                count++;
            }

            at += needle.Length;
        }

        return count;
    }

    private static int ClampScore(double value) => (int)Math.Clamp(Math.Round(value), 0, 100);
}
