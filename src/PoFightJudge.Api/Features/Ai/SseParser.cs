using System.Runtime.CompilerServices;
using System.Text;

namespace PoFightJudge.Api.Features.Ai;

/// <summary>Minimal server-sent-events reader yielding each event's joined <c>data</c> payload until <c>[DONE]</c>.</summary>
public static class SseParser
{
    public const string Done = "[DONE]";

    public static async IAsyncEnumerable<string> ReadDataAsync(Stream stream, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var data = new StringBuilder();
        var hasData = false;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.Length == 0)
            {
                if (hasData)
                {
                    var payload = data.ToString();
                    data.Clear();
                    hasData = false;
                    if (string.Equals(payload, Done, StringComparison.Ordinal))
                    {
                        yield break;
                    }

                    yield return payload;
                }

                continue;
            }

            if (line[0] == ':' || !line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            var value = line.AsSpan(5);
            if (value.Length > 0 && value[0] == ' ')
            {
                value = value[1..];
            }

            if (hasData)
            {
                data.Append('\n');
            }

            data.Append(value);
            hasData = true;
        }

        if (hasData)
        {
            var payload = data.ToString();
            if (!string.Equals(payload, Done, StringComparison.Ordinal))
            {
                yield return payload;
            }
        }
    }
}
