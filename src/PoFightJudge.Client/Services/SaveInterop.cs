using System.Globalization;
using System.Text;
using Microsoft.JSInterop;
using PoFightJudge.Client.Layout.Components;
using PoFightJudge.Shared.Models;

namespace PoFightJudge.Client.Services;

/// <summary>
/// A ruling as a Fight-Night Poster (1080 by 1920): what it was about, who took it, scores, stances, room split,
/// Tale-of-the-Tape bars, featured quote, summary, and the worst slip. Drawn by <c>PoSave.story</c>.
/// </summary>
public sealed record StoryCard(
    string Headline,
    string Topic,
    string One,
    string Two,
    double OneShare,
    double TwoShare,
    string Summary,
    string? Fallacy,
    string? FallacyQuote,
    bool Rehearsal,
    string When,
    string FileName)
{
    public int? OneScore { get; init; }

    public int? TwoScore { get; init; }

    public string? OneStance { get; init; }

    public string? TwoStance { get; init; }

    public string? BestQuote { get; init; }

    public string? BestQuoteSpeaker { get; init; }

    public IReadOnlyList<PosterStatDto>? Stats { get; init; }

    /// <summary>Builds a Fight-Night Poster card from a public shared ruling.</summary>
    public static StoryCard FromShared(SharedMatchDto shared)
    {
        ArgumentNullException.ThrowIfNull(shared);
        var winner = shared.IsDraw ? null : shared.Winner;
        return new StoryCard(
            Headline: RulingCard.Headline(winner),
            Topic: shared.Topic,
            One: shared.Side1Name,
            Two: shared.Side2Name,
            OneShare: shared.Side1TalkShare ?? 0.5,
            TwoShare: shared.Side2TalkShare ?? 0.5,
            Summary: shared.Verdict ?? string.Empty,
            Fallacy: shared.TopFallacy,
            FallacyQuote: shared.TopFallacyQuote,
            Rehearsal: shared.IsFake,
            When: shared.StartedAt.ToString("d MMMM yyyy", CultureInfo.InvariantCulture),
            FileName: SaveInterop.FileName(shared.Topic, "poster", "png"))
        {
            OneScore = shared.Side1Score,
            TwoScore = shared.Side2Score,
            OneStance = shared.Side1Stance?.ToString().ToUpperInvariant(),
            TwoStance = shared.Side1Stance?.Opposite().ToString().ToUpperInvariant(),
            BestQuote = shared.BestQuote,
            BestQuoteSpeaker = shared.BestQuoteSpeaker,
            Stats = shared.TaleOfTheTape,
        };
    }

    /// <summary>Builds a Fight-Night Poster card from a completed WATCH match and its turns.</summary>
    public static StoryCard FromWatch(MatchDto match, IReadOnlyList<TurnDto> turns)
    {
        ArgumentNullException.ThrowIfNull(match);
        ArgumentNullException.ThrowIfNull(turns);

        var w1 = turns.Where(t => t.Speaker == Speaker.Player1).Sum(t => t.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
        var w2 = turns.Where(t => t.Speaker == Speaker.Player2).Sum(t => t.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
        var total = w1 + w2;
        var s1 = total > 0 ? (double)w1 / total : 0.5;
        var s2 = total > 0 ? 1.0 - s1 : 0.5;

        var winnerName = match.IsDraw
            ? null
            : string.Equals(match.Winner, match.Side1.Id, StringComparison.OrdinalIgnoreCase)
                ? match.Side1.DisplayName
                : string.Equals(match.Winner, match.Side2.Id, StringComparison.OrdinalIgnoreCase)
                    ? match.Side2.DisplayName
                    : match.Winner;

        var featured = turns
            .Where(t => !string.IsNullOrWhiteSpace(t.Text))
            .OrderByDescending(t => WatchTurns.Shown(t.Text).Length)
            .FirstOrDefault();

        var quote = featured is null ? null : WatchTurns.Shown(featured.Text);
        if (quote is { Length: > 150 })
        {
            var cut = quote.LastIndexOf(' ', 150);
            if (cut < 60)
            {
                cut = 150;
            }

            quote = quote[..cut].TrimEnd('.', ',', ';', ':', ' ') + "…";
        }

        return new StoryCard(
            Headline: RulingCard.Headline(winnerName),
            Topic: match.Topic,
            One: match.Side1.DisplayName,
            Two: match.Side2.DisplayName,
            OneShare: s1,
            TwoShare: s2,
            Summary: match.Verdict ?? string.Empty,
            Fallacy: null,
            FallacyQuote: null,
            Rehearsal: match.IsFake,
            When: match.StartedAt.ToString("d MMMM yyyy", CultureInfo.InvariantCulture),
            FileName: SaveInterop.FileName(match.Topic, "poster", "png"))
        {
            OneStance = match.Side1Stance?.ToString().ToUpperInvariant(),
            TwoStance = match.Side1Stance?.Opposite().ToString().ToUpperInvariant(),
            BestQuote = quote,
            BestQuoteSpeaker = featured is null
                ? null
                : featured.Speaker == Speaker.Player1 ? match.Side1.DisplayName : match.Side2.DisplayName,
        };
    }
}

public sealed class SaveInterop(IJSRuntime js)
{
    public const string File = "PoSave.file";
    public const string Story = "PoSave.story";

    /// <summary>
    /// Draws the card and hands it to the share sheet, or saves it where there is none. Says which: <c>shared</c>,
    /// <c>saved</c>, <c>cancelled</c> (somebody closed the sheet) or <c>failed</c>.
    /// </summary>
    public async Task<string> StoryAsync(StoryCard card, CancellationToken ct = default)
    {
        try
        {
            return await js.InvokeAsync<string>(Story, ct, card);
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            return "failed";
        }
    }

    /// <summary>Saves one file. Returns false when the browser refused, so a page can say so rather than look broken.</summary>
    public async Task<bool> FileAsync(string name, string mime, byte[] bytes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length == 0)
        {
            return false;
        }

        try
        {
            return await js.InvokeAsync<bool>(File, ct, name, mime, Convert.ToBase64String(bytes));
        }
        catch (JSException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            // No JS runtime — prerendering, or a test host without one.
            return false;
        }
    }

    /// <summary>A file name built from free text: <c>the-bins-best-line.wav</c>. Either part may be empty.</summary>
    public static string FileName(string subject, string suffix, string extension)
    {
        var name = Slug(subject);
        if (name.Length == 0)
        {
            name = "argument";
        }

        var tail = Slug(suffix);
        return tail.Length == 0 ? $"{name}.{extension}" : $"{name}-{tail}.{extension}";
    }

    /// <summary>
    /// Free text as one path-safe word. Anything that is not a letter or a digit becomes a dash, because a topic is
    /// whatever somebody typed and a saved file lands in a real folder on a real filesystem.
    /// </summary>
    public static string Slug(string text)
    {
        var slug = new StringBuilder(text.Length);
        var dash = false;
        foreach (var character in text)
        {
            if (char.IsLetterOrDigit(character))
            {
                slug.Append(char.ToLower(character, CultureInfo.InvariantCulture));
                dash = false;
            }
            else if (!dash && slug.Length > 0)
            {
                slug.Append('-');
                dash = true;
            }
        }

        var name = slug.ToString().Trim('-');

        // Long enough to be recognisable, short enough that two of them still fit a filesystem's name limit.
        return name.Length > 48 ? name[..48].TrimEnd('-') : name;
    }
}
