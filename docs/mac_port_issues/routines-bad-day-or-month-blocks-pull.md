# One scheduled job with day 0 or month 13 stops every sync pull for good

**Status:** draft, written 2026-11-28 from the Pia.Mac port (Wave 22); verified against develop d8ea5434 (re-run harness for the calculator; the pull path from code reading). Not filed.
**Affects:** `src/Pia.Wpf/Services/SyncClientService.cs` `PullPageAsync` (scheduled-jobs apply) and `SyncNowAsync`; `src/Pia.Wpf/Services/ScheduledJobService.cs` `UpsertFromSyncAsync`; `src/Pia.Wpf/Services/Scheduling/RecurrenceCalculator.cs`.

## What happens
If the server holds a scheduled job whose `dayOfMonth` is 0 or negative, or whose `month` is outside 1–12, every WPF device that has not imported it yet fails its pull at that row in every sync cycle. The cursor never moves, so nothing newer arrives on that device: no later pages, no deletes of scheduled jobs, plugins, managed personas or client policy from that page, and no changes from other devices afterwards. The only trace is the log line "Sync cycle failed".

WPF's own assistant tool does not create such values (`ScheduledJobToolHandler.cs:178`, `:394-395` bound them to 1–31 / 1–12; the Routines editor was not checked). The row has to come from another client (an older or buggy build, another platform) or from the server. The point is that one bad row should cost that row, not the whole sync.

## Steps / evidence
Calculator, executed on d8ea5434 sources (`now` = 2026-11-28 10:00):

| Input | Result |
|---|---|
| Monthly, `dayOfMonth` 0 | throws `ArgumentOutOfRangeException` |
| Monthly, `dayOfMonth` −1 | throws `ArgumentOutOfRangeException` |
| Yearly, `month` 13, day 1 | throws `ArgumentOutOfRangeException` |
| Yearly, `month` 0, day 1 | throws `ArgumentOutOfRangeException` |
| Monthly, `dayOfMonth` 40 | 2026-11-30 (silently clamped) |

Pull path (code reading): the mapper casts the wire ints without range checks (`SyncMapper.cs:1058-1059` / `:1079-1080`). For a job that is not stored yet, `UpsertFromSyncAsync` computes `NextFireAt` before the insert (`ScheduledJobService.cs:717`), which throws. The per-row `catch` in the apply loop only catches `CryptographicException` / `AuthenticationTagMismatchException` (`SyncClientService.cs:1928-1933`). The exception leaves `PullPageAsync` (the page's ETag is not stored, `:1386`) and `PullChangesAsync`, and lands in `SyncNowAsync`'s `catch (Exception)` (`:703-706`). `LastSyncTimestamp` is only saved on the success path (`:659-669`), so the next cycle pulls the same page and fails at the same row.

A job that already exists locally takes the UPDATE path, which does not compute (`:723-753`): the bad value is stored and the throw moves to the owner's next re-arm (`MoveScheduleOnAsync`, `UpdateAsync`). That path was not traced further.

## Cause
`RecurrenceCalculator.cs:48` / `:61` (`new DateTime` with day < 1, `DateTime.DaysInMonth` with month outside 1–12) reached from `ScheduledJobService.cs:717`, and `SyncClientService.cs:1928` catching only crypto exceptions.

## Suggested fix
1. Validate at the sync boundary: in `FromSyncScheduledJob` (or before the upsert) refuse or neutralise a row with `DayOfMonth` outside 1–31, `Month` outside 1–12, `DayOfWeek` outside 0–6, or an undefined `Recurrence`, e.g. store it as `Status = Disabled` / skip it and count it like a decryption error.
2. Make the per-row catch in the scheduled-jobs loop (and the other entity loops) skip and log any exception for that row instead of failing the page.
3. Optionally make the calculator total: return `RecurrenceCalculator.Never` for out-of-range inputs instead of throwing.

## Mac side
The Mac's calculator returns "never" for hostile day / month values, and its pull decodes rows lossily (a bad row is dropped and counted, the rest of the page is applied): `Packages/PiaKit/Sources/PiaKit/Services/Scheduling/RecurrenceCalculator.swift`, `Sync/SyncMapper.swift`. Since R04 the Mac also refuses to author such values.
