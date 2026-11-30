namespace CbmrWebAdmin.WebPortal.Components.Dialogs;

public sealed record ExpirySelection
{
    public enum Timing
    {
        Duration,
        EndTime,
        Permanent
    }

    public enum DurationUnit
    {
        Minutes = 1,
        Hours = 60,
        Days = 1440
    }

    public Timing Mode { get; init; }
    public int? Amount { get; init; }
    public DurationUnit Unit { get; init; } = DurationUnit.Hours;
    public DateOnly? Date { get; init; }
    public TimeOnly? Time { get; init; }

    public bool IsComplete => Mode switch
    {
        Timing.Duration => Amount is > 0,
        Timing.EndTime => Date is not null && Time is not null,
        Timing.Permanent => true,
        _ => false
    };

    public bool TryGetExpiryUtc(BrowserTimeZone? timeZone, out DateTime? expiryUtc)
    {
        expiryUtc = null;
        if (!IsComplete) return false;

        if (Mode == Timing.Permanent) return true;
        if (Mode == Timing.EndTime)
        {
            expiryUtc = timeZone?.ToFutureUtc(Date!.Value, Time!.Value);
            return expiryUtc is not null;
        }

        DateTime now = DateTime.UtcNow;
        long minutes = (long)Amount!.Value * (int)Unit;
        if (minutes > (DateTime.MaxValue - now).Ticks / TimeSpan.TicksPerMinute) return false;
        expiryUtc = now.AddTicks(minutes * TimeSpan.TicksPerMinute);
        return true;
    }
}
