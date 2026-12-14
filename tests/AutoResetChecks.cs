using System.Text.Json;
using CodexTraymeter;

internal static class AutoResetChecks
{
    public static async Task RunAsync(Action<bool, string> check, DateTimeOffset now)
    {
        var legacy = Settings.Parse("""{"display":"Used"}""");
        check(legacy == new Settings(DisplayMode.Used, false), "Existing settings keep display and default auto-use to off");
        check(!Settings.Parse("""{"display":"Remaining","autoUseBankedReset":"true"}""").AutoUseBankedReset,
            "Only an explicit boolean true enables auto-use");
        var enabled = legacy with { AutoUseBankedReset = true };
        check(Settings.Parse(enabled.Serialize()) == enabled, "Save and restore both settings together");

        var soon = new BankedReset("soon", now.AddMinutes(30));
        var later = new BankedReset("later", now.AddMinutes(31));
        var usage = new UsageState(10, 71) { BankedResets = [later, soon, new("old", now)] };
        var auto = new AutoReset();
        const string read = "account/rateLimits/read";
        const string consume = "account/rateLimitResetCredit/consume";
        Task<JsonElement> Never(string method, object? _) => throw new Exception($"Unexpected request: {method}");
        async Task Skip(UsageState state, string reason) =>
            check(!await auto.TryUseAsync(state, now, Never), reason);

        await Skip(usage, "Auto-use starts off");
        check(auto.PollDelay(usage, now) == TimeSpan.FromMinutes(2), "Keep the normal timer while disabled");
        auto.Enabled = true;
        check(auto.PollDelay(usage, now.AddSeconds(-1)) == TimeSpan.FromSeconds(1),
            "Advance next read to the 30-minute boundary");
        await Skip(usage with { BankedResets = [later] }, "Never redeem early");
        await Skip(usage with { BankedResets = [soon with { ExpiresAt = now }] }, "Never redeem at or past expiry");
        await Skip(usage with { Stale = true }, "Stale readings cannot trigger a reset");
        await Skip(usage with { BankedResets = null }, "No details cannot trigger a reset");
        await Skip(usage with { BankedResets = [soon with { Id = " " }] }, "No implicit server-selected credit");
        await Skip(usage with { BankedResets = [soon, soon] }, "Ignore ambiguous credit IDs");
        await Skip(usage with { FiveHourUsed = 20, WeeklyUsed = 20 }, "Exactly 80% remaining is ineligible");
        await Skip(usage with { FiveHourUsed = null, WeeklyUsed = null }, "No usage windows cannot trigger a reset");
        await Skip(usage with { WeeklyUsed = 101 }, "Invalid percentage cannot trigger a reset");

        JsonElement sent = default;
        Task<JsonElement> Answer(string method, object? args, string outcome)
        {
            if (method != consume) throw new Exception("Unexpected method: " + method);
            sent = JsonSerializer.SerializeToElement(args);
            return Task.FromResult(JsonSerializer.SerializeToElement(new { outcome }));
        }
        check(await auto.TryUseAsync(usage, now, (m, p) => Answer(m, p, "reset")),
            "At exactly 30 minutes, weekly usage alone qualifies");
        var key = sent.GetProperty("idempotencyKey").GetString();
        check(sent.GetProperty("creditId").GetString() == "soon" && Guid.TryParse(key, out _) &&
            sent.EnumerateObject().Count() == 2, "Target only the earliest unexpired ID with a UUID");
        await Skip(usage, "Suppress a delayed duplicate of the successful reset");
        check(!await auto.TryUseAsync(usage with { BankedResets = [later] }, now.AddMinutes(3), Never),
            "Do not chain a second reset while usage catches up");

        auto = new AutoReset { Enabled = true };
        var fiveOnly = usage with { FiveHourUsed = 21, WeeklyUsed = null };
        check(!await auto.TryUseAsync(fiveOnly, now.AddMinutes(5), (m, p) => Answer(m, p, "nothingToReset")),
            "Inside the window, respect Codex declining a reset");
        check(!await auto.TryUseAsync(fiveOnly, now.AddMinutes(6), Never), "Manual refresh does not hammer Codex");
        check(await auto.TryUseAsync(fiveOnly, now.AddMinutes(7), (m, p) => Answer(m, p, "noCredit")),
            "Re-read after a credit disappears without falling back to another one");
        bool timedOut = false;
        try
        {
            await auto.TryUseAsync(fiveOnly, now.AddMinutes(10), (m, p) =>
            {
                _ = Answer(m, p, "reset");
                throw new TimeoutException();
            });
        }
        catch (TimeoutException) { timedOut = true; }
        check(timedOut && sent.GetProperty("idempotencyKey").GetString() == key, "Timed-out request retains its key");
        auto = new AutoReset { Enabled = true };
        check(await auto.TryUseAsync(fiveOnly, now.AddMinutes(11), (m, p) => Answer(m, p, "alreadyRedeemed")) &&
            sent.GetProperty("idempotencyKey").GetString() == key, "Recognize success after restart with the same key");

        // Exercise the same full-read path as the tray, with a fake local server only.
        using var service = new CodexUsageService();
        var calls = new List<string>();
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(12).ToUnixTimeSeconds();
        object Credit(string id, string status = "available", string resetType = "codexRateLimits") =>
            new { id, status, resetType, expiresAt };
        var snapshot = new { primary = new { windowDurationMins = 300, usedPercent = 56 } };
        JsonElement Response(int availableCount, params object[] credits) => JsonSerializer.SerializeToElement(new
        {
            rateLimits = snapshot,
            rateLimitResetCredits = new { availableCount, credits }
        });
        var pending = Response(1, Credit("used", "redeemed"), Credit("other", resetType: "unknown"), Credit("pending"));
        var current = pending;
        Task<JsonElement> Server(string method, object? args)
        {
            calls.Add(method);
            if (method == read && args is null) return Task.FromResult(current);
            current = Response(0);
            return Answer(method, args, "reset");
        }
        UsageState? latest = null;
        service.Changed += state => latest = state;
        await service.RefreshUsageAsync(Server);
        check(calls.SequenceEqual([read]) && latest?.BankedResets?.Count == 1, "Disabled service is strictly read-only");
        service.AutoUse.Enabled = true;
        current = JsonSerializer.SerializeToElement(new { rateLimits = snapshot });
        await service.RefreshUsageAsync(Server);
        current = Response(0, Credit("inconsistent"));
        await service.RefreshUsageAsync(Server);
        check(calls.SequenceEqual([read, read, read]), "Never spend from cached or inconsistent credit details");
        var waiting = new TaskCompletionSource<JsonElement>();
        var reading = service.RefreshUsageAsync((m, _) => m == read ? waiting.Task : Never(m, null));
        service.AutoUse.Enabled = false;
        waiting.SetResult(pending);
        await reading;
        check(latest?.BankedResets?.Count == 1, "Turning off during a read prevents redemption");
        service.AutoUse.Enabled = true;
        calls.Clear();
        current = pending;
        await service.RefreshUsageAsync(Server);
        check(calls.SequenceEqual([read, consume, read]) && sent.GetProperty("creditId").GetString() == "pending" &&
            sent.GetProperty("idempotencyKey").GetString() != key && latest?.BankedResets?.Count == 0,
            "One targeted redemption after wake or startup, then refresh the display without recursion");
    }
}
