namespace PredictionMarket.Tests.Shared;

/// <summary>
/// Deterministic clock shared by every backend test project. It starts at a fixed instant and moves only when a test
/// moves it, so a clock that is never moved behaves as a fixed clock. Access is synchronized because race tests read it
/// from concurrent commands. The historical per-file names (<c>FixedTimeProvider</c>, <c>FixedClock</c>,
/// <c>MutableClock</c>, <c>MutableTimeProvider</c>, <c>FixedUtcTimeProvider</c>) are global aliases of this type,
/// declared in each test project file.
/// </summary>
public sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    private readonly Lock _gate = new();
    private DateTimeOffset _now = now;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate) return _now;
    }

    public void Set(DateTimeOffset value)
    {
        lock (_gate) _now = value;
    }

    public void SetUtcNow(DateTimeOffset value) => Set(value);

    public void Advance(TimeSpan delta)
    {
        lock (_gate) _now = _now.Add(delta);
    }
}
