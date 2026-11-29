namespace TimeKeeper.Core;

// F1/F2. Calcule le temps consommé à partir des samples foreground.
// Pur, sans IO. La catégorisation (compté ou non) est appliquée en amont par le
// RuleEngine — ce calculator opère sur la liste déjà filtrée.
public sealed class BudgetCalculator
{
    private readonly IClock _clock;

    public BudgetCalculator(IClock clock)
    {
        _clock = clock;
    }

    public int SumCountedMinutes(IEnumerable<ForegroundSample> samples)
    {
        _ = _clock; // le clock sera utilisé pour la detection de day rollover en v2
        var totalSeconds = samples.Sum(s => (long)s.DurationSeconds);
        return (int)(totalSeconds / 60);
    }

    public int ComputeRemainingSeconds(int limitMinutes, int consumedSeconds)
    {
        var limitSeconds = limitMinutes * 60;
        return Math.Max(0, limitSeconds - consumedSeconds);
    }

    public static DateOnly ToBudgetDay(DateTimeOffset utc) => DateOnly.FromDateTime(utc.UtcDateTime);
}
