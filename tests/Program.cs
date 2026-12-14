using System.Text.Json;
using CodexTraymeter;
using System.Diagnostics;
using System.Reflection;

static UsageState? Parse(string json)
{
    using var doc = JsonDocument.Parse(json);
    return UsageState.Parse(doc.RootElement);
}
static void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    Console.WriteLine($"PASS: {name}");
}

var swapped = Parse("""{"rateLimits":{"limitId":"codex","primary":{"windowDurationMins":10080,"usedPercent":71},"secondary":{"windowDurationMins":300,"usedPercent":34}}}""")!;
Check(swapped.FiveHourUsed == 34 && swapped.WeeklyUsed == 71, "Identify windows by duration, not position");
Check(swapped.Tooltip(DisplayMode.Remaining) == "Codex\n5h: 66% left\n7d: 29% left", "Remaining tooltip");
Check(swapped.Tooltip(DisplayMode.Used).Contains("5h: 34% used"), "Used tooltip");
var missing = Parse("""{"rateLimits":{"primary":null,"secondary":{"windowDurationMins":10080,"usedPercent":71}}}""")!;
Check(missing.Tooltip(DisplayMode.Remaining).Contains("5h: unavailable"), "Missing window");
Check(new UsageState(-20, 120).Tooltip(DisplayMode.Remaining).Contains("5h: 100% left\n7d: 0% left"), "Clamp percentages");
Check(new UsageState(33.5, 70.6).Tooltip(DisplayMode.Used).Contains("5h: 34% used\n7d: 71% used"), "Round percentages");
Check(Parse("""{"rateLimits":{"limitId":"other","primary":null,"secondary":null}}""") is null, "Ignore other buckets");
var bucket = Parse("""{"rateLimits":{"limitId":"other"},"rateLimitsByLimitId":{"codex":{"primary":{"windowDurationMins":300,"usedPercent":10},"secondary":null}}}""");
Check(bucket?.FiveHourUsed == 10, "Prefer codex keyed bucket");
Check(Parse("""{"rateLimits":{"primary":{"windowDurationMins":null,"usedPercent":90},"secondary":null}}""")?.FiveHourUsed is null, "Do not guess unknown duration");
bool malformed = false;
try { Parse("""{"rateLimits":{"primary":{"windowDurationMins":300,"usedPercent":"bad"}}}"""); }
catch { malformed = true; }
Check(malformed, "Reject malformed data");
Check((swapped with { Stale = true }).Tooltip(DisplayMode.Remaining).Contains("(stale)"), "Stale tooltip preserves values");
Check(new UsageState().Tooltip(DisplayMode.Remaining) == "Codex — unavailable", "Initial unavailable state");
Check(new UsageState(100, 100, true).Tooltip(DisplayMode.Remaining).Length <= 127, "Native tooltip length");

var clock = new DateTimeOffset(2026, 10, 12, 19, 11, 0, TimeSpan.Zero);
var resets = new UsageState(34, 71, FiveHourReset: clock.AddHours(3).AddMinutes(35),
    WeeklyReset: new DateTimeOffset(2026, 10, 14, 8, 58, 0, TimeSpan.Zero));
Check(resets.Tooltip(DisplayMode.Remaining, clock, TimeZoneInfo.Utc) ==
    "Codex\n5h: 66% left - 10:46pm 03:35 left\n7d: 29% left - 10/14 8:58am 1d 13h left", "Reset times and countdowns");
Check(resets.Tooltip(DisplayMode.Used, clock.AddMinutes(1), TimeZoneInfo.Utc).Contains("34% used - 10:46pm 03:34 left"), "Countdown advances in used mode");
Check(resets.Tooltip(DisplayMode.Remaining, clock.AddDays(5), TimeZoneInfo.Utc).Contains("00:00 left") &&
    resets.Tooltip(DisplayMode.Remaining, clock.AddDays(5), TimeZoneInfo.Utc).Contains("0d 0h left"), "Elapsed countdowns never negative");
var zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(-4), "test", "test");
Check(resets.Tooltip(DisplayMode.Remaining, clock, zone).Contains("6:46pm 03:35 left"), "Local time conversion does not change countdown");
Check(resets.Tooltip(DisplayMode.Remaining, clock.AddSeconds(1), TimeZoneInfo.Utc).Contains("03:35 left"), "Partial minutes round up");
var parsedReset = Parse("""{"rateLimits":{"primary":{"windowDurationMins":10080,"usedPercent":71,"resetsAt":1791907080},"secondary":{"windowDurationMins":300,"usedPercent":34,"resetsAt":1791845160}}}""")!;
Check(parsedReset.FiveHourReset?.ToUnixTimeSeconds() == 1791845160 && parsedReset.WeeklyReset?.ToUnixTimeSeconds() == 1791907080, "Reset timestamps follow duration-matched windows");
var invalidReset = Parse("""{"rateLimits":{"primary":{"windowDurationMins":300,"usedPercent":34,"resetsAt":9223372036854775807},"secondary":{"windowDurationMins":10080,"usedPercent":71,"resetsAt":"bad"}}}""")!;
Check(invalidReset.FiveHourUsed == 34 && invalidReset.WeeklyUsed == 71 && invalidReset.FiveHourReset is null && invalidReset.WeeklyReset is null, "Invalid reset timestamps preserve usage");
Check((resets with { Stale = true, FiveHourUsed = 0, WeeklyUsed = 0 }).Tooltip(DisplayMode.Remaining, clock, TimeZoneInfo.Utc).Length <= 127, "Full stale tooltip fits Windows limit");
Check((resets with { FiveHourReset = DateTimeOffset.MaxValue, WeeklyReset = DateTimeOffset.MaxValue }).Tooltip(DisplayMode.Remaining, clock, TimeZoneInfo.Utc).Length <= 127, "Extreme timestamps fit Windows limit");

