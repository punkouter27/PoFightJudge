using System.Security.Claims;
using System.Text.Json;
using Carter;
using PoFightJudge.Api.Features.Analysis;
using PoFightJudge.Api.Features.Auth;
using PoFightJudge.Shared;
using PoFightJudge.Shared.Identifiers;
using PoFightJudge.Shared.Models;

namespace PoFightJudge.Api.Features.Records;

/// <summary>
/// Sharing a ruling, and reading one that was shared.
///
/// Two rules shape this. Sharing is always asked for and can always be taken back — nothing becomes readable by being
/// played. And what a reader gets is deliberately thin: the topic, who argued, who took it and the reasons. No audio,
/// no clips, no metrics, no account. A recording of two real people arguing is not something a link should carry.
/// </summary>
public sealed class ShareEndpoints : ICarterModule
{
    public void AddRoutes(IEndpointRouteBuilder app)
    {
        var mine = app.MapGroup(ApiRoutes.Matches.Base).RequireAuthorization().WithTags("Records");

        mine.MapPost(ApiRoutes.Matches.ShareSegment, ShareAsync)
            .Produces<ShareResponse>()
            .Produces(StatusCodes.Status404NotFound);

        mine.MapDelete(ApiRoutes.Matches.ShareSegment, RevokeAsync)
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound);

