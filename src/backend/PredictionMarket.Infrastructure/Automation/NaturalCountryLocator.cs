using System.Collections.Frozen;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using PredictionMarket.Application.Abstractions;

namespace PredictionMarket.Infrastructure.Automation;

/// <summary>
/// Assigns an epicentre to a country from country boundaries embedded in the binary.
/// <para>
/// The dataset is Natural Earth 1:50m/1:10m Admin 0 (public domain), trimmed to the supported countries and stored
/// with its version in <see cref="GeoVersion"/>. Both history and settlement classify with the same version, so a
/// published market stays reproducible even if a future release ships different boundaries.
/// </para>
/// <para>
/// Only land inside a national boundary counts. Offshore epicentres — including quakes the provider labels with a
/// country name — are deliberately not attributed, because the boundary set is the published rule.
/// </para>
/// </summary>
public sealed class NaturalCountryLocator : INaturalCountryLocator
{
    public const string EmbeddedResourceName =
        "PredictionMarket.Infrastructure.Automation.Geography.natural-earth-10m-countries-v1.json.gz";

    private const int CellsPerDegree = 1;
    private const int GridWidth = 360 * CellsPerDegree;
    private const int GridHeight = 180 * CellsPerDegree;

    private static readonly Lazy<NaturalCountryLocator> Embedded = new(LoadEmbedded, isThreadSafe: true);

    private readonly Country[] countries;
    private readonly FrozenSet<string> supportedCodes;
    private readonly int[][] grid;

    private NaturalCountryLocator(string geoVersion, Country[] countries)
    {
        GeoVersion = geoVersion;
        this.countries = countries;
        supportedCodes = countries.Select(country => country.Code).ToFrozenSet(StringComparer.Ordinal);
        grid = BuildGrid(countries);
    }

    public static NaturalCountryLocator Shared => Embedded.Value;

    public string GeoVersion { get; }

    /// <summary>Country codes the dataset can classify, ordered for stable diagnostics.</summary>
    public IReadOnlyList<string> SupportedCountryCodes => countries.Select(country => country.Code).ToArray();

    public bool Supports(string countryCode) =>
        !string.IsNullOrWhiteSpace(countryCode) && supportedCodes.Contains(countryCode.Trim().ToUpperInvariant());

    public string? Locate(decimal latitude, decimal longitude)
    {
        if (latitude is < -90m or > 90m || longitude is < -180m or > 180m) return null;
        var pointLatitude = (double)latitude;
        var pointLongitude = (double)longitude;
        var bucket = grid[CellIndex(pointLongitude, pointLatitude)];
        if (bucket.Length == 0) return null;

        foreach (var packed in bucket)
        {
            var country = countries[packed >> 16];
            var polygon = country.Polygons[packed & 0xFFFF];
            if (!polygon.Contains(pointLongitude, pointLatitude)) continue;
            return country.Code;
        }

        return null;
    }

    internal static NaturalCountryLocator Parse(Stream gzipStream)
    {
        using var decompressed = new GZipStream(gzipStream, CompressionMode.Decompress);
        var document = JsonSerializer.Deserialize<BoundaryDocument>(decompressed, SerializerOptions)
            ?? throw new InvalidOperationException("The country boundary dataset is empty.");
        if (string.IsNullOrWhiteSpace(document.Version) || document.Countries.Count == 0)
            throw new InvalidOperationException("The country boundary dataset is malformed.");

        var countries = new Country[document.Countries.Count];
        for (var index = 0; index < document.Countries.Count; index++)
        {
            var source = document.Countries[index];
            if (string.IsNullOrWhiteSpace(source.Code) || source.Polygons.Count == 0)
                throw new InvalidOperationException("A country in the boundary dataset has no usable polygon.");
            if (source.Polygons.Count > 0xFFFF)
                throw new InvalidOperationException("A country in the boundary dataset exceeds the polygon limit.");
            var polygons = source.Polygons
                .Select(polygon => new Polygon(
                    polygon.Bounds ?? throw new InvalidOperationException("A boundary polygon has no bounding box."),
                    polygon.Outer ?? throw new InvalidOperationException("A boundary polygon has no outer ring."),
                    polygon.Holes ?? []))
                .ToArray();
            countries[index] = new Country(source.Code.ToUpperInvariant(), polygons);
        }

        return new NaturalCountryLocator(document.Version.Trim(), countries);
    }

    private static NaturalCountryLocator LoadEmbedded()
    {
        using var stream = typeof(NaturalCountryLocator).GetTypeInfo().Assembly
                              .GetManifestResourceStream(EmbeddedResourceName)
                          ?? throw new InvalidOperationException(
                              $"The embedded country boundary dataset {EmbeddedResourceName} is missing from the build.");
        return Parse(stream);
    }

