using System.Text.Json;

namespace CodexTraymeter;

internal sealed record UsageState(double? FiveHourUsed = null, double? WeeklyUsed = null, bool Stale = false)
{
    public string Tooltip(DisplayMode mode)
    {
        if (FiveHourUsed is null && WeeklyUsed is null) return "Codex Usage — unavailable";
        string Format(double? value) => value is null ? "unavailable" :
            $"{Math.Round(mode == DisplayMode.Remaining ? 100 - Math.Clamp(value.Value, 0, 100) : Math.Clamp(value.Value, 0, 100), MidpointRounding.AwayFromZero):0}% {(mode == DisplayMode.Remaining ? "remaining" : "used")}";
        return $"Codex Usage{(Stale ? " (stale)" : "")}\n5h: {Format(FiveHourUsed)}\n7d: {Format(WeeklyUsed)}";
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
            if (minutes == 300) five = value;
            else week = value;
        }
        if (!hasWindowFields) throw new JsonException("Missing windows.");
        return new UsageState(five, week);
    }
}
