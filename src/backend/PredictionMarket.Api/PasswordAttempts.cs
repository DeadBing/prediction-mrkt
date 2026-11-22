using Microsoft.AspNetCore.Identity;

namespace PredictionMarket.Api;

// Fixed, process-randomized buckets bound memory even for a stream of invented addresses.
internal sealed class PasswordAttempts(TimeProvider clock)
{
    private readonly (long Minute, int Count)[] slots = new (long, int)[65_536];
    private static readonly string DummyHash = new PasswordHasher<object>().HashPassword(new object(), Guid.NewGuid().ToString());

    public bool TryStart(string realm, string normalized)
    {
        var bucket = HashCode.Combine(realm, normalized) & (slots.Length - 1);
        var minute = clock.GetUtcNow().ToUnixTimeSeconds() / 60;
        lock (slots)
        {
            ref var slot = ref slots[bucket];
            if (slot.Minute != minute) slot = (minute, 0);
            if (slot.Count >= 20) return false;
            slot.Count++;
            return true;
        }
    }

    public static void VerifyDummy<T>(IPasswordHasher<T> hasher, string password) where T : class =>
        hasher.VerifyHashedPassword(null!, DummyHash, password);
}
