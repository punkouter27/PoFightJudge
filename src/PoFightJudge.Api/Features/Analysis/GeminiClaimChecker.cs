using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using PoFightJudge.Api.Features.Ai;
using PoFightJudge.Shared.Models;

namespace PoFightJudge.Api.Features.Analysis;

/// <summary>Checks the judge's claims against a web search, and says where it looked.</summary>
public interface IClaimChecker
{
    Task<IReadOnlyList<ClaimDto>> CheckAsync(string topic, IReadOnlyList<ClaimDto> claims, CancellationToken ct);
}

/// <summary>Shared prompt builder and citation parser used by <see cref="AzureClaimChecker"/>.</summary>
public static class GeminiClaimChecker
{
    public const string Operation = "judge.factcheck";

    public const int MaxSources = 3;

    private static readonly string[] Verdicts = ["True", "False", "Unverifiable"];

    public static string BuildRequest(string model, string topic, IReadOnlyList<ClaimDto> claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        var prompt = new StringBuilder()
            .Append("Two people argued about: ").AppendLine(topic)
            .AppendLine("Fact-check each numbered claim below with a web search. Opinions and claims about the speakers themselves are Unverifiable.")
            .AppendLine("Answer with exactly one line per claim and nothing else, in this form:")
            .AppendLine("<number> | True|False|Unverifiable | <one short sentence why>")
            .AppendLine();
        for (var i = 0; i < claims.Count; i++)
        {
            prompt.Append(CultureInfo.InvariantCulture, $"{i + 1}. ").AppendLine(claims[i].Claim);
        }

        return new JsonObject
        {
            ["model"] = model,
            ["input"] = prompt.ToString(),
        }.ToJsonString();
    }

    public static IReadOnlyList<ClaimDto> Apply(IReadOnlyList<ClaimDto> claims, JsonNode? response)
    {
        ArgumentNullException.ThrowIfNull(claims);
        var result = claims.ToArray();
        foreach (var content in GeminiHttp.OutputContents(response))
        {
            var text = content["text"]?.GetValue<string>() ?? string.Empty;
            var citations = (content["annotations"] as JsonArray)?.OfType<JsonObject>()
                .Where(a => a["type"]?.GetValue<string>() is "url_citation")
                .ToList() ?? [];

            var at = 0;
            foreach (var line in text.Split('\n'))
            {
                var (start, end) = (at, at + line.Length);
                at = end + 1;

                var parts = line.Split('|', 3, StringSplitOptions.TrimEntries);
                if (parts.Length < 3
                    || !int.TryParse(parts[0].TrimEnd('.'), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
                    || number < 1 || number > result.Length
                    || Array.Find(Verdicts, v => v.Equals(parts[1], StringComparison.OrdinalIgnoreCase)) is not { } verdict)
                {
                    continue;
                }

                var sources = citations
                    .Where(c => Index(c, "start_index") < end && Index(c, "end_index") > start)
                    .Select(c => (Url: c["url"]?.GetValue<string>(), Title: c["title"]?.GetValue<string>()))
                    .Where(c => Uri.TryCreate(c.Url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
                    .DistinctBy(c => c.Url, StringComparer.Ordinal)
                    .Take(MaxSources)
                    .Select(c => new SourceDto(string.IsNullOrWhiteSpace(c.Title) ? new Uri(c.Url!).Host : c.Title, c.Url!))
                    .ToList();

                result[number - 1] = result[number - 1] with { Verdict = verdict, Note = parts[2], Sources = sources };
            }
        }

        return result;
    }

    private static int Index(JsonObject citation, string key) =>
        citation[key] is JsonValue v && v.TryGetValue<int>(out var n) ? n : -1;
}
