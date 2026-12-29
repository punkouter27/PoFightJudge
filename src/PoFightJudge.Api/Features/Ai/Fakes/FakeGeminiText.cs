using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using PoFightJudge.Api.Features.Diagnostics;

namespace PoFightJudge.Api.Features.Ai.Fakes;

/// <summary>
/// Deterministic stand-in for <see cref="IGeminiText"/> when fakes are enabled. Reads the request's response schema
/// and synthesizes conforming JSON using a seeded PRNG — zero external dependencies.
/// </summary>
public sealed class FakeGeminiText(AiLatencyTracker latency, TimeSpan? chunkDelay = null) : IGeminiText
{
    private static readonly string[] Lines =
    [
        "Look, the thing is, I did the dishes on Tuesday and nobody threw me a parade.",
        "Okay so, that is not what happened and you know it.",
        "Honestly? The thermostat is a shared resource and I am the only one sharing.",
        "Can I just say, the calendar exists for a reason and the reason is you.",
    ];

    private static readonly string[] Names = ["Alex Morgan", "Sam Taylor", "Jordan Ellis", "Casey Brooks", "Morgan Reed"];
    private static readonly string[] Jobs = ["Architect", "Accountant", "Chef", "Teacher", "Product Manager"];
    private static readonly string[] Sentences =
    [
        "You promised to handle it before dinner and still left it sitting there.",
        "The point is not the thermostat, it is that nobody checks before changing it.",
        "Look at the actual numbers from last month instead of guessing.",
        "We both agreed on the schedule and then it quietly went out the window.",
    ];

    private const string TagAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ";

    private readonly TimeSpan _chunkDelay = chunkDelay ?? TimeSpan.FromMilliseconds(30);

    public bool IsFake => true;

    public Task<string> GenerateAsync(GeminiTextRequest request, CancellationToken ct = default)
    {
        var text = Synthesize(request);
        latency.Record(request.Operation, 1);
        latency.RecordUsage(request.Operation, promptTokens: Estimate(request.Prompt), outputTokens: text.Length / 4, cachedTokens: Estimate(request.Prompt) / 2);
        return Task.FromResult(text);
    }

    public async IAsyncEnumerable<string> StreamAsync(GeminiTextRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var text = await GenerateAsync(request, ct);
        latency.RecordTimeToFirstToken(request.Operation, 1);
        const int chunk = 6;
        for (var i = 0; i < text.Length; i += chunk)
        {
            if (_chunkDelay > TimeSpan.Zero)
            {
                await Task.Delay(_chunkDelay, ct);
            }

            yield return text.Substring(i, Math.Min(chunk, text.Length - i));
        }
    }

    /// <summary>Schema in, conforming JSON out; without a schema, one canned spoken line.</summary>
    public static string Synthesize(GeminiTextRequest request)
    {
        var rng = new Random(Seed(request.Prompt.User));
        if (request.ResponseSchema is null)
        {
            return Pick(rng, Lines);
        }

        return FromSchema(request.ResponseSchema, rng, "root", depth: 0)?.ToJsonString(JsonSerializerOptions.Web) ?? "{}";
    }

    private static int Seed(string text)
    {
        unchecked
        {
            var hash = 17;
            foreach (var c in text)
            {
                hash = (hash * 31) + c;
            }

            return hash;
        }
    }

    private static int Estimate(GeminiPrompt prompt) => (prompt.System.Length + prompt.User.Length) / 4;

    private static JsonNode? FromSchema(JsonNode schema, Random rng, string name, int depth)
    {
        if (schema is not JsonObject s || depth > 8)
        {
            return null;
        }

        if (s["enum"] is JsonArray options && options.Count > 0)
        {
            return JsonValue.Create(options[rng.Next(options.Count)]?.GetValue<string>() ?? string.Empty);
        }

        var type = s["type"]?.GetValue<string>()?.ToUpperInvariant() ?? "OBJECT";
        switch (type)
        {
            case "OBJECT":
                var result = new JsonObject();
                if (s["properties"] is JsonObject properties)
                {
                    foreach (var property in properties)
                    {
                        if (property.Value is not null)
                        {
                            result[property.Key] = FromSchema(property.Value, rng, property.Key, depth + 1);
                        }
                    }
                }

                return result;
            case "ARRAY":
                var min = (int?)Number(s["minItems"]) ?? 1;
                var max = (int?)Number(s["maxItems"]) ?? Math.Max(min, 2);
                var array = new JsonArray();
                var count = rng.Next(min, Math.Max(min, max) + 1);
                for (var i = 0; i < count; i++)
                {
                    array.Add(s["items"] is { } items ? FromSchema(items, rng, name, depth + 1) : JsonValue.Create("point"));
                }

                return array;
            case "INTEGER":
                var lo = (int?)Number(s["minimum"]) ?? 0;
                var hi = (int?)Number(s["maximum"]) ?? 100;
                return JsonValue.Create(rng.Next(lo, Math.Max(lo, hi) + 1));
            case "NUMBER":
                var nlo = Number(s["minimum"]) ?? 0;
                var nhi = Number(s["maximum"]) ?? 1;
                return JsonValue.Create(Math.Round(nlo + (rng.NextDouble() * Math.Max(0, nhi - nlo)), 2));
            case "BOOLEAN":
                return JsonValue.Create(rng.Next(2) == 0);
            default:
                var text = StringFor(name, rng);
                var minLength = (int?)Number(s["minLength"]) ?? 0;
                while (text.Length < minLength)
                {
                    text += " " + Pick(rng, Sentences);
                }

                return JsonValue.Create(text);
        }
    }

    private static double? Number(JsonNode? node) =>
        node is JsonValue value
            ? value.TryGetValue<double>(out var d) ? d
            : value.TryGetValue<int>(out var i) ? i
            : value.TryGetValue<long>(out var l) ? l
            : value.TryGetValue<decimal>(out var m) ? (double)m
            : null
            : null;

    private static string StringFor(string name, Random rng)
    {
        var key = name.ToLowerInvariant();
        if (key.Contains("initials", StringComparison.Ordinal))
        {
            return new string([TagAlphabet[rng.Next(TagAlphabet.Length)], TagAlphabet[rng.Next(TagAlphabet.Length)], TagAlphabet[rng.Next(TagAlphabet.Length)]]);
        }

        if (key.EndsWith("name", StringComparison.Ordinal))
        {
            return Pick(rng, Names);
        }

        if (key.Contains("occupation", StringComparison.Ordinal) || key.Contains("job", StringComparison.Ordinal))
        {
            return Pick(rng, Jobs);
        }

        if (key.Contains("line", StringComparison.Ordinal) || key.Contains("quote", StringComparison.Ordinal))
        {
            return Pick(rng, Lines);
        }

        if (key.Contains("age", StringComparison.Ordinal))
        {
            return rng.Next(25, 71).ToString(CultureInfo.InvariantCulture);
        }

        return Pick(rng, Sentences);
    }

    private static string Pick(Random rng, string[] values) => values[rng.Next(values.Length)];
}