        // Anonymous on purpose: the token is the credential, and a reader has no account here.
        app.MapGet(ApiRoutes.Shares.Base + ApiRoutes.Shares.ByTokenSegment, ReadAsync)
            .AllowAnonymous()
            .WithTags("Records")
            .Produces<SharedMatchDto>()
            .Produces(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> ShareAsync(
        MatchId id,
        ClaimsPrincipal user,
        IMatchRepository matches,
        IShareRepository shares,
        CancellationToken ct)
    {
        var userId = user.UserId();
        if (await matches.GetAsync(userId, id, ct) is not { } match)
        {
            return Results.NotFound();
        }

        // Sharing twice is one link, not two: an owner who presses it again wants the address, not a second one.
        var token = await shares.ShareAsync(userId, id, match.ShareToken, ct);
        if (!string.Equals(match.ShareToken, token, StringComparison.Ordinal))
        {
            await matches.UpsertAsync(match with { ShareToken = token }, ct);
        }

        return Results.Ok(new ShareResponse(token, ApiRoutes.Shares.Page(token)));
    }

    private static async Task<IResult> RevokeAsync(
        MatchId id,
        ClaimsPrincipal user,
        IMatchRepository matches,
        IShareRepository shares,
        CancellationToken ct)
    {
        var userId = user.UserId();
        if (await matches.GetAsync(userId, id, ct) is not { } match)
        {
            return Results.NotFound();
        }

        if (match.ShareToken is { Length: > 0 } token)
        {
            await shares.RevokeAsync(token, ct);
            await matches.UpsertAsync(match with { ShareToken = null }, ct);
        }

        return Results.NoContent();
    }

    /// <summary>
    /// The reader's view. The token is resolved to a match and the match is read as its owner, because ownership is
    /// what the storage is partitioned by — the token stands in for the account, and for nothing else.
    /// </summary>
    private static async Task<IResult> ReadAsync(
        string token,
        IMatchRepository matches,
        IShareRepository shares,
        IWatchResultRepository watches,
        CancellationToken ct)
    {
        if (await shares.ResolveAsync(token, ct) is not { } target)
        {
            return Results.NotFound();
        }

        if (await matches.GetAsync(target.UserId, target.MatchId, ct) is not { } match)
        {
            // The match was deleted but the index row outlived it. Tidy it away rather than leaving a dead link.
            await shares.RevokeAsync(token, ct);
            return Results.NotFound();
        }

        // A revoked-then-reissued token must not read back through an old row: the match is the authority on which
        // token is current, and anything else is a link that was supposed to be dead.
        if (!string.Equals(match.ShareToken, token, StringComparison.Ordinal))
        {
            return Results.NotFound();
        }

        var extras = await PosterExtrasAsync(match, matches, watches, ct);
        var winnerDisplay = match.IsDraw
            ? string.Empty
            : string.Equals(match.Winner, match.Side1.Id, StringComparison.OrdinalIgnoreCase)
                ? match.Side1.DisplayName
                : string.Equals(match.Winner, match.Side2.Id, StringComparison.OrdinalIgnoreCase)
                    ? match.Side2.DisplayName
                    : match.Winner;

        return Results.Ok(new SharedMatchDto(
            match.Mode,
            match.StartedAt,
            match.Topic,
            match.Side1.DisplayName,
            match.Side2.DisplayName,
            winnerDisplay,
            match.Verdict,
            match.IsFake,
            extras.Reasons)
        {
            Side1Score = extras.Side1Score,
            Side2Score = extras.Side2Score,
            Side1TalkShare = extras.Side1TalkShare,
            Side2TalkShare = extras.Side2TalkShare,
            Side1Stance = match.Side1Stance,
            BestQuote = extras.BestQuote,
            BestQuoteSpeaker = extras.BestQuoteSpeaker,
            TopFallacy = extras.TopFallacy,
            TopFallacyQuote = extras.TopFallacyQuote,
            TaleOfTheTape = extras.TaleOfTheTape,
        });
    }

    private sealed record PosterExtras(
        IReadOnlyList<string> Reasons,
        int? Side1Score = null,
        int? Side2Score = null,
        double? Side1TalkShare = null,
        double? Side2TalkShare = null,
        string? BestQuote = null,
        string? BestQuoteSpeaker = null,
        string? TopFallacy = null,
        string? TopFallacyQuote = null,
        IReadOnlyList<PosterStatDto>? TaleOfTheTape = null);

    /// <summary>
    /// Compact Fight-Night Poster highlights for a shared ruling: reasons, scores, room split, featured quote,
    /// top fallacy, and four Tale-of-the-Tape bars. No audio, full transcripts, or account dossier ever travel.
    /// </summary>
    private static async Task<PosterExtras> PosterExtrasAsync(
        MatchDto match,
        IMatchRepository matches,
        IWatchResultRepository watches,
        CancellationToken ct)
    {
        if (match.Mode == MatchMode.Fight)
        {
            if (await matches.GetAnalysisAsync(match.Id, ct) is not { ReportJson: { Length: > 0 } json })
            {
                return new PosterExtras([]);
            }

            try
            {
                var report = JsonSerializer.Deserialize<AnalysisReportDto>(json, GeminiJudgeClient.JsonOptions);
                if (report is null)
                {
                    return new PosterExtras([]);
                }

                var p1 = report.Player1;
                var p2 = report.Player2;
                var p1Score = ArgumentScore(p1.Assessment);
                var p2Score = ArgumentScore(p2.Assessment);
                var oneWon = report.Overall.Overall == Speaker.Player1;
                var winnerReport = report.Overall.Ruled ? (oneWon ? p1 : p2) : p1;
                var loserReport = report.Overall.Ruled ? (oneWon ? p2 : p1) : p2;

                var bestQuote = CleanQuote(winnerReport.Assessment.BestMomentQuote)
                    ?? CleanQuote(loserReport.Assessment.BestMomentQuote);
                var bestSpeaker = CleanQuote(winnerReport.Assessment.BestMomentQuote) is not null
                    ? winnerReport.Name
                    : bestQuote is not null ? loserReport.Name : null;

                var slip = loserReport.Assessment.Fallacies
                    .Concat(winnerReport.Assessment.Fallacies)
                    .FirstOrDefault();

                IReadOnlyList<PosterStatDto> tape =
                [
                    new("Logic", p1.Assessment.Logic * 10, p2.Assessment.Logic * 10),
                    new("Persuasion", p1.Assessment.Persuasiveness * 10, p2.Assessment.Persuasiveness * 10),
                    new("Evidence", p1.Assessment.EvidenceUse * 10, p2.Assessment.EvidenceUse * 10),
                    new("Listening", p1.Assessment.Listening * 10, p2.Assessment.Listening * 10),
                ];

                return new PosterExtras(
                    Reasons: report.Overall.Reasons,
                    Side1Score: p1Score,
                    Side2Score: p2Score,
                    Side1TalkShare: p1.Metrics.TalkShare,
                    Side2TalkShare: p2.Metrics.TalkShare,
                    BestQuote: bestQuote,
                    BestQuoteSpeaker: bestSpeaker,
                    TopFallacy: slip?.Name,
                    TopFallacyQuote: slip?.Quote,
                    TaleOfTheTape: tape);
            }
            catch (JsonException)
            {
                return new PosterExtras([]);
            }
        }

        // WATCH match: pull scores (when available), word share, and sharpest quote from stored turns.
        var turns = await matches.GetTurnsAsync(match.Id, ct);
        int? wScore1 = null;
        int? wScore2 = null;
        var s1Watch = (await watches.ListForAsync(match.Side1.Id, ct)).FirstOrDefault(r => r.MatchId == match.Id);
        var s2Watch = (await watches.ListForAsync(match.Side2.Id, ct)).FirstOrDefault(r => r.MatchId == match.Id);
        if (s1Watch is not null)
        {
            wScore1 = s1Watch.Score;
        }

        if (s2Watch is not null)
        {
            wScore2 = s2Watch.Score;
        }

        if (turns.Count == 0 && wScore1 is null && wScore2 is null)
        {
            return new PosterExtras([]);
        }

        var s1Words = turns.Where(t => t.Speaker == Speaker.Player1).Sum(t => Lexicon.Tokenize(t.Text).Count);
        var s2Words = turns.Where(t => t.Speaker == Speaker.Player2).Sum(t => Lexicon.Tokenize(t.Text).Count);
        var totalWords = s1Words + s2Words;
        double? share1 = totalWords > 0 ? Math.Round((double)s1Words / totalWords, 2) : null;
        double? share2 = totalWords > 0 ? Math.Round(1.0 - share1!.Value, 2) : null;

        var winnerSide = string.Equals(match.Winner, match.Side1.Id, StringComparison.OrdinalIgnoreCase)
            ? Speaker.Player1
            : string.Equals(match.Winner, match.Side2.Id, StringComparison.OrdinalIgnoreCase)
                ? Speaker.Player2
                : (Speaker?)null;

        var featuredTurn = turns
            .Where(t => !string.IsNullOrWhiteSpace(t.Text) && (winnerSide is null || t.Speaker == winnerSide))
            .OrderByDescending(t => WatchTurns.Shown(t.Text).Length)
            .FirstOrDefault()
            ?? turns.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Text));

