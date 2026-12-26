# Codex TrayMeter code review

December 26, 2026 · Commit `0530c3e` · Project version `1.1.0`

**Keep the current structure. Fix the warning behavior first.** TrayMeter is small, its responsibilities are easy to follow, and its strongest safeguards protect the action that matters most, spending a banked reset. The two main issues I reproduced affect what the tray tells the user. Neither caused an extra redemption request in my simulations.

## What needs attention

### 1. A failed-reset warning can clear too early or too late

**Medium priority.** The white exclamation mark can disappear while an attempt is still unresolved. It can also stay on after the app has learned that no resets remain.

| Simulated sequence | Observed behavior |
| --- | --- |
| Codex declines a reset. The next read reports one available reset but supplies no details. | The warning clears. It stays off even when the same reset reappears before the two-minute retry delay ends. |
| Codex replies `noCredit`. The immediate follow-up confirms zero available resets. | The warning stays on until the next ordinary refresh. |

[UsageState.cs](UsageState.cs#L91) treats missing details like an empty list. [AutoReset.cs](AutoReset.cs#L39) takes the missing ID as evidence that the reset is gone. In the second case, [CodexUsageService.cs](CodexUsageService.cs#L63) updates the display on the follow-up read but skips the warning check.

**Recommendation.** Keep “details unavailable” distinct from “confirmed gone.” Update the warning on every full read, including the follow-up. Keep that follow-up read-only and never spend from cached details. Add both sequences to the offline checks.

### 2. Old usage figures can look current

**Medium priority.** I supplied a valid Codex reading with 25% used, then two full refreshes containing only a different usage category. TrayMeter still showed 25% used without the stale label. This was a simulated edge case. I did not establish how often it occurs in practice.

[UsageState.cs](UsageState.cs#L47) correctly ignores unrelated background updates. [CodexUsageService.cs](CodexUsageService.cs#L63) also ignores an unusable full refresh, leaving the previous reading marked current.

**Recommendation.** Keep ignoring unrelated background updates. When a requested refresh returns no Codex reading, retain the previous numbers and mark them stale until valid data returns.

### Smaller items

| Item | Recommendation |
| --- | --- |
| [Weekly countdown](UsageState.cs#L34) showed `0d 0h left` with 59 minutes remaining and at zero. | Use `<1h left` during the final hour, consistent with banked resets. |
| [README](README.md#L59) still says less than 80% left. The [current code](AutoReset.cs#L43) accepts any valid positive usage in either window during the final 30 minutes. | Update the eligibility wording when releasing this change. |
| The [Codex connection](CodexUsageService.cs#L44) identifies TrayMeter as `0.1.0`. The [project](CodexTraymeter.csproj#L10) says `1.1.0`. | Read the client version from the built app so future releases stay in sync. |

## What's working well

- **Redemption safeguards.** [AutoReset.cs](AutoReset.cs#L51) records the attempt before sending it, targets a specific reset, and reuses the same request key after a lost reply. An unreadable guard file stops the attempt.
- **Useful tests.** [AutoResetChecks.cs](tests/AutoResetChecks.cs#L64) covers restarts, lost replies, locked files and timing boundaries. The checks also exercise 99% weekly remaining and exactly 80% five-hour remaining.
- **Clear responsibilities.** The tray handles Windows events, the service talks to Codex, and separate files handle usage data and reset decisions. That separation made it possible to reproduce both issues without launching the Windows app.

## Tradeoffs I'd leave alone

- **The 30-minute hold applies across accounts on one Windows profile.** A second reset can expire during the hold. The protection against spending another reset after an uncertain result is worth that cost.
- **The two-minute refresh interval is reasonable.** [PollDelay](AutoReset.cs#L21) can bring the next check forward to the redemption window. The tray updates countdowns locally between requests.

## Verification

Reviewed all nine application source files, both project files, the tests and README. Both Release builds completed with zero warnings and errors. **All 99 offline checks passed.** I used additional temporary simulations for the warning, stale reading and countdown cases. I did not run the Windows tray UI, change startup settings, contact a live account or redeem a real reset.
