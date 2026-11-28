using System.Globalization;
using System.Text.Json;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Automation;

/// <summary>The effective official observation recorded alongside each confirmed economic group correction.</summary>
public sealed record ReviewedEconomicActual(string Raw, decimal Value, EconomicReleaseDirection Direction, string SourceUrl)
{
    public static ReviewedEconomicActual? FromCorrection(string? evidence, string? originalRaw)
    {
        if (string.IsNullOrEmpty(evidence)) return null;
        // Correction evidence created by earlier generic workflows may be arbitrary JSON.
        try
        {
            using var document = JsonDocument.Parse(evidence);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("GroupReviewId", out _) ||
                !root.TryGetProperty("Facts", out var facts) || facts.ValueKind != JsonValueKind.Object ||
                !facts.TryGetProperty("Actual", out var actual) || actual.ValueKind != JsonValueKind.String ||
                !facts.TryGetProperty("Direction", out var direction) || direction.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("SourceUrl", out var source) || source.ValueKind != JsonValueKind.String ||
                !decimal.TryParse(actual.GetString(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var value) ||
                !Enum.TryParse<EconomicReleaseDirection>(direction.GetString(), out var result)) return null;
            return new(actual.GetString() + (originalRaw?.TrimEnd().EndsWith('%') == true ? "%" : ""),
                value, result, source.GetString()!);
        }
        catch (JsonException) { return null; }
    }
}