        var quote = featuredTurn is null ? null : TrimQuote(WatchTurns.Shown(featuredTurn.Text));
        var quoteSpeaker = featuredTurn is null
            ? null
            : featuredTurn.Speaker == Speaker.Player1 ? match.Side1.DisplayName : match.Side2.DisplayName;

        return new PosterExtras(
            Reasons: [],
            Side1Score: wScore1,
            Side2Score: wScore2,
            Side1TalkShare: share1,
            Side2TalkShare: share2,
            BestQuote: quote,
            BestQuoteSpeaker: quoteSpeaker);
    }

    private static int ArgumentScore(PlayerAssessmentDto a) =>
        Math.Clamp((a.Logic + a.Clarity + a.Persuasiveness + a.EvidenceUse + a.RebuttalQuality) * 2, 0, 100);

    private static string? CleanQuote(string? quote) =>
        string.IsNullOrWhiteSpace(quote) || string.Equals(quote.Trim(), "N/A", StringComparison.OrdinalIgnoreCase)
            ? null
            : TrimQuote(quote.Trim());

    /// <summary>Trims on a word boundary so quotes never cut mid-word ("mess…").</summary>
    private static string TrimQuote(string text)
    {
        if (text.Length <= 150)
        {
            return text;
        }

        var cut = text.LastIndexOf(' ', 150);
        if (cut < 60)
        {
            cut = 150;
        }

        return text[..cut].TrimEnd('.', ',', ';', ':', ' ') + "…";
    }
}
