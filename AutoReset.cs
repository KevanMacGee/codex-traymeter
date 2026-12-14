using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodexTraymeter;

internal sealed class AutoReset
{
    private static readonly TimeSpan LeadTime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(2);
    private DateTimeOffset nextAttempt;

    public bool Enabled { get; set; }
    public string? LastResult { get; private set; }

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

    // Called under the service's refresh gate. A true result requests one read-only follow-up.
    public async Task<bool> TryUseAsync(UsageState fresh, DateTimeOffset now,
        Func<string, object?, Task<JsonElement>> request)
    {
        if (!Enabled || fresh.Stale || now < nextAttempt || fresh.BankedResets is not { Count: > 0 } credits)
            return false;

        // At least one covered window must have less than 80% remaining.
        if (fresh.FiveHourUsed is not (> 20 and <= 100) && fresh.WeeklyUsed is not (> 20 and <= 100))
            return false;

        var target = credits.Where(c => c.ExpiresAt > now).MinBy(c => c.ExpiresAt);
        if (target is null || target.ExpiresAt - now > LeadTime || string.IsNullOrWhiteSpace(target.Id) ||
            credits.Count(c => c.Id == target.Id) != 1) return false;

        // Never omit creditId. Otherwise Codex can select a different, longer-lived reset.
        nextAttempt = now + PollInterval;
        string time = now.ToLocalTime().ToString("g");
        LastResult = "Checking whether Codex applied the reset…";
        try
        {
            var result = await request("account/rateLimitResetCredit/consume", new
            {
                creditId = target.Id,
                idempotencyKey = AttemptKey(target.Id)
            });
            switch (result.GetProperty("outcome").GetString())
            {
                case "reset":
                case "alreadyRedeemed":
                    // Allow usage and the credit list to catch up. Do not chain overlapping resets.
                    if (target.ExpiresAt > nextAttempt) nextAttempt = target.ExpiresAt;
                    LastResult = $"{time} — Banked reset applied.";
                    return true;
                case "noCredit":
                    LastResult = $"{time} — The selected reset is no longer available.";
                    return true;
                case "nothingToReset":
                    LastResult = $"{time} — Codex reported no eligible usage window.";
                    return false;
                default:
                    throw new JsonException("Unknown banked reset outcome.");
            }
        }
        catch
        {
            LastResult = $"{time} — Reset unconfirmed. Check Usage history in Codex.";
            throw;
        }
    }

    // A name-based UUID (v8) makes retries of this exact credit safe even after a restart.
    private static string AttemptKey(string id)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes("CodexTraymeter/auto-reset/" + id));
        hash[6] = (byte)((hash[6] & 0x0f) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3f) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true).ToString();
    }
}
