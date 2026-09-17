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
Check(swapped.Tooltip(DisplayMode.Remaining) == "Codex Usage\n5h: 66% remaining\n7d: 29% remaining", "Remaining tooltip");
Check(swapped.Tooltip(DisplayMode.Used).Contains("5h: 34% used"), "Used tooltip");
var missing = Parse("""{"rateLimits":{"primary":null,"secondary":{"windowDurationMins":10080,"usedPercent":71}}}""")!;
Check(missing.Tooltip(DisplayMode.Remaining).Contains("5h: unavailable"), "Missing window");
Check(new UsageState(-20, 120).Tooltip(DisplayMode.Remaining).Contains("5h: 100% remaining\n7d: 0% remaining"), "Clamp percentages");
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
Check(new UsageState().Tooltip(DisplayMode.Remaining) == "Codex Usage — unavailable", "Initial unavailable state");
Check(new UsageState(100, 100, true).Tooltip(DisplayMode.Remaining).Length <= 127, "Native tooltip length");

var clock = new DateTimeOffset(2026, 10, 12, 19, 11, 0, TimeSpan.Zero);
var resets = new UsageState(34, 71, FiveHourReset: clock.AddHours(3).AddMinutes(35),
    WeeklyReset: new DateTimeOffset(2026, 10, 14, 8, 58, 0, TimeSpan.Zero));
Check(resets.Tooltip(DisplayMode.Remaining, clock, TimeZoneInfo.Utc) ==
    "Codex Usage\n5h: 66% remaining - 10:46pm 03:35 left\n7d: 29% remaining - Oct 14 8:58am 1d 13hrs left", "Reset times and countdowns");
Check(resets.Tooltip(DisplayMode.Used, clock.AddMinutes(1), TimeZoneInfo.Utc).Contains("34% used - 10:46pm 03:34 left"), "Countdown advances in used mode");
Check(resets.Tooltip(DisplayMode.Remaining, clock.AddDays(5), TimeZoneInfo.Utc).Contains("00:00 left") &&
    resets.Tooltip(DisplayMode.Remaining, clock.AddDays(5), TimeZoneInfo.Utc).Contains("0d 0hrs left"), "Elapsed countdowns never negative");
var zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(-4), "test", "test");
Check(resets.Tooltip(DisplayMode.Remaining, clock, zone).Contains("6:46pm 03:35 left"), "Local time conversion does not change countdown");
Check(resets.Tooltip(DisplayMode.Remaining, clock.AddSeconds(1), TimeZoneInfo.Utc).Contains("03:35 left"), "Partial minutes round up");
var parsedReset = Parse("""{"rateLimits":{"primary":{"windowDurationMins":10080,"usedPercent":71,"resetsAt":1791907080},"secondary":{"windowDurationMins":300,"usedPercent":34,"resetsAt":1791845160}}}""")!;
Check(parsedReset.FiveHourReset?.ToUnixTimeSeconds() == 1791845160 && parsedReset.WeeklyReset?.ToUnixTimeSeconds() == 1791907080, "Reset timestamps follow duration-matched windows");
var invalidReset = Parse("""{"rateLimits":{"primary":{"windowDurationMins":300,"usedPercent":34,"resetsAt":9223372036854775807},"secondary":{"windowDurationMins":10080,"usedPercent":71,"resetsAt":"bad"}}}""")!;
Check(invalidReset.FiveHourUsed == 34 && invalidReset.WeeklyUsed == 71 && invalidReset.FiveHourReset is null && invalidReset.WeeklyReset is null, "Invalid reset timestamps preserve usage");
Check((resets with { Stale = true, FiveHourUsed = 0, WeeklyUsed = 0 }).Tooltip(DisplayMode.Remaining, clock, TimeZoneInfo.Utc).Length <= 127, "Full stale tooltip fits Windows limit");
Check((resets with { FiveHourReset = DateTimeOffset.MaxValue, WeeklyReset = DateTimeOffset.MaxValue }).Tooltip(DisplayMode.Remaining, clock, TimeZoneInfo.Utc).Length <= 127, "Extreme timestamps fit Windows limit");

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
