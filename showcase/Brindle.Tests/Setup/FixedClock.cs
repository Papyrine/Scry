/// <summary>A clock that stands still, so that "due in 3 days" is the same sentence on every run.</summary>
sealed class FixedClock(DateTimeOffset now) :
    TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
