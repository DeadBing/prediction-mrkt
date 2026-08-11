using System.Text.Json;

namespace PredictionMarket.Domain.Integration;

/// <summary>
/// Serializes public and private realtime payloads using the same web JSON contract as the HTTP API.
/// Evidence and other durable domain documents intentionally use their own authored schema instead.
/// </summary>
public static class RealtimePayloadJson
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public static string Serialize<T>(T payload) => JsonSerializer.Serialize(payload, SerializerOptions);
}
