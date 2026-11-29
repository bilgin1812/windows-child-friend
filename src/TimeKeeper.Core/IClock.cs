namespace TimeKeeper.Core;

// Horloge abstraite (AD-5). Le domaine ne touche jamais DateTime.Now directement.
// L'implémentation Windows dans Platform.Windows utilise TickCount64 pour monotone.
// Depuis issue #6: porte aussi la zone horaire utilisée pour le jour budgétaire
// (sinon le compteur se reset en pleine nuit).
public interface IClock
{
    DateTimeOffset UtcNow { get; }
    long MonotonicTicks { get; }        // ticks monotones (ms depuis boot)
    int MonotonicTicksPerSecond { get; } // 1000 sur Windows
    TimeZoneInfo LocalTimeZone { get; }
}

public static class ClockExtensions
{
    // Instant courant projeté dans la zone locale, avec offset correct même
    // pendant un changement d'heure.
    public static DateTimeOffset NowLocal(this IClock clock)
        => TimeZoneInfo.ConvertTime(clock.UtcNow, clock.LocalTimeZone);

    // Jour budgétaire = jour calendaire dans la zone locale.
    public static DateOnly TodayLocal(this IClock clock)
        => DateOnly.FromDateTime(clock.NowLocal().DateTime);

    public static DateOnly ToLocalDay(this IClock clock, DateTimeOffset instant)
        => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, clock.LocalTimeZone).DateTime);

    // Bornes UTC [start, end[ correspondant à un jour local complet.
    public static (DateTimeOffset StartUtc, DateTimeOffset EndUtc) LocalDayBoundsUtc(this IClock clock, DateOnly localDay)
    {
        var tz = clock.LocalTimeZone;
        var startLocal = localDay.ToDateTime(TimeOnly.MinValue);
        var endLocal = localDay.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(startLocal, tz);
        var endUtc = TimeZoneInfo.ConvertTimeToUtc(endLocal, tz);
        return (new DateTimeOffset(startUtc, TimeSpan.Zero), new DateTimeOffset(endUtc, TimeSpan.Zero));
    }
}
