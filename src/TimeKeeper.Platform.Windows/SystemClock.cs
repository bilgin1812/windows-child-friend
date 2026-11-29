using TimeKeeper.Core;

namespace TimeKeeper.Platform.Windows;

// Implémentation de IClock (AD-5). Durées via TickCount64, horodatage via UtcNow.
public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    public long MonotonicTicks => Environment.TickCount64;
    public int MonotonicTicksPerSecond => 1000;
    public TimeZoneInfo LocalTimeZone => TimeZoneInfo.Local;
}
