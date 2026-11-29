namespace TimeKeeper.Core;

// Horloge abstraite (AD-5). Le domaine ne touche jamais DateTime.Now directement.
// L'implémentation Windows dans Platform.Windows utilise TickCount64 pour monotone.
public interface IClock
{
    DateTimeOffset UtcNow { get; }
    long MonotonicTicks { get; }        // ticks monotones (ms depuis boot)
    int MonotonicTicksPerSecond { get; } // 1000 sur Windows
}
