using System.Globalization;
using PoFightJudge.Api.Features.Analysis;
using PoFightJudge.Shared.Models;

namespace PoFightJudge.Api.Features.Fighters;

/// <summary>
/// One fighter's match paired with its stored metadata, report, and turns (when available). Fed into
/// <see cref="FighterInsightsBuilder"/> so career insights are computed purely on read without extra storage tables.
/// </summary>
public sealed record FighterMatchContext(
    FighterResultDto Result,
    MatchDto? Match,
    AnalysisReportDto? Report,
    IReadOnlyList<TurnDto> Turns,
    SpokenDebate? Spoken);

/// <summary>
/// Computes all seven career analytics modules (#8 Archetype, #9 Gottman, #10 Listening, #11 Fact-Checks,
/// #12 Escalation Forensics, #13 Topic/Stance/Host Splits, and #14 Tell Detector) deterministically on read.
/// </summary>
public static class FighterInsightsBuilder
{
    private static readonly (string Category, string[] Keywords)[] TopicBuckets =
    [
        ("Money & Spending", ["money", "spend", "budget", "cost", "buy", "bought", "price", "bill", "bills", "rent", "mortgage", "amazon", "shop", "shopping", "savings", "expensive", "cheap", "credit", "card", "split", "pay", "tip", "subscription"]),
        ("Chores & Home", ["dish", "dishes", "laundry", "trash", "bin", "bins", "clean", "cleaning", "mess", "messy", "chore", "chores", "thermostat", "temperature", "kitchen", "bathroom", "bed", "vacuum", "tidy", "house", "room", "toilet", "towel", "dishwasher"]),
        ("Time & Plans", ["late", "early", "time", "schedule", "plan", "plans", "weekend", "vacation", "holiday", "trip", "flight", "airport", "traffic", "drive", "driving", "ready", "wait", "waiting", "punctual", "calendar"]),
        ("Family & In-Laws", ["mom", "dad", "mother", "father", "in-law", "in-laws", "inlaw", "parent", "parents", "sister", "brother", "family", "kids", "child", "children", "baby", "wedding", "christmas", "thanksgiving", "dog", "cat", "pet"]),
        ("Food & Dining", ["dinner", "lunch", "breakfast", "eat", "food", "restaurant", "cook", "cooking", "takeout", "delivery", "pizza", "coffee", "groceries", "grocery", "diet", "fridge", "leftovers", "hungry", "snack"]),
        ("Tech & Screen Time", ["phone", "screen", "scroll", "scrolling", "game", "gaming", "tv", "netflix", "show", "movie", "social", "tiktok", "instagram", "text", "texting", "laptop", "work", "email", "ai", "wifi"]),
        ("Habits & Lifestyle", ["sleep", "snore", "alarm", "gym", "workout", "car", "music", "volume", "light", "lights", "clothes", "shoes", "gift", "birthday", "anniversary", "date", "friend", "friends", "party", "drink"]),
    ];

    public static FighterInsightsDto Build(
        string tag,
        FighterStatsDto stats,
        StyleProfileDto style,
        CareerWordsDto words,
        IReadOnlyList<FighterMatchContext> contexts)
    {
        ArgumentNullException.ThrowIfNull(stats);
        ArgumentNullException.ThrowIfNull(style);
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(contexts);

        if (contexts.Count == 0 && words.IsEmpty)
        {
            return FighterInsightsDto.Empty;
        }

        var gottman = BuildGottman(tag, contexts);
        var listening = BuildListening(tag, contexts);
        var factChecks = BuildFactChecks(tag, contexts);
        var escalation = BuildEscalation(tag, contexts);
        var splits = BuildSplits(tag, contexts);
        var tells = BuildTells(tag, contexts);
        var archetype = BuildArchetype(tag, stats, words, gottman, listening, factChecks, contexts);

        return new FighterInsightsDto(archetype, gottman, listening, factChecks, escalation, splits, tells);
    }

