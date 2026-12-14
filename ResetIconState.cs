namespace CodexTraymeter;

internal enum ResetIconColor
{
    Normal,
    Green,
    Yellow,
    Red,
    Warning
}

internal static class ResetIconState
{
    public static ResetIconColor Select(IEnumerable<DateTimeOffset>? expirations, DateTimeOffset now)
    {
        if (expirations is null) return ResetIconColor.Normal;

        DateTimeOffset? earliest = null;
        foreach (var expiration in expirations)
        {
            if (expiration <= now) continue;
            if (earliest is null || expiration < earliest.Value) earliest = expiration;
        }

        if (earliest is null) return ResetIconColor.Normal;
        TimeSpan remaining = earliest.Value - now;
        if (remaining <= TimeSpan.FromHours(1)) return ResetIconColor.Red;
        if (remaining <= TimeSpan.FromHours(3)) return ResetIconColor.Yellow;
        if (remaining <= TimeSpan.FromHours(12)) return ResetIconColor.Green;
        return ResetIconColor.Normal;
    }
}