static BankedReset[] Expirations(params DateTimeOffset[] times) =>
    times.Select(time => new BankedReset(null, time)).ToArray();

var hover = resets with
{
    BankedResets = Expirations(clock.AddDays(5), clock.AddDays(1).AddHours(6).AddMinutes(57),
        clock.AddHours(3).AddMinutes(2), clock, clock.AddHours(-1))
};
Check(hover.Tooltip(DisplayMode.Remaining, clock, TimeZoneInfo.Utc).EndsWith("\nBanked: 3h, 1d 6h"),
    "Show only the next two unexpired banked resets in order, with whole hours");
Check((hover with { BankedResets = Expirations(clock.AddHours(3).AddMinutes(57)) })
    .Tooltip(DisplayMode.Used, clock, TimeZoneInfo.Utc).EndsWith("\nBanked: 3h"), "Banked hours round down in used mode too");
Check((hover with { BankedResets = Expirations(clock.AddMinutes(59), clock.AddHours(1)) })
    .Tooltip(DisplayMode.Remaining, clock, TimeZoneInfo.Utc).EndsWith("\nBanked: <1h, 1h"), "Banked sub-hour and exact-hour formatting");
Check(!((hover with { BankedResets = Expirations(clock, clock.AddHours(-1)) })
    .Tooltip(DisplayMode.Remaining, clock, TimeZoneInfo.Utc).Contains("Banked:")), "Hide banked line when all known expirations have passed");
Check(!swapped.Tooltip(DisplayMode.Remaining).Contains("Banked:"), "Hide banked line when expiration data is unavailable");
var longest = hover with { Stale = true, FiveHourUsed = 0, WeeklyUsed = 0,
    FiveHourReset = new DateTimeOffset(2026, 10, 12, 23, 59, 0, TimeSpan.Zero),
    WeeklyReset = new DateTimeOffset(2026, 10, 19, 23, 59, 0, TimeSpan.Zero),
    BankedResets = Expirations(clock.AddDays(29).AddHours(23), clock.AddDays(29).AddHours(23)) };
string fullHover = longest.Tooltip(DisplayMode.Remaining, clock, TimeZoneInfo.Utc);
Check(fullHover.Length <= 127 && fullHover.Contains("04:48 left") && fullHover.Contains("10/19 11:59pm 7d 4h left") &&
    fullHover.EndsWith("Banked: 29d 23h, 29d 23h"), "Long stale tooltip retains all details within Windows limit");
var extreme = longest with { FiveHourReset = DateTimeOffset.MaxValue, WeeklyReset = DateTimeOffset.MaxValue,
    BankedResets = Expirations(DateTimeOffset.MaxValue, DateTimeOffset.MaxValue) };
string fallback = extreme.Tooltip(DisplayMode.Remaining, clock, TimeZoneInfo.Utc);
Check(fallback.Length <= 127 && fallback.Contains("5h: 100% left\n7d: 100% left\nBanked:"),
    "Extreme timestamps fall back without losing usage or banked expirations");
Check((new UsageState { BankedResets = Expirations(clock.AddMinutes(30)) })
    .Tooltip(DisplayMode.Remaining, clock, TimeZoneInfo.Utc) == "Codex — unavailable\nBanked: <1h",
    "Known banked expirations remain visible when window usage is unavailable");