    /// <summary>Deterministic topic classifier so win-rate splits work on free-text topics without an AI call.</summary>
    public static string ClassifyTopic(string? topic)
    {
        if (string.IsNullOrWhiteSpace(topic))
        {
            return "Open Topic";
        }

        var tokens = Lexicon.Tokenize(topic);
        var lower = topic.ToLowerInvariant();
        foreach (var (category, keywords) in TopicBuckets)
        {
            if (keywords.Any(k => k.Contains('-', StringComparison.Ordinal)
                    ? lower.Contains(k, StringComparison.Ordinal)
                    : tokens.Contains(k, StringComparer.OrdinalIgnoreCase)))
            {
                return category;
            }
        }

        return "General & Debates";
    }

    private static Speaker? ResolveSpeaker(string tag, FighterMatchContext ctx)
    {
        if (ctx.Match is null)
        {
            return null;
        }

        if (string.Equals(ctx.Match.Side1.Id, tag, StringComparison.OrdinalIgnoreCase))
        {
            return Speaker.Player1;
        }

        if (string.Equals(ctx.Match.Side2.Id, tag, StringComparison.OrdinalIgnoreCase))
        {
            return Speaker.Player2;
        }

        return null;
    }

    private static PlayerReportDto? MyReport(string tag, FighterMatchContext ctx) =>
        (ResolveSpeaker(tag, ctx), ctx.Report) switch
        {
            (Speaker.Player1, { } report) => report.Player1,
            (Speaker.Player2, { } report) => report.Player2,
            _ => null,
        };

    private static GottmanScoreDto BuildGottman(string tag, IReadOnlyList<FighterMatchContext> contexts)
    {
        var scores = new List<GottmanScoreDto>();
        foreach (var ctx in contexts)
        {
            var side = ResolveSpeaker(tag, ctx);
            if (ctx.Report?.Forensics is { } forensics && side is { } s)
            {
                scores.Add(s == Speaker.Player1 ? forensics.Player1Gottman : forensics.Player2Gottman);
                continue;
            }

            var myReport = MyReport(tag, ctx);
            var text = ctx.Spoken?.Said ?? string.Empty;
            if (myReport is not null || !string.IsNullOrWhiteSpace(text))
            {
                scores.Add(FightForensics.ComputeGottman(text, myReport?.Metrics, myReport?.Assessment));
            }
        }

        if (scores.Count == 0)
        {
            return GottmanScoreDto.Empty;
        }

        return new GottmanScoreDto(
            Criticism: (int)Math.Round(scores.Average(s => (double)s.Criticism)),
            Contempt: (int)Math.Round(scores.Average(s => (double)s.Contempt)),
            Defensiveness: (int)Math.Round(scores.Average(s => (double)s.Defensiveness)),
            Stonewalling: (int)Math.Round(scores.Average(s => (double)s.Stonewalling)),
            RepairAttempts: scores.Sum(s => s.RepairAttempts),
            HealthScore: (int)Math.Round(scores.Average(s => (double)s.HealthScore)));
    }

    private static ListeningScoreDto BuildListening(string tag, IReadOnlyList<FighterMatchContext> contexts)
    {
        var scores = new List<ListeningScoreDto>();
        foreach (var ctx in contexts)
        {
            var side = ResolveSpeaker(tag, ctx);
            if (side is not { } s)
            {
                continue;
            }

            if (ctx.Report?.Forensics is { } forensics)
            {
                scores.Add(s == Speaker.Player1 ? forensics.Player1Listening : forensics.Player2Listening);
            }
            else if (ctx.Turns.Count >= 2)
            {
                var (p1, p2) = FightForensics.ComputeListening(ctx.Turns);
                scores.Add(s == Speaker.Player1 ? p1 : p2);
            }
        }

        return FightForensics.CombineListening(scores);
    }

