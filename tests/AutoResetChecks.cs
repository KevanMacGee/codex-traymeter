using System.Text.Json;
using CodexTraymeter;

internal static class AutoResetChecks
{
    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public static async Task RunAsync(Action<bool, string> check, DateTimeOffset now)
    {
        var temp = Directory.CreateTempSubdirectory("TrayMeter-checks-");
        try { await RunIsolatedAsync(check, now, temp.FullName); }
        finally { temp.Delete(recursive: true); }
    }

    private static async Task RunIsolatedAsync(Action<bool, string> check, DateTimeOffset now, string folder)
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
        string Guard(string name) => Path.Combine(folder, name + ".json");
        var auto = new AutoReset(Guard("success"));
        const string read = "account/rateLimits/read";
        const string consume = "account/rateLimitResetCredit/consume";
        Task<JsonElement> Never(string method, object? _) => throw new Exception($"Unexpected request: {method}");
        async Task Skip(UsageState state, string reason) =>
            check(await auto.TryUseAsync(state, now, Never) == ResetResult.NoChange, reason);

        await Skip(usage, "Auto-use starts off");
        check(!Directory.EnumerateFileSystemEntries(folder).Any(), "Disabled auto-use writes no guard files");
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
        await Skip(usage with { FiveHourUsed = 0, WeeklyUsed = 0 }, "Both allowances at 100% remaining need no reset");
        await Skip(usage with { FiveHourUsed = 0, WeeklyUsed = null }, "A full allowance and a missing one need no reset");
        await Skip(usage with { FiveHourUsed = null, WeeklyUsed = null }, "No usage windows cannot trigger a reset");
        await Skip(usage with { FiveHourUsed = -1, WeeklyUsed = 101 }, "Out-of-range usage cannot trigger a reset");
        check(!auto.HasWarning(now), "Skipped attempts do not warn");

        JsonElement sent = default;
        Task<JsonElement> Answer(string method, object? args, string outcome)
        {
            if (method != consume) throw new Exception("Unexpected method: " + method);
            sent = JsonSerializer.SerializeToElement(args);
            return Task.FromResult(JsonSerializer.SerializeToElement(new { outcome }));
        }
        var weeklyOnly = usage with { FiveHourUsed = 0, WeeklyUsed = 1 };
        check(await auto.TryUseAsync(weeklyOnly, now, (m, p) => Answer(m, p, "reset")) == ResetResult.Applied,
            "At exactly 30 minutes, 99% weekly remaining qualifies even with a full 5-hour allowance");
        var key = sent.GetProperty("idempotencyKey").GetString();
        check(sent.GetProperty("creditId").GetString() == "soon" && Guid.TryParse(key, out _) &&
            sent.EnumerateObject().Count() == 2, "Target only the earliest unexpired ID with a UUID");
        await Skip(usage, "Suppress a delayed duplicate of the successful reset");
        check(await auto.TryUseAsync(usage with { BankedResets = [later] }, now.AddMinutes(3), Never) == ResetResult.NoChange,
            "Do not chain a second reset while usage catches up");

        var onlyLater = usage with { BankedResets = [later] };
        auto = new AutoReset(Guard("success")) { Enabled = true };
        check(await auto.TryUseAsync(onlyLater, now.AddMinutes(4), Never) == ResetResult.NoChange,
            "Restart after confirmation cannot spend a second credit when usage lags");
        check(await auto.TryUseAsync(usage, now.AddMinutes(5), Never) == ResetResult.NoChange,
            "Restart after confirmation suppresses the original credit too");
        check(await auto.TryUseAsync(onlyLater, now.AddMinutes(30), (m,p) => Answer(m,p,"reset")) == ResetResult.Applied &&
            sent.GetProperty("creditId").GetString() == "later", "A later eligible reset works after the hold");