    private static int[][] BuildGrid(Country[] countries)
    {
        var buckets = new List<int>[GridWidth * GridHeight];
        for (var countryIndex = 0; countryIndex < countries.Length; countryIndex++)
        {
            var polygons = countries[countryIndex].Polygons;
            for (var polygonIndex = 0; polygonIndex < polygons.Length; polygonIndex++)
            {
                var packed = (countryIndex << 16) | polygonIndex;
                var bounds = polygons[polygonIndex];
                var minimumX = CellColumn(bounds.MinimumLongitude);
                var maximumX = CellColumn(bounds.MaximumLongitude);
                var minimumY = CellRow(bounds.MinimumLatitude);
                var maximumY = CellRow(bounds.MaximumLatitude);
                for (var y = minimumY; y <= maximumY; y++)
                for (var x = minimumX; x <= maximumX; x++)
                    (buckets[y * GridWidth + x] ??= []).Add(packed);
            }
        }

        var grid = new int[buckets.Length][];
        for (var index = 0; index < buckets.Length; index++) grid[index] = buckets[index]?.ToArray() ?? [];
        return grid;
    }

    private static int CellIndex(double longitude, double latitude) =>
        CellRow(latitude) * GridWidth + CellColumn(longitude);

    private static int CellColumn(double longitude) =>
        Math.Clamp((int)Math.Floor((longitude + 180d) * CellsPerDegree), 0, GridWidth - 1);

    private static int CellRow(double latitude) =>
        Math.Clamp((int)Math.Floor((latitude + 90d) * CellsPerDegree), 0, GridHeight - 1);

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed record Country(string Code, Polygon[] Polygons);

    /// <summary>
    /// One closed ring with its holes, stored as flat longitude/latitude pairs. Membership uses the crossing-number
    /// rule; a point inside a hole is outside the polygon, which keeps enclaves out of their surrounding country.
    /// </summary>
    private sealed class Polygon
    {
        private readonly double[] outer;
        private readonly double[][] holes;

        public Polygon(double[] bounds, double[] outer, IReadOnlyList<double[]> holes)
        {
            if (bounds.Length != 4) throw new InvalidOperationException("A boundary polygon bounding box is malformed.");
            if (outer.Length < 6 || outer.Length % 2 != 0)
                throw new InvalidOperationException("A boundary polygon outer ring is malformed.");
            MinimumLongitude = bounds[0];
            MinimumLatitude = bounds[1];
            MaximumLongitude = bounds[2];
            MaximumLatitude = bounds[3];
            this.outer = outer;
            this.holes = holes.Where(hole => hole.Length >= 6 && hole.Length % 2 == 0).ToArray();
        }

        public double MinimumLongitude { get; }
        public double MinimumLatitude { get; }
        public double MaximumLongitude { get; }
        public double MaximumLatitude { get; }

        public bool Contains(double longitude, double latitude)
        {
            if (longitude < MinimumLongitude || longitude > MaximumLongitude ||
                latitude < MinimumLatitude || latitude > MaximumLatitude) return false;
            if (!RingContains(outer, longitude, latitude)) return false;
            foreach (var hole in holes)
                if (RingContains(hole, longitude, latitude)) return false;
            return true;
        }

        private static bool RingContains(double[] ring, double longitude, double latitude)
        {
            var vertices = ring.Length / 2;
            var inside = false;
            var previous = vertices - 1;
            for (var current = 0; current < vertices; current++)
            {
                var currentLongitude = ring[2 * current];
                var currentLatitude = ring[2 * current + 1];
                var previousLongitude = ring[2 * previous];
                var previousLatitude = ring[2 * previous + 1];
                if (currentLatitude > latitude != previousLatitude > latitude)
                {
                    var crossing = currentLongitude +
                        (latitude - currentLatitude) * (previousLongitude - currentLongitude) /
                        (previousLatitude - currentLatitude);
                    if (longitude < crossing) inside = !inside;
                }

                previous = current;
            }

            return inside;
        }
    }

    private sealed record BoundaryDocument
    {
        [JsonPropertyName("version")] public string Version { get; init; } = string.Empty;
        [JsonPropertyName("countries")] public IReadOnlyList<BoundaryCountry> Countries { get; init; } = [];
    }

    private sealed record BoundaryCountry
    {
        [JsonPropertyName("code")] public string Code { get; init; } = string.Empty;
        [JsonPropertyName("p")] public IReadOnlyList<BoundaryPolygon> Polygons { get; init; } = [];
    }

    private sealed record BoundaryPolygon
    {
        [JsonPropertyName("b")] public double[]? Bounds { get; init; }
        [JsonPropertyName("o")] public double[]? Outer { get; init; }
        [JsonPropertyName("h")] public double[][]? Holes { get; init; }
    }
}