    private static FactCheckCareerDto BuildFactChecks(string tag, IReadOnlyList<FighterMatchContext> contexts)
    {
        var total = 0;
        var trueCount = 0;
        var falseCount = 0;
        var unverifiable = 0;
        var confOnTrue = new List<int>();
        var confOnFalse = new List<int>();
        var infamous = new List<(int Confidence, InfamousClaimDto Claim)>();

        foreach (var ctx in contexts.OrderByDescending(c => c.Result.At))
        {
            if (MyReport(tag, ctx) is not { } mine || mine.Assessment.Claims.Count == 0)
            {
                continue;
            }

            var conf = mine.Assessment.Confidence;
            foreach (var claim in mine.Assessment.Claims)
            {
                total++;
                if (string.Equals(claim.Verdict, "True", StringComparison.OrdinalIgnoreCase))
                {
                    trueCount++;
                    confOnTrue.Add(conf);
                }
                else if (string.Equals(claim.Verdict, "False", StringComparison.OrdinalIgnoreCase))
                {
                    falseCount++;
                    confOnFalse.Add(conf);
                    infamous.Add((conf, new InfamousClaimDto(
                        claim.Claim,
                        claim.Note,
                        ctx.Result.Topic,
                        ctx.Result.At,
                        claim.Sources is { Count: > 0 } sources ? sources[0].Url : null)));
                }
                else
                {
                    unverifiable++;
                }
            }
        }

        if (total == 0)
        {
            return FactCheckCareerDto.Empty;
        }

        var decided = trueCount + falseCount;
        var accuracy = decided == 0 ? 0 : Math.Round(100.0 * trueCount / decided, 1);
        var avgTrue = confOnTrue.Count == 0 ? 0 : Math.Round(confOnTrue.Average(), 1);
        var avgFalse = confOnFalse.Count == 0 ? 0 : Math.Round(confOnFalse.Average(), 1);

        // Confidently Wrong Index: combines false rate with how confident they sounded while saying false things.
        var falseShare = (double)falseCount / total;
        var cwIndex = falseCount == 0
            ? 0
            : (int)Math.Clamp(Math.Round((avgFalse / 10.0) * 65.0 + (falseShare * 35.0)), 0, 100);

        return new FactCheckCareerDto(
            TotalClaims: total,
            TrueCount: trueCount,
            FalseCount: falseCount,
            UnverifiableCount: unverifiable,
            TruthAccuracyPercent: accuracy,
            AverageConfidenceOnTrue: avgTrue,
            AverageConfidenceOnFalse: avgFalse,
            ConfidentlyWrongIndex: cwIndex,
            InfamousClaims: [.. infamous.OrderByDescending(i => i.Confidence).ThenByDescending(i => i.Claim.At).Take(5).Select(i => i.Claim)]);
    }

    private static EscalationCareerDto BuildEscalation(string tag, IReadOnlyList<FighterMatchContext> contexts)
    {
        var analyzed = 0;
        var firstEsc = 0;
        var deesc = 0;
        var comebacks = 0;
        var wins = 0;

        foreach (var ctx in contexts)
        {
            if (ctx.Report is null || ResolveSpeaker(tag, ctx) is not { } side)
            {
                continue;
            }

            var forensics = ctx.Report.Forensics ?? FightForensics.Compute(ctx.Report, ctx.Turns);
            analyzed++;

            if (forensics.Escalation.FirstEscalator == side)
            {
                firstEsc++;
            }

            if (forensics.Escalation.Deescalator == side)
            {
                deesc++;
            }

            if (ctx.Result.Won)
            {
                wins++;
                if (forensics.Escalation.WasComeback)
                {
                    comebacks++;
                }
            }
        }

        if (analyzed == 0)
        {
            return EscalationCareerDto.Empty;
        }

        return new EscalationCareerDto(
            AnalyzedFights: analyzed,
            FirstToEscalateCount: firstEsc,
            FirstToEscalatePercent: Math.Round(100.0 * firstEsc / analyzed, 1),
            DeescalatorCount: deesc,
            DeescalatorPercent: Math.Round(100.0 * deesc / analyzed, 1),
            ComebackWins: comebacks,
            ComebackRatePercent: wins == 0 ? 0 : Math.Round(100.0 * comebacks / wins, 1));
    }

