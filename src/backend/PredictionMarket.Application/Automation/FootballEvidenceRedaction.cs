using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PredictionMarket.Application.Automation;

/// <summary>Historical request URLs can contain a former provider key, including inside JSON evidence.</summary>
public static partial class FootballEvidenceRedaction
{
    private const string Replacement = "[redacted]";

    [GeneratedRegex("""((?:x[-_]api[-_]key|api[-_]?key)["']?\s*(?:=|:|%3d)\s*["']?)[^&\s"'<>#]+""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Credential();

    private static bool ContainsCredentialName(string value) => value.Contains("apikey", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("api-key", StringComparison.OrdinalIgnoreCase) || value.Contains("api_key", StringComparison.OrdinalIgnoreCase);

    [return: NotNullIfNotNull(nameof(value))]
    public static string? Text(string? value) =>
        value is not null && ContainsCredentialName(value)
            ? Credential().Replace(value, "$1" + Replacement) : value;

    public static string Json(string value)
    {
        if (!ContainsCredentialName(value)) return value;
        try
        {
            var root = JsonNode.Parse(value);
            if (root is JsonValue scalar && scalar.TryGetValue<string>(out var original) && Text(original) is { } safe && safe != original)
                return JsonSerializer.Serialize(safe);
            return root is not null && Redact(root) ? root.ToJsonString() : value;
        }
        catch (JsonException)
        {
            return Text(value);
        }
    }

    private static bool Redact(JsonNode node)
    {
        var changed = false;
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(pair => pair.Key).ToArray())
            {
                if (key.Equals("apiKey", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("x-api-key", StringComparison.OrdinalIgnoreCase) || key.Equals("api_key", StringComparison.OrdinalIgnoreCase))
                {
                    obj[key] = Replacement;
                    changed = true;
                }
                else if (obj[key] is { } child) changed |= Redact(child);
            }
        }
        else if (node is JsonArray arr)
        {
            for (var i = 0; i < arr.Count; i++)
                if (arr[i] is { } child) changed |= Redact(child);
        }
        else if (node is JsonValue scalar && scalar.TryGetValue<string>(out var original) && Text(original) is { } safe && safe != original)
        {
            if (node.Parent is null) return false;
            node.ReplaceWith(safe);
            changed = true;
        }
        return changed;
    }
}
