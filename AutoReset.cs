using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodexTraymeter;

internal enum ResetResult { NoChange, Applied, NoCredit }

internal sealed class AutoReset(string guardPath)
{
    private static readonly TimeSpan LeadTime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan HoldAfterAttempt = TimeSpan.FromMinutes(30);
    private sealed record Attempt(Guid Key, DateTimeOffset StartedUtc,
        [property: System.Text.Json.Serialization.JsonRequired] bool Confirmed);
    private BankedReset? failedReset;

    public bool Enabled { get; set; }
    public string? LastResult { get; private set; }
    public bool HasWarning(DateTimeOffset now) => Enabled && failedReset?.ExpiresAt > now;

    // Cached times can bring a read forward, but only a fresh full read can spend a credit.
    public TimeSpan PollDelay(UsageState state, DateTimeOffset now)
    {
        if (!Enabled || state.BankedResets is null) return PollInterval;
        var delay = PollInterval;
        foreach (var credit in state.BankedResets)
        {
            var untilDue = credit.ExpiresAt - now - LeadTime;
            if (untilDue > TimeSpan.Zero && untilDue < delay) delay = untilDue;
        }
        return delay;
    }

    // Called under the service's refresh gate. Only a confirmed reset should change usage.
    public async Task<ResetResult> TryUseAsync(UsageState fresh, DateTimeOffset now,
        Func<string, object?, Task<JsonElement>> request)
    {
        if (!Enabled || fresh.Stale || fresh.BankedResets is not { } credits) return ResetResult.NoChange;

        // A later full read can show that the user handled the reset manually.
        if (failedReset is { } failed && !credits.Any(c => c.Id == failed.Id)) failedReset = null;
        if (credits.Count == 0) return ResetResult.NoChange;

        var target = credits.Where(c => c.ExpiresAt > now).MinBy(c => c.ExpiresAt);
        if (target is null || target.ExpiresAt - now > LeadTime || string.IsNullOrWhiteSpace(target.Id) ||
            credits.Count(c => c.Id == target.Id) != 1) return ResetResult.NoChange;

        // Our final 30 minutes fall within Codex's 48-hour exception. Any usage in either window is enough to try.
        static bool HasUsage(double? usedPercent) => usedPercent is > 0 and <= 100;
        if (!HasUsage(fresh.FiveHourUsed) && !HasUsage(fresh.WeeklyUsed)) return ResetResult.NoChange;

        // Persist the reservation BEFORE sending. A disconnect can hide a successful reset.
        var attempt = new Attempt(AttemptKey(target.Id), now, false);
        if (!TryRecord(attempt)) return ResetResult.NoChange;

        // Never omit creditId. Otherwise Codex can select a different, longer-lived reset.
        string time = now.ToLocalTime().ToString("g");
        LastResult = "Checking whether Codex applied the reset…";
        try
        {
            var result = await request("account/rateLimitResetCredit/consume", new
            {
                creditId = target.Id,
                idempotencyKey = attempt.Key.ToString()
            });
            switch (result.GetProperty("outcome").GetString())
            {
                case "reset":
                case "alreadyRedeemed":
                    failedReset = null;
                    LastResult = TryRecord(attempt with { Confirmed = true })
                        ? $"{time} — Banked reset applied."
                        : $"{time} — Reset applied. Could not save confirmation.";
                    return ResetResult.Applied;
                case "noCredit":
                    failedReset = target;
                    LastResult = $"{time} — The selected reset is no longer available.";
                    return ResetResult.NoCredit;
                case "nothingToReset":
                    failedReset = target;
                    LastResult = $"{time} — Codex reported no eligible usage window.";
                    return ResetResult.NoChange;
                default:
                    throw new JsonException("Unknown banked reset outcome.");
            }
        }
        catch
        {
            failedReset = target;
            LastResult = $"{time} — Reset unconfirmed. Check Usage history in Codex.";
            throw;
        }
    }

    // Serialize the check and write across processes sharing a Windows profile.
    // Keep the previous file intact until the new one has been flushed.
    private bool TryRecord(Attempt attempt)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(guardPath)!);
            using var gate = new FileStream(guardPath + ".lock", FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            Attempt? previous = null;
            try
            {
                previous = JsonSerializer.Deserialize<Attempt>(File.ReadAllText(guardPath));
                if (previous is null || previous.Key == Guid.Empty || previous.StartedUtc == default)
                    throw new JsonException("Invalid reset guard.");
            }
            catch (FileNotFoundException) { } // First attempt on this profile.

            if (attempt.Confirmed)
            {
                // A late response must never overwrite a newer reservation.
                if (previous != (attempt with { Confirmed = false })) return false;
            }
            else if (previous is not null)
            {
                var elapsed = attempt.StartedUtc - previous.StartedUtc;
                bool retry = !previous.Confirmed && previous.Key == attempt.Key && elapsed >= PollInterval;
                if (elapsed < HoldAfterAttempt && !retry)
                {
                    LastResult ??= previous.Confirmed
                        ? "A recent reset was confirmed. Waiting before another auto-use."
                        : "A recent reset attempt is unconfirmed. Check Usage history in Codex.";
                    return false;
                }
            }

            string temp = guardPath + ".tmp";
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, attempt);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, guardPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LastResult = "Auto-use paused. Cannot read or save the reset guard.";
            return false;
        }
    }

    // A name-based UUID (v8) makes retries of this exact credit safe even after a restart.
    private static Guid AttemptKey(string id)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes("CodexTraymeter/auto-reset/" + id));
        hash[6] = (byte)((hash[6] & 0x0f) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3f) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }
}