    private static SplitsCareerDto BuildSplits(string tag, IReadOnlyList<FighterMatchContext> contexts)
    {
        if (contexts.Count == 0)
        {
            return SplitsCareerDto.Empty;
        }

        var byTopic = GroupSplits(contexts, ctx => ClassifyTopic(ctx.Result.Topic));

        var byStance = GroupSplits(
            contexts.Where(ctx => StanceFor(tag, ctx) is not null),
            ctx => StanceFor(tag, ctx) == Stance.For ? "For (Defending)" : "Against (Prosecuting)");

        var byHost = GroupSplits(contexts, ctx => HostLabel(ctx));

        return new SplitsCareerDto(byTopic, byStance, byHost);
    }

    private static Stance? StanceFor(string tag, FighterMatchContext ctx)
    {
        if (ctx.Match?.Side1Stance is not { } side1Stance)
        {
            return null;
        }

        return ResolveSpeaker(tag, ctx) switch
        {
            Speaker.Player1 => side1Stance,
            Speaker.Player2 => side1Stance.Opposite(),
            _ => null,
        };
    }

    private static string HostLabel(FighterMatchContext ctx)
    {
        if (ctx.Result.Mode == MatchMode.Watch)
        {
            return "WATCH Cast";
        }

        if (ctx.Match is null || string.IsNullOrWhiteSpace(ctx.Match.Persona))
        {
            return "Recorded (No Host)";
        }

        return Enum.TryParse<HostPersonaId>(ctx.Match.Persona, ignoreCase: true, out var persona)
            ? HostPersonaCatalogue.For(persona).Name
            : ctx.Match.Persona;
    }

