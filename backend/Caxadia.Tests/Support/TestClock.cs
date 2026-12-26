namespace Caxadia.Tests;

/// <summary>
/// The app's clock in tests about time: it stands still until the test moves it, so nothing depends on how long a step
/// takes on a loaded machine. Tokens still expire on the real clock.
/// </summary>
public sealed class TestClock : TimeProvider
{
    // Whole seconds, as in a token.
    public DateTimeOffset Now { get; private set; } = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}