        auto = new AutoReset(Guard("timeout")) { Enabled = true };
        var fiveOnly = usage with { FiveHourUsed = 21, WeeklyUsed = null };
        check(await auto.TryUseAsync(fiveOnly, now.AddMinutes(5), (m, p) => Answer(m, p, "nothingToReset")) == ResetResult.NoChange,
            "Inside the window, respect Codex declining a reset");
        check(auto.HasWarning(now.AddMinutes(5)) && !auto.HasWarning(soon.ExpiresAt),
            "A declined attempt warns until the targeted reset expires");
        check(await auto.TryUseAsync(fiveOnly, now.AddMinutes(6), Never) == ResetResult.NoChange, "Manual refresh does not hammer Codex");
        check(auto.HasWarning(now.AddMinutes(6)), "Waiting to retry keeps the warning");
        await auto.TryUseAsync(onlyLater, now.AddMinutes(6), Never);
        check(!auto.HasWarning(now.AddMinutes(6)), "Removing the failed reset clears its warning even with another banked");
        check(await auto.TryUseAsync(fiveOnly, now.AddMinutes(7), (m, p) => Answer(m, p, "noCredit")) == ResetResult.NoCredit,
            "Re-read after a credit disappears without falling back to another one");
        check(auto.HasWarning(now.AddMinutes(7)), "An unavailable credit warns after a redemption request");
        auto.Enabled = false;
        check(!auto.HasWarning(now.AddMinutes(7)), "Disabling auto-use hides the warning");
        auto.Enabled = true;
        await auto.TryUseAsync(onlyLater, now.AddMinutes(8), Never);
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
        check(auto.HasWarning(now.AddMinutes(10)), "An unconfirmed redemption warns");
        check(await auto.TryUseAsync(onlyLater, now.AddMinutes(13), Never) == ResetResult.NoChange,
            "Lost confirmation cannot switch credits when the first credit disappears");
        auto = new AutoReset(Guard("timeout")) { Enabled = true };
        check(await auto.TryUseAsync(onlyLater, now.AddMinutes(14), Never) == ResetResult.NoChange,
            "Lost confirmation followed by restart cannot switch credits either");
        check(await auto.TryUseAsync(fiveOnly, now.AddMinutes(15), (m, p) => Answer(m, p, "alreadyRedeemed")) == ResetResult.Applied &&
            sent.GetProperty("idempotencyKey").GetString() == key, "Recognize success after restart with the same key");

        // Simulate a crash between dispatch and response, including a first reset about to expire.
        var crashFile = Guard("inflight");
        var expiring = usage with { BankedResets = [new("private-credit-id", now.AddSeconds(20)), later] };
        auto = new AutoReset(crashFile) { Enabled = true };
        var response = new TaskCompletionSource<JsonElement>();
        var pendingUse = auto.TryUseAsync(expiring, now, (m,p) =>
        {
            check(File.Exists(crashFile) && !File.ReadAllText(crashFile).Contains("private-credit-id"),
                "Reservation is durable before dispatch and contains no raw credit ID");
            return response.Task;
        });
        var restarted = new AutoReset(crashFile) { Enabled = true };
        check(await restarted.TryUseAsync(expiring, now.AddSeconds(5), Never) == ResetResult.NoChange,
            "Restart cannot bypass the two-minute retry interval");
        check(await restarted.TryUseAsync(onlyLater, now.AddMinutes(3), Never) == ResetResult.NoChange,
            "First credit expiring does not lift the protection on another credit");
        response.SetResult(JsonSerializer.SerializeToElement(new { outcome = "reset" }));
        await pendingUse;
        check(await restarted.TryUseAsync(onlyLater, now.AddMinutes(4), Never) == ResetResult.NoChange,
            "A short-lived first credit still protects the second after success");