    private static IReadOnlyList<SplitRowDto> GroupSplits(
        IEnumerable<FighterMatchContext> items,
        Func<FighterMatchContext, string> keySelector) =>
        [
            .. items
                .GroupBy(keySelector, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var list = g.ToList();
                    var wins = list.Count(x => x.Result.Won);
                    var draws = list.Count(x => x.Result.Draw);
                    var losses = list.Count - wins - draws;
                    return new SplitRowDto(
                        Label: g.Key,
                        Matches: list.Count,
                        Wins: wins,
                        Losses: losses,
                        Draws: draws,
                        WinRate: Math.Round((double)wins / list.Count, 2),
                        AverageScore: Math.Round(list.Average(x => (double)x.Result.Score), 1));
                })
                .OrderByDescending(s => s.Matches)
                .ThenByDescending(s => s.WinRate)
                .ThenBy(s => s.Label, StringComparer.Ordinal),
        ];

    private static TellDetectorDto BuildTells(string tag, IReadOnlyList<FighterMatchContext> contexts)
    {
        var winCtx = contexts.Where(c => c.Result.Won).ToList();
        var lossCtx = contexts.Where(c => !c.Result.Won && !c.Result.Draw).ToList();

        if (winCtx.Count == 0 || lossCtx.Count == 0)
        {
            return new TellDetectorDto(winCtx.Count, lossCtx.Count, []);
        }

        var candidates = new List<(double Significance, FighterTellDto Tell)>();

        // 1. Speech metrics from analyzed fights (when both wins and losses have reports).
        var winReports = winCtx.Select(c => MyReport(tag, c)).Where(r => r is not null).Select(r => r!).ToList();
        var lossReports = lossCtx.Select(c => MyReport(tag, c)).Where(r => r is not null).Select(r => r!).ToList();

        if (winReports.Count > 0 && lossReports.Count > 0)
        {
            AddDelta(
                candidates,
                "Speaking pace",
                winReports.Average(r => r.Metrics.WordsPerMinute),
                lossReports.Average(r => r.Metrics.WordsPerMinute),
                minRelative: 0.12,
                minAbsolute: 12,
                format: v => $"{Math.Round(v)} wpm",
                describe: (w, l, pct) => l > w
                    ? $"When losing, your pace speeds up by {pct}% ({Math.Round(w)} → {Math.Round(l)} wpm)."
                    : $"When losing, your pace drops by {pct}% ({Math.Round(w)} → {Math.Round(l)} wpm).",
                warningWhenHigher: true);

            AddDelta(
                candidates,
                "Filler words",
                winReports.Average(r => r.Metrics.FillersPer100),
                lossReports.Average(r => r.Metrics.FillersPer100),
                minRelative: 0.20,
                minAbsolute: 1.0,
                format: v => $"{v:0.#} / 100",
                describe: (w, l, pct) => l > w
                    ? $"Fillers jump +{pct}% in losses ({w:0.#} → {l:0.#} per 100 words)."
                    : $"You actually use {pct}% fewer fillers in losses ({w:0.#} → {l:0.#}).",
                warningWhenHigher: true);

            AddDelta(
                candidates,
                "Absolutes (\"always/never\")",
                winReports.Average(r => (double)r.Metrics.Absolutes),
                lossReports.Average(r => (double)r.Metrics.Absolutes),
                minRelative: 0.25,
                minAbsolute: 1.0,
                format: v => $"{v:0.#} / fight",
                describe: (w, l, pct) => l > w
                    ? $"Absolutes spike +{pct}% when you lose ({w:0.#} → {l:0.#} per fight)."
                    : $"You lean on absolutes {pct}% more when winning ({w:0.#} → {l:0.#}).",
                warningWhenHigher: true);

            AddDelta(
                candidates,
                "Interruptions",
                winReports.Average(r => (double)r.Metrics.InterruptionsMade),
                lossReports.Average(r => (double)r.Metrics.InterruptionsMade),
                minRelative: 0.25,
                minAbsolute: 1.0,
                format: v => $"{v:0.#} / fight",
                describe: (w, l, pct) => l > w
                    ? $"You interrupt +{pct}% more often in losses ({w:0.#} → {l:0.#} per fight)."
                    : $"You interrupt less in losses ({w:0.#} → {l:0.#} per fight).",
                warningWhenHigher: true);

            AddDelta(
                candidates,
                "Share of the room",
                winReports.Average(r => r.Metrics.TalkShare * 100),
                lossReports.Average(r => r.Metrics.TalkShare * 100),
                minRelative: 0.12,
                minAbsolute: 6.0,
                format: v => $"{Math.Round(v)}%",
                describe: (w, l, pct) => l > w
                    ? $"In losses you talk more ({Math.Round(w)}% → {Math.Round(l)}% of the room) — over-explaining."
                    : $"In losses you cede the floor ({Math.Round(w)}% → {Math.Round(l)}% of the room).",
                warningWhenHigher: false);
        }

        // 2. Spoken word rates (works across BOTH Watch and Fight!).
        var winWords = winCtx.Where(c => c.Spoken is { IsEmpty: false }).Select(c => CareerWords.Compute([c.Spoken!])).Where(w => !w.IsEmpty).ToList();
        var lossWords = lossCtx.Where(c => c.Spoken is { IsEmpty: false }).Select(c => CareerWords.Compute([c.Spoken!])).Where(w => !w.IsEmpty).ToList();

        if (winWords.Count > 0 && lossWords.Count > 0)
        {
            AddDelta(
                candidates,
                "Blame language",
                winWords.Average(w => w.BlamePer100),
                lossWords.Average(w => w.BlamePer100),
                minRelative: 0.25,
                minAbsolute: 0.6,
                format: v => $"{v:0.#} / 100",
                describe: (w, l, pct) => l > w
                    ? $"Blame language jumps +{pct}% in losses ({w:0.#} → {l:0.#} per 100 words)."
                    : $"Blame drops {pct}% in losses ({w:0.#} → {l:0.#} per 100 words).",
                warningWhenHigher: true);

            AddDelta(
                candidates,
                "Receipts & specifics",
                winWords.Average(w => w.ReceiptsPer100),
                lossWords.Average(w => w.ReceiptsPer100),
                minRelative: 0.20,
                minAbsolute: 0.5,
                format: v => $"{v:0.#} / 100",
                describe: (w, l, pct) => l < w
                    ? $"Specific receipts drop {pct}% when you lose ({w:0.#} → {l:0.#} per 100 words)."
                    : $"You actually bring +{pct}% more receipts in losses ({w:0.#} → {l:0.#}).",
                warningWhenHigher: false);

            AddDelta(
                candidates,
                "Reading complexity",
                winWords.Average(w => w.ReadingGrade),
                lossWords.Average(w => w.ReadingGrade),
                minRelative: 0.15,
                minAbsolute: 1.2,
                format: v => $"Grade {v:0.#}",
                describe: (w, l, pct) => l < w
                    ? $"Sentence complexity drops {pct}% in losses (Grade {w:0.#} → {l:0.#})."
                    : $"You get wordier when losing (Grade {w:0.#} → {l:0.#}).",
                warningWhenHigher: false);
        }

        return new TellDetectorDto(
            WinsAnalyzed: winCtx.Count,
            LossesAnalyzed: lossCtx.Count,
            Tells: [.. candidates.OrderByDescending(c => c.Significance).Take(5).Select(c => c.Tell)]);
    }

    private static void AddDelta(
        List<(double Significance, FighterTellDto Tell)> list,
        string metric,
        double winAvg,
        double lossAvg,
        double minRelative,
        double minAbsolute,
        Func<double, string> format,
        Func<double, double, int, string> describe,
        bool warningWhenHigher)
    {
        var diff = Math.Abs(lossAvg - winAvg);
        var baseline = Math.Max(0.5, Math.Min(Math.Abs(winAvg), Math.Abs(lossAvg)));
        var rel = diff / baseline;
        if (diff < minAbsolute || rel < minRelative)
        {
            return;
        }

        var pct = (int)Math.Round(100.0 * diff / Math.Max(0.5, Math.Abs(winAvg)));
        var warning = warningWhenHigher ? lossAvg > winAvg : lossAvg < winAvg;
        list.Add((rel, new FighterTellDto(
            metric,
            format(winAvg),
            format(lossAvg),
            describe(winAvg, lossAvg, pct),
            warning)));
    }

    private static ArchetypeDto BuildArchetype(
        string tag,
        FighterStatsDto stats,
        CareerWordsDto words,
        GottmanScoreDto gottman,
        ListeningScoreDto listening,
        FactCheckCareerDto factChecks,
        IReadOnlyList<FighterMatchContext> contexts)
    {
        var reports = contexts.Select(c => MyReport(tag, c)).Where(r => r is not null).Select(r => r!).ToList();

        // Five 0–100 style axes, blending report scores + career words so WATCH-only fighters still get a vivid card.
        var evidence = Clamp(
            reports.Count > 0
                ? (reports.Average(r => r.Assessment.EvidenceUse) * 7.0) + Math.Min(30, words.ReceiptsPer100 * 6.0)
                : (words.ReceiptsPer100 * 14.0) + (stats.AverageScore * 0.45));

        var firepower = Clamp(
            reports.Count > 0
                ? (reports.Average(r => r.Assessment.Aggression) * 5.0) + (reports.Average(r => r.Assessment.Confidence) * 3.0) + (words.BlamePer100 * 4.0)
                : (words.BlamePer100 * 10.0) + (words.IntensifierPer100 * 6.0) + (words.Challenges * 5.0));

        var composure = Clamp(
            reports.Count > 0
                ? (reports.Average(r => r.Assessment.Emotions.Calm) * 0.5) + (reports.Average(r => r.Assessment.Politeness) * 3.0) + (gottman.HealthScore * 0.3)
                : gottman.HealthScore);

        var listenScore = Clamp(
            listening.HasData
                ? (listening.RebuttalFidelityPercent * 0.65) + (reports.Count > 0 ? reports.Average(r => r.Assessment.Listening) * 3.5 : 25)
                : reports.Count > 0
                    ? reports.Average(r => r.Assessment.Listening) * 10.0
                    : 50 + (words.ApologyPer100 * 8.0) - (words.BlamePer100 * 5.0));

        var precision = Clamp(
            reports.Count > 0
                ? (reports.Average(r => r.Assessment.Logic) * 5.0) + (reports.Average(r => r.Assessment.Clarity) * 5.0)
                : (words.ReadingGrade * 5.5) + (stats.Consistency * 35.0));

        IReadOnlyList<ArchetypeAxisDto> axes =
        [
            new("Evidence", evidence, "Receipts, specifics, and backed-up claims."),
            new("Firepower", firepower, "Edge, aggression, and rhetorical pressure."),
            new("Composure", composure, "Calm under heat and low horsemen."),
            new("Listening", listenScore, "Engaging the other side instead of pivoting."),
            new("Precision", precision, "Logic, clarity, and structured phrasing."),
        ];

        var talkShareAvg = reports.Count > 0 ? reports.Average(r => r.Metrics.TalkShare) : 0.5;
        var (title, icon, tagline) = PickArchetype(stats, words, gottman, factChecks, evidence, firepower, composure, listenScore, precision, talkShareAvg);

        return new ArchetypeDto(title, icon, tagline, axes, IsEarly: stats.Fights < 2);
    }

    private static (string Title, string Icon, string Tagline) PickArchetype(
        FighterStatsDto stats,
        CareerWordsDto words,
        GottmanScoreDto gottman,
        FactCheckCareerDto factChecks,
        int evidence,
        int firepower,
        int composure,
        int listening,
        int precision,
        double talkShareAvg)
    {
        if (factChecks.FalseCount >= 2 && factChecks.ConfidentlyWrongIndex >= 65)
        {
            return ("The Bold Bluff", "casino", "Delivers questionable facts with unshakeable courtroom confidence.");
        }

        if (talkShareAvg >= 0.62)
        {
            return ("The Filibuster", "campaign", "Owns the microphone and runs the clock until the room surrenders.");
        }

        if (evidence >= 70 && composure >= 65)
        {
            return ("The Forensic Accountant", "receipt_long", "Brings dates, numbers, and calm receipts — hard to shake on the facts.");
        }

        if (words.Challenges >= 3 && words.Challenges > words.GenuineQuestions && precision >= 60)
        {
            return ("The Cross-Examiner", "gavel", "Turns every argument into a deposition with pointed follow-up questions.");
        }

        if (gottman.HealthScore >= 78 && listening >= 65)
        {
            return ("The Diplomat", "handshake", "Actually listens, repairs tension, and wins without burning the room down.");
        }

        if (firepower >= 72 && gottman.Criticism + gottman.Contempt >= 70)
        {
            return ("The Firebrand", "local_fire_department", "High-voltage prosecution — comes out swinging and turns up the temperature.");
        }

        if (precision >= 72 && stats.WinRate >= 0.6)
        {
            return ("The Tactician", "psychology", "Clean logic, disciplined framing, and ruthless rebuttal execution.");
        }

        if (words.ReadingGrade >= 9.0 || words.VocabularySize >= 180)
        {
            return ("The Wordsmith", "auto_stories", "Wins rooms with sharp phrasing, range, and memorable lines.");
        }

        if (composure >= 70)
        {
            return ("The Cool Hand", "ac_unit", "Unflappable under pressure — lets the other side overplay their hand.");
        }

        return ("The Wildcard", "bolt", string.Create(CultureInfo.InvariantCulture, $"Unpredictable style across {Math.Max(1, stats.Fights)} {(stats.Fights == 1 ? "debate" : "debates")} — keeps every host guessing."));
    }

    private static int Clamp(double value) => (int)Math.Clamp(Math.Round(value), 0, 100);
}
