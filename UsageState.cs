using System.Text.Json;
using System.Globalization;

namespace CodexTraymeter;

internal sealed record BankedReset(string? Id, DateTimeOffset ExpiresAt);

internal sealed record UsageState(double? FiveHourUsed = null, double? WeeklyUsed = null, bool Stale = false,
    DateTimeOffset? FiveHourReset = null, DateTimeOffset? WeeklyReset = null)
{
    public IReadOnlyList<BankedReset>? BankedResets { get; init; }
    public IEnumerable<DateTimeOffset>? BankedResetExpirations => BankedResets?.Select(reset => reset.ExpiresAt);

    public string Tooltip(DisplayMode mode, DateTimeOffset? now = null, TimeZoneInfo? timeZone = null)
    {
        string Format(double? value) => value is null ? "unavailable" :
            $"{Math.Round(mode == DisplayMode.Remaining ? 100 - Math.Clamp(value.Value, 0, 100) : Math.Clamp(value.Value, 0, 100), MidpointRounding.AwayFromZero):0}% {(mode == DisplayMode.Remaining ? "left" : "used")}";
        var current = now ?? DateTimeOffset.UtcNow;
        string BankedTime(DateTimeOffset expiration)
        {
            long hours = (long)(expiration - current).TotalHours;
            return hours < 1 ? "<1h" : hours < 24 ? $"{hours}h" : $"{hours / 24}d {hours % 24}h";
        }
        var upcoming = BankedResetExpirations?.Where(expiration => expiration > current)
            .OrderBy(expiration => expiration).Take(2).Select(BankedTime).ToArray();
        string banked = upcoming is { Length: > 0 } ? "\nBanked: " + string.Join(", ", upcoming) : "";
        string heading = $"Codex{(Stale ? " (stale)" : "")}";
        if (FiveHourUsed is null && WeeklyUsed is null) return $"{heading} — unavailable{banked}";
        string Reset(DateTimeOffset? reset, bool weekly)
        {
            if (reset is null) return "";
            var local = TimeZoneInfo.ConvertTime(reset.Value, timeZone ?? TimeZoneInfo.Local);
            string time = local.ToString("h:mmtt", CultureInfo.InvariantCulture).ToLowerInvariant();
            double minutes = Math.Max(0, (reset.Value - current).TotalMinutes);
            long wholeMinutes = (long)Math.Ceiling(minutes);
            long hours = (long)(minutes / 60);
            string left = weekly ? $"{hours / 24}d {hours % 24}h left" : $"{wholeMinutes / 60:00}:{wholeMinutes % 60:00} left";
            string date = weekly ? local.ToString("M/d", CultureInfo.InvariantCulture) + " " : "";
            return $" - {date}{time} {left}";
        }
        string basic = $"{heading}\n5h: {Format(FiveHourUsed)}\n7d: {Format(WeeklyUsed)}{banked}";
        string detailed = $"{heading}\n5h: {Format(FiveHourUsed)}{(FiveHourUsed is null ? "" : Reset(FiveHourReset, false))}\n7d: {Format(WeeklyUsed)}{(WeeklyUsed is null ? "" : Reset(WeeklyReset, true))}{banked}";
        // Drop window timing details for extreme timestamps, preserving usage and banked expirations.
        return detailed.Length <= 127 ? detailed : basic;
    }

    // A null result means this was another bucket, not an update to normal Codex limits.
    public static UsageState? Parse(JsonElement payload)
    {
        JsonElement snapshot;
        if (payload.TryGetProperty("rateLimitsByLimitId", out var buckets) &&
            buckets.ValueKind == JsonValueKind.Object && buckets.TryGetProperty("codex", out var codex))
            snapshot = codex;
        else if (payload.TryGetProperty("rateLimits", out var legacy)) snapshot = legacy;
        else throw new JsonException("Missing rate limits.");

        if (snapshot.ValueKind != JsonValueKind.Object) throw new JsonException("Invalid snapshot.");
        if (snapshot.TryGetProperty("limitId", out var id) && id.ValueKind != JsonValueKind.Null &&
            id.GetString() is { } name && name != "codex") return null;

        double? five = null, week = null;
        DateTimeOffset? fiveReset = null, weekReset = null;
        bool hasWindowFields = false;
        foreach (string key in new[] { "primary", "secondary" })
        {
            if (!snapshot.TryGetProperty(key, out var window)) continue;
            hasWindowFields = true;
            if (window.ValueKind == JsonValueKind.Null) continue;
            if (window.ValueKind != JsonValueKind.Object) throw new JsonException("Invalid window.");
            if (!window.TryGetProperty("windowDurationMins", out var duration) || duration.ValueKind == JsonValueKind.Null) continue;
            if (!duration.TryGetInt32(out int minutes)) throw new JsonException("Invalid duration.");
            if (minutes != 300 && minutes != 10080) continue;
            if (!window.TryGetProperty("usedPercent", out var used) || !used.TryGetDouble(out double value) || !double.IsFinite(value))
                throw new JsonException("Invalid usage.");
            DateTimeOffset? reset = null;
            if (window.TryGetProperty("resetsAt", out var timestamp) && timestamp.ValueKind == JsonValueKind.Number && timestamp.TryGetInt64(out long seconds))
            {
                try { reset = DateTimeOffset.FromUnixTimeSeconds(seconds); }
                catch (ArgumentOutOfRangeException) { /* Keep valid usage even if reset is invalid. */ }
            }
            if (minutes == 300) { five = value; fiveReset = reset; }
            else { week = value; weekReset = reset; }
        }
        if (!hasWindowFields) throw new JsonException("Missing windows.");
        return new UsageState(five, week, FiveHourReset: fiveReset, WeeklyReset: weekReset)
        {
            BankedResets = ParseBankedResets(payload)
        };
    }

    private static IReadOnlyList<BankedReset>? ParseBankedResets(JsonElement payload)
    {
        // Rate-limit update notifications are sparse and omit this full-read-only detail.
        if (!payload.TryGetProperty("rateLimitResetCredits", out var summary)) return null;
        if (summary.ValueKind != JsonValueKind.Object ||
            !summary.TryGetProperty("credits", out var credits) ||
            credits.ValueKind != JsonValueKind.Array)
            return Array.Empty<BankedReset>();

        // Expirations are still useful for display when the server can't identify a credit.
        bool hasAvailable = summary.TryGetProperty("availableCount", out var count) &&
            count.ValueKind == JsonValueKind.Number && count.TryGetInt64(out long available) && available > 0;
        var resets = new List<BankedReset>();
        foreach (var credit in credits.EnumerateArray())
        {
            if (credit.ValueKind != JsonValueKind.Object ||
                !credit.TryGetProperty("resetType", out var resetType) ||
                resetType.ValueKind != JsonValueKind.String || resetType.GetString() != "codexRateLimits" ||
                !credit.TryGetProperty("status", out var status) ||
                status.ValueKind != JsonValueKind.String || status.GetString() != "available" ||
                !credit.TryGetProperty("expiresAt", out var timestamp) ||
                timestamp.ValueKind != JsonValueKind.Number || !timestamp.TryGetInt64(out long seconds))
                continue;

            string? id = hasAvailable && credit.TryGetProperty("id", out var identifier) &&
                identifier.ValueKind == JsonValueKind.String ? identifier.GetString() : null;
            try { resets.Add(new BankedReset(id, DateTimeOffset.FromUnixTimeSeconds(seconds))); }
            catch (ArgumentOutOfRangeException) { /* Ignore invalid timestamps. */ }
        }
        return resets;
    }
}