        File.WriteAllText(Guard("broken"), "{");
        auto = new AutoReset(Guard("broken")) { Enabled = true };
        await Skip(usage, "Unreadable guard prevents redemption");
        check(File.ReadAllText(Guard("broken")) == "{", "An unreadable guard is not discarded");
        auto = new AutoReset(Path.Combine(Guard("broken"), "unwritable.json")) { Enabled = true };
        await Skip(usage, "An unwritable guard prevents redemption");
        using (File.Open(Guard("blocked") + ".lock", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            auto = new AutoReset(Guard("blocked")) { Enabled = true };
            await Skip(usage, "Concurrent access to a locked guard prevents redemption");
            check(!auto.HasWarning(now), "A blocked guard does not report a failed request");
        }

        auto = new AutoReset(Guard("retry")) { Enabled = true };
        await auto.TryUseAsync(usage, now, (m, p) => Answer(m, p, "nothingToReset"));
        await auto.TryUseAsync(usage, now.AddMinutes(2), (m, p) => Answer(m, p, "reset"));
        check(!auto.HasWarning(now.AddMinutes(2)), "A successful retry clears the warning immediately");

        // Exercise the same full-read path as the tray, with a fake local server only.
        var clock = new TestClock(now);
        using var service = new CodexUsageService { AutoUse = new AutoReset(Guard("service")), Clock = clock };
        var calls = new List<string>();
        var expiresAt = now.AddMinutes(12).ToUnixTimeSeconds();
        object Credit(string id, string status = "available", string resetType = "codexRateLimits") =>
            new { id, status, resetType, expiresAt };
        var snapshot = new { primary = new { windowDurationMins = 300, usedPercent = 20 } };
        JsonElement Response(int availableCount, params object[] credits) => JsonSerializer.SerializeToElement(new
        {
            rateLimits = snapshot,
            rateLimitResetCredits = new { availableCount, credits }
        });
        JsonElement Usage(int five, int week, params object[] credits) => JsonSerializer.SerializeToElement(new
        {
            rateLimits = new
            {
                primary = new { windowDurationMins = 300, usedPercent = five },
                secondary = new { windowDurationMins = 10080, usedPercent = week }
            },
            rateLimitResetCredits = new { availableCount = credits.Length, credits }
        });
        var pending = Response(1, Credit("used", "redeemed"), Credit("other", resetType: "unknown"), Credit("pending"));
        var current = pending;
        var followUp = Response(0);
        string outcome = "reset";
        Task<JsonElement> Server(string method, object? args)
        {
            calls.Add(method);
            if (method == read && args is null) return Task.FromResult(current);
            current = followUp;
            return Answer(method, args, outcome);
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
            "At exactly 80% left on the 5-hour allowance alone, redeem once and refresh without recursion");
        check(service.PollDelay == TimeSpan.FromSeconds(5) && latest is { FiveHourUsed: 20, Stale: true },
            "A disappearing credit with unchanged usage needs a quick refresh and a stale label");
        clock.Now += service.PollDelay;
        current = Usage(0, 0);
        await service.RefreshUsageAsync(Server);
        check(calls.SequenceEqual([read, consume, read, read]) && latest is { FiveHourUsed: 0, Stale: false } &&
            latest.Tooltip(DisplayMode.Remaining).Contains("5h: 100% left") && service.PollDelay == TimeSpan.FromMinutes(2),
            "A read-only retry updates the tooltip and restores normal polling as soon as usage catches up");

        async Task<CodexUsageService> SimulateReset(string name, string result, JsonElement after)
        {
            var simulated = new CodexUsageService { AutoUse = new AutoReset(Guard(name)) { Enabled = true }, Clock = clock };
            simulated.Changed += state => latest = state;
            calls.Clear();
            current = Usage(28, 63, Credit(name));
            outcome = result;
            followUp = after;
            await simulated.RefreshUsageAsync(Server);
            return simulated;
        }

        using var immediate = await SimulateReset("immediate", "reset", Usage(0, 0));
        check(calls.SequenceEqual([read, consume, read]) && latest is { FiveHourUsed: 0, WeeklyUsed: 0, Stale: false } &&
            immediate.PollDelay == TimeSpan.FromMinutes(2), "Updated percentages on the first read require no extra polling");

        using var partial = await SimulateReset("partial", "alreadyRedeemed", Usage(0, 63));
        check(latest is { FiveHourUsed: 0, WeeklyUsed: 63, Stale: true } && partial.PollDelay == TimeSpan.FromSeconds(5),
            "A confirmed retry waits for the weekly allowance even if the 5-hour allowance has updated");
        clock.Now += partial.PollDelay;
        current = Usage(1, 2, Credit("second"));
        await partial.RefreshUsageAsync(Server);
        check(calls.SequenceEqual([read, consume, read, read]) && latest is { FiveHourUsed: 1, WeeklyUsed: 2, Stale: false } &&
            partial.PollDelay == TimeSpan.FromMinutes(2), "Show actual usage after a reset without assuming 100% or using another credit");

        using var missing = await SimulateReset("missing", "noCredit", Usage(28, 63));
        check(calls.SequenceEqual([read, consume, read]) && latest is { Stale: false } &&
            missing.PollDelay == TimeSpan.FromMinutes(2), "An unavailable credit gets one follow-up without fast polling");

        using var delayed = await SimulateReset("delayed", "reset", Usage(28, 63, Credit("delayed")));
        var start = clock.Now;
        for (int i = 0; i < 6; i++)
        {
            clock.Now += delayed.PollDelay;
            await delayed.RefreshUsageAsync(Server);
        }
        check(clock.Now - start == TimeSpan.FromSeconds(30) && delayed.PollDelay == TimeSpan.FromMinutes(2) &&
            calls.Count(m => m == consume) == 1 && calls.Count(m => m == read) == 8,
            "Persistently unchanged usage returns to normal polling after 30 seconds with one redemption");
    }
}