Check(ResetIconState.Select(null, clock) == ResetIconColor.Normal, "No banked reset uses normal icon");
Check(ResetIconState.Select(Array.Empty<DateTimeOffset>(), clock) == ResetIconColor.Normal, "No available banked resets use normal icon");
Check(ResetIconState.Select(new[] { clock.AddHours(12).AddTicks(1) }, clock) == ResetIconColor.Normal, "More than 12 hours uses normal icon");
Check(ResetIconState.Select(new[] { clock.AddHours(12) }, clock) == ResetIconColor.Green, "Exactly 12 hours uses green icon");
Check(ResetIconState.Select(new[] { clock.AddHours(4) }, clock) == ResetIconColor.Green, "Four hours uses green icon");
Check(ResetIconState.Select(new[] { clock.AddHours(3) }, clock) == ResetIconColor.Yellow, "Exactly 3 hours uses yellow icon");
Check(ResetIconState.Select(new[] { clock.AddHours(2).AddMinutes(59) }, clock) == ResetIconColor.Yellow, "Under 3 hours uses yellow icon");
Check(ResetIconState.Select(new[] { clock.AddHours(1) }, clock) == ResetIconColor.Red, "Exactly 1 hour uses red icon");
Check(ResetIconState.Select(new[] { clock.AddMinutes(59) }, clock) == ResetIconColor.Red, "Under 1 hour uses red icon");
Check(ResetIconState.Select(new[] { clock.AddHours(5), clock.AddHours(2), clock.AddHours(14) }, clock) == ResetIconColor.Yellow,
    "Use earliest available reset when multiple exist");
Check(ResetIconState.Select(new[] { clock.AddHours(-1), clock.AddHours(14) }, clock) == ResetIconColor.Normal,
    "Ignore expired banked resets");
Check(ResetIconState.Select(new[] { clock.AddHours(-1) }, clock) == ResetIconColor.Normal,
    "Expired reset does not keep icon red");
Check(ResetIconState.Select(new[] { clock }, clock) == ResetIconColor.Normal,
    "Reset expiring at the current time is inactive");

var bankedJson = JsonSerializer.Serialize(new
{
    rateLimits = new { primary = new { windowDurationMins = 300, usedPercent = 34 } },
    rateLimitResetCredits = new
    {
        availableCount = 4,
        credits = new[]
        {
            new { id = "later", resetType = "codexRateLimits", status = "available", expiresAt = (long?)clock.AddHours(4).ToUnixTimeSeconds() },
            new { id = "soon", resetType = "codexRateLimits", status = "available", expiresAt = (long?)clock.AddHours(2).ToUnixTimeSeconds() },
            new { id = "redeemed", resetType = "codexRateLimits", status = "redeemed", expiresAt = (long?)clock.AddMinutes(30).ToUnixTimeSeconds() },
            new { id = "other-type", resetType = "unknown", status = "available", expiresAt = (long?)clock.AddMinutes(10).ToUnixTimeSeconds() },
            new { id = "no-expiry", resetType = "codexRateLimits", status = "available", expiresAt = (long?)null }
        }
    }
});
var bankedResets = Parse(bankedJson)!;
Check(bankedResets.BankedResets?.Count == 2, "Parse only available Codex reset expirations");
Check(ResetIconState.Select(bankedResets.BankedResetExpirations, clock) == ResetIconColor.Yellow,
    "Select the soonest parsed banked reset expiration");
var noExpiry = Parse("""{"rateLimits":{"primary":{"windowDurationMins":300,"usedPercent":34}},"rateLimitResetCredits":{"availableCount":1,"credits":[{"id":"no-expiry","resetType":"codexRateLimits","status":"available","expiresAt":null}]}}""")!;
Check(noExpiry.BankedResets?.Count == 0 &&
    ResetIconState.Select(noExpiry.BankedResetExpirations, clock) == ResetIconColor.Normal,
    "Missing banked reset expiration uses normal icon");
var staleBankedResets = bankedResets with { Stale = true };
Check(ResetIconState.Select(staleBankedResets.BankedResetExpirations, clock) == ResetIconColor.Yellow,
    "Stale usage refresh preserves the last known banked reset expiration");

await AutoResetChecks.RunAsync(Check, clock);

if (args.Contains("--live"))
{
    using var service = new CodexUsageService();
    UsageState? latest = null;
    service.Changed += value => latest = value;
    await service.RefreshAsync();
    Check(latest is { Stale: false, FiveHourUsed: not null, WeeklyUsed: not null }, "Installed Codex handshake and usage read");
    Process Child()
    {
        var connection = typeof(CodexUsageService).GetField("connection", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service)!;
        return (Process)connection.GetType().GetField("process", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(connection)!;
    }
    int firstPid = Child().Id;
    await service.RefreshAsync();
    Check(latest is { Stale: false }, "Second read on persistent connection");
    Check(Child().Id == firstPid, "Same app-server process reused");
    var previous = latest;
    Child().Kill(entireProcessTree: true);
    for (int i = 0; i < 50 && latest?.Stale != true; i++) await Task.Delay(100);
    Check(latest is { Stale: true } && latest.FiveHourUsed == previous!.FiveHourUsed, "Unexpected exit preserves reading as stale");
    await service.RefreshAsync();
    Check(latest is { Stale: false } && Child().Id != firstPid, "Next refresh restarts app-server and recovers");
    Console.WriteLine(latest!.Tooltip(DisplayMode.Remaining));
    int finalPid = Child().Id;
    service.Dispose();
    bool childExited;
    try { using var child = Process.GetProcessById(finalPid); childExited = child.HasExited; }
    catch (ArgumentException) { childExited = true; }
    Check(childExited, "Disposal terminates owned app-server");
}
