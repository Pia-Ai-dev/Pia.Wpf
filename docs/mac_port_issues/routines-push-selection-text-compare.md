# Routine creates and edits made west of UTC are never pushed to the server

**Status:** draft, written 2026-11-28 from the lead in the Pia.Mac port drafts; verified against `043b1de9` (offline harness: the `LastSyncTimestamp` settings round trip and the SQLite TEXT comparison, run in America/New_York and Asia/Tokyo; server pull from code reading in `../Pia`). Not filed.
**Affects:** `src/Pia.Wpf/Services/ScheduledJobService.cs` `GetModifiedSinceAsync`; `src/Pia.Wpf/Services/SyncClientService.cs` `PushChangesAsync`.

## What happens
On a WPF device west of UTC, a routine that is created or edited less than |UTC offset| hours after the last successful pull is not selected for push. With normal sync cadence the cursor keeps moving, so routine creates and edits from, for example, US devices effectively never reach the server or the user's other devices. Only the first-sync / full-resync path (`since = MinValue`, `SyncClientService.cs:792`) recovers them.

## Steps / evidence
`GetModifiedSinceAsync` selects `WHERE UpdatedAt >= @Since` with `@Since = since.ToString("O")` (`ScheduledJobService.cs:154-157`). The cursor is UTC-kind (the `LastSyncTimestamp` JSON round trip keeps `Utc`), so the parameter reads `"…T15:00:00.0000000Z"`. Local writes store a local offset (`"…T10:05:00.0000000-05:00"`). SQLite compares the two as TEXT, byte by byte.

Harness, New York (UTC−5), cursor 15:00Z:

| Local edit after the cursor | Selected |
|---|---|
| 5 min | no |
| 30 min | no |
| 120 min | no |
| 600 min | yes |

East of UTC the comparison over-selects (Tokyo: an edit 120 min *before* the cursor is selected). That only costs a redundant re-push: the server's pull has no own-device filter (`../Pia/src/Pia.Server/Sync/SyncService.cs:385`), the echo comes back in the same cycle, and the `>=` LWW (`SyncClientService.cs:1915`) rewrites the row with a `"…Z"` stamp (`ScheduledJobService.cs:751`), which ends it.

The existing tests pass a Local-kind `since` (`ScheduledJobServiceTests.cs:974`, `:1000`), so they never hit the mismatch.

## Cause
`ScheduledJobService.cs:154-157` compares instants as text across two formats ("Z" vs a local offset).

## Suggested fix
Filter in C#, as the other entities do (todos at `SyncClientService.cs:1127`: `.ToUniversalTime() >= lastSync`): read the candidate rows and keep `j.UpdatedAt.ToUniversalTime() >= since.ToUniversalTime()`. Do not normalise the stored format in place; mixed formats are already on disk. Client-only, no wire or Mac impact. Test in `ScheduledJobServiceTests.cs`: force `UpdatedAt` text to `"…-05:00"` / `"…+09:00"` and query with a UTC-kind `since` on either side (independent of the host zone). Also check whether any other entity selects its push rows with a SQL TEXT compare.

## Mac side
Not checked; the Mac stores its own format.
