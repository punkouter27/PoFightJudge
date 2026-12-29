using PoFightJudge.Api.Features.Fighters;
using PoFightJudge.Shared.Identifiers;
using PoFightJudge.Shared.Models;

namespace PoFightJudge.Unit.Fighters;

/// <summary>
/// A whole speaking history, counted. These are rates rather than totals, asserting that
/// turning up more often does not distort how somebody argues.
/// </summary>
public class CareerWordsTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 20, 0, 0, TimeSpan.Zero);

    private static SpokenDebate Said(string words, int dayOffset = 0) =>
        new("MAH", MatchId.New(), Start.AddDays(dayOffset), MatchMode.Watch, words);

    [Fact]
    public void Nothing_said_is_empty_tone_evidence_and_vocabulary_are_rates_and_catchphrases_grade_and_tense_are_read_across_debates()
    {
        var empty = CareerWords.Compute([]);
        empty.IsEmpty.Should().BeTrue();
        empty.Should().Be(CareerWordsDto.Empty);

        CareerWords.Compute([Said("   ")]).IsEmpty.Should().BeTrue();

        var accusing = CareerWords.Compute([Said("You always do this and you never listen.")]);
        var friendly = CareerWords.Compute([Said("You and I agreed on this together, you know.")]);
        accusing.BlamePer100.Should().BeGreaterThan(0);
        friendly.BlamePer100.Should().Be(0, "second person on its own is not an accusation");

        var apology = CareerWords.Compute([Said("Sorry, that was my fault. You're right.")]);
        apology.ApologyPer100.Should().BeGreaterThan(0);
        apology.BlamePer100.Should().Be(0);

        var cruel = CareerWords.Compute([Said("You are being lazy and selfish and childish.")]);
        cruel.NameCallingPer100.Should().BeGreaterThan(0);
        cruel.OffensivePercent.Should().Be(0, "somebody can be cruel without swearing, and the two are counted apart");

        var swearing = CareerWords.Compute([Said("This is damn ridiculous")]);
        swearing.OffensivePercent.Should().Be(25);

        var once = CareerWords.Compute([Said("You always do this.")]);
        var twice = CareerWords.Compute([Said("You always do this."), Said("You always do this.", 1)]);
        twice.BlamePer100.Should().Be(once.BlamePer100, "a rate describes how they argue, not how often they turn up");
        twice.Words.Should().Be(once.Words * 2, "the raw count still doubles; that is what makes it a total and not a rate");

        var specific = CareerWords.Compute([Said("You said Tuesday at 6 and it cost 40 dollars.")]);
        var vague = CareerWords.Compute([Said("You said it would be fine and it was not fine at all.")]);
        specific.ReceiptsPer100.Should().BeGreaterThan(vague.ReceiptsPer100);

        CareerWords.Compute([Said("no no no no")]).VocabularySize.Should().Be(1);
        CareerWords.Compute([Said("the freezer was open")]).NewWordsLatest.Should().Be(0);

        var newWords = CareerWords.Compute(
        [
            Said("the freezer was open", 0),
            Said("the freezer was open again yesterday", 1),
        ]);
        newWords.NewWordsLatest.Should().Be(2, "only \"again\" and \"yesterday\" had not been said before");

        // Catchphrases need recurrence across debates and the longest match; grade, questions and tense are read across them.
        var recurring = CareerWords.Compute(
        [
            Said("at the end of the day you promised me", 0),
            Said("at the end of the day it is fine", 1),
        ]);

        var onlyOnce = CareerWords.Compute(
        [
            Said("at the end of the day at the end of the day", 0),
            Said("something else entirely happened here", 1),
        ]);

        recurring.Catchphrases.Should().Contain(p => p.Contains("end of the day", StringComparison.Ordinal));
        onlyOnce.Catchphrases.Should().BeEmpty("said twice in one argument is a mood, not a habit");

        var longest = CareerWords.Compute(
        [
            Said("at the end of the day you promised", 0),
            Said("at the end of the day you promised", 1),
        ]);
        longest.Catchphrases.Should().NotContain("at the end", "the longer phrase already says it");

        var newestFirst = CareerWords.Compute(
        [
            Said("Consequently the arrangement necessitated considerable reconsideration.", 5),
            Said("I said no.", 0),
        ]);
        newestFirst.GradeTrend.Should().HaveCount(2);
        newestFirst.GradeTrend[0].Should().BeLessThan(newestFirst.GradeTrend[1], "the plain one was said first");

        var questions = CareerWords.Compute([Said("Why did you do that? What time is it?")]);
        questions.Challenges.Should().Be(1);
        questions.GenuineQuestions.Should().Be(1);

        var backwards = CareerWords.Compute([Said("You said that yesterday and you told me last time.")]);
        (backwards.PastShare + backwards.PresentShare + backwards.FutureShare)
            .Should().BeApproximately(1.0, 0.01, "the three are shares of the markers, so they add up");
        backwards.PastShare.Should().BeGreaterThan(backwards.FutureShare);

        var noTense = CareerWords.Compute([Said("Rubbish everywhere.")]);
        noTense.PastShare.Should().Be(0);
        noTense.PresentShare.Should().Be(0);
        noTense.FutureShare.Should().Be(0);

        // Career insights (#8–#14): topic splits, stance/host splits, fact-check calibration, tells, archetype, Gottman.
        FighterInsightsBuilder.ClassifyTopic("Who forgot to empty the dishwasher?").Should().Be("Chores & Home");
        FighterInsightsBuilder.ClassifyTopic("Splitting the vacation credit card bill").Should().Be("Money & Spending");
        FighterInsightsBuilder.ClassifyTopic("Visiting your in-laws at Christmas").Should().Be("Family & In-Laws");

        var m1 = MatchId.New();
        var m2 = MatchId.New();
        var emptyMetrics = PoFightJudge.Api.Features.Analysis.SpeechMetrics.Compute(Speaker.Player1, new MappedTranscript([], false, string.Empty), []);
        var winReport = new AnalysisReportDto(
            m1,
            "the credit card bill",
            new PlayerReportDto("MAH", emptyMetrics with { WordsPerMinute = 130, FillersPer100 = 1.0, Absolutes = 0, TalkShare = 0.5 },
                new PlayerAssessmentDto("C1", "sharp", 0, [], 8, 8, 9, [], 9, 8, 8, 90,
                    [new ClaimDto("Dinner cost $45 on Tuesday", "True", "Confirmed", [new SourceDto("Receipt", "https://example.com")])],
                    new EmotionProfileDto(75, 20, 5, 0, 0, 0), [new EmotionPointDto(10, "calm", 20)],
                    "Check Tuesday's receipt", ["calm"], "steady", "even", "varied",
                    8, 9, 2, 8, "Check Tuesday's receipt", "Maybe", ["Keep receipts"])),
            new PlayerReportDto("SAM", emptyMetrics with { WordsPerMinute = 150, TalkShare = 0.5 },
                new PlayerAssessmentDto("B2", "ok", 0, [], 6, 6, 6, [], 5, 6, 6, 60, [],
                    new EmotionProfileDto(30, 20, 30, 20, 0, 0), [new EmotionPointDto(12, "angry", 75)],
                    "No way", ["heated"], "fast", "high", "varied",
                    6, 5, 7, 5, "Best", "Worst", ["Breathe"])),
            new OverallVerdictDto(Speaker.Player1, Speaker.Player1, Speaker.Player1, ["receipts"], "MAH won"),
            null, false, string.Empty, 1.5, Start);

        var lossReport = new AnalysisReportDto(
            m2,
            "doing the dishes",
            new PlayerReportDto("MAH", emptyMetrics with { WordsPerMinute = 185, FillersPer100 = 6.5, Absolutes = 5, TalkShare = 0.5 },
                new PlayerAssessmentDto("B2", "rushed", 1, [], 6, 5, 5, [], 4, 5, 5, 40,
                    [new ClaimDto("I washed them every night this week", "False", "Only twice", [new SourceDto("Log", "https://example.com/log")])],
                    new EmotionProfileDto(15, 20, 45, 20, 0, 0), [new EmotionPointDto(18, "angry", 80)],
                    "You never notice", ["defensive"], "fast", "high", "varied",
                    9, 4, 7, 4, "Best", "Worst", ["Slow down"])),
            new PlayerReportDto("SAM", emptyMetrics with { WordsPerMinute = 135, TalkShare = 0.5 },
                new PlayerAssessmentDto("C1", "solid", 0, [], 8, 8, 8, [], 8, 8, 8, 90, [],
                    new EmotionProfileDto(70, 20, 10, 0, 0, 0), [new EmotionPointDto(20, "calm", 20)],
                    "Look at the sink", ["calm"], "steady", "even", "varied",
                    8, 8, 3, 8, "Best", "Worst", ["Good"])),
            new OverallVerdictDto(Speaker.Player2, Speaker.Player2, Speaker.Player2, ["evidence"], "SAM won"),
            null, false, string.Empty, 1.5, Start.AddDays(1));

        var match1 = new MatchDto(m1, "u", MatchMode.Fight, Start, Start.AddMinutes(3), "the credit card bill",
            MatchSide.Human("MAH"), MatchSide.Human("SAM"), SessionPhase.Done, SessionStatus.Ready, "MAH", "MAH won", false)
        { Persona = nameof(HostPersonaId.JudgeStern), Side1Stance = Stance.For };
        var match2 = new MatchDto(m2, "u", MatchMode.Fight, Start.AddDays(1), Start.AddDays(1).AddMinutes(3), "doing the dishes",
            MatchSide.Human("MAH"), MatchSide.Human("SAM"), SessionPhase.Done, SessionStatus.Ready, "SAM", "SAM won", false)
        { Persona = nameof(HostPersonaId.Roastmaster), Side1Stance = Stance.Against };

        var r1 = new FighterResultDto("MAH", "u", m1, MatchMode.Fight, Start, match1.Topic, "SAM", Won: true, Draw: false, 84, StyleSnapshot.Empty);
        var r2 = new FighterResultDto("MAH", "u", m2, MatchMode.Fight, Start.AddDays(1), match2.Topic, "SAM", Won: false, Draw: false, 52, StyleSnapshot.Empty);
        var s1 = new SpokenDebate("MAH", m1, Start, MatchMode.Fight, "Fair point, Tuesday dinner cost 45 dollars and here is the receipt.");
        var s2 = new SpokenDebate("MAH", m2, Start.AddDays(1), MatchMode.Fight, "You always blame me and you never help, whatever, it is not my fault.");

        var fighter = new FighterDto("MAH", "Matt", Start, Start.AddDays(1));
        var stats = FighterStatsBuilder.Build(fighter, [r1, r2]);
        var style = StyleProfileBuilder.Build("MAH", [r1, r2]);
        var career = CareerWords.Compute([s1, s2]);
        var insights = FighterInsightsBuilder.Build("MAH", stats, style, career,
        [
            new FighterMatchContext(r1, match1, winReport, [], s1),
            new FighterMatchContext(r2, match2, lossReport, [], s2),
        ]);

        insights.Archetype.Title.Should().NotBeNullOrWhiteSpace();
        insights.Archetype.Axes.Should().HaveCount(5);
        insights.FactChecks.TotalClaims.Should().Be(2);
        insights.FactChecks.TrueCount.Should().Be(1);
        insights.FactChecks.FalseCount.Should().Be(1);
        insights.FactChecks.TruthAccuracyPercent.Should().Be(50.0);
        insights.FactChecks.ConfidentlyWrongIndex.Should().BeGreaterThan(50);
        insights.FactChecks.InfamousClaims.Should().ContainSingle(c => c.Claim.Contains("washed them"));
        insights.Escalation.AnalyzedFights.Should().Be(2);
        insights.Splits.ByTopic.Select(t => t.Label).Should().Contain(["Money & Spending", "Chores & Home"]);
        insights.Splits.ByStance.Select(s => s.Label).Should().Contain(["For (Defending)", "Against (Prosecuting)"]);
        insights.Splits.ByHost.Select(h => h.Label).Should().Contain(["Judge Stern", "Roastmaster"]);
        insights.Tells.HasData.Should().BeTrue("WPM, fillers, absolutes, and blame all shifted sharply between win and loss");
    }
}
