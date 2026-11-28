# A scheduled job with a future UpdatedAt is pushed again in every sync cycle

**Status:** draft, written 2026-11-28 from the Pia.Mac port (Wave 22); verified against develop d8ea5434 (code reading; the server's handling of the re-push is unverified). Not filed.
**Affects:** `src/Pia.Wpf/Services/ScheduledJobService.cs` `UpsertFromSyncAsync`, `GetModifiedSinceAsync`; `src/Pia.Wpf/Services/SyncClientService.cs` `PushChangesAsync`, scheduled-jobs pull apply.

## What happens
When a peer device's clock runs ahead, the scheduled jobs it writes carry an `UpdatedAt` in the future. A WPF device that pulls such a job stores that stamp verbatim. From then on it pushes the unchanged job in every sync cycle until its own cursor passes the future stamp (minutes to days, depending on the skew). Each cycle counts as "active", so the idle back-off never starts, and the server presumably hands the row back to the other devices each time. While the stamp is in the future, a real edit of that job on a device with a correct clock carries an older `UpdatedAt`; if the server hands the future-stamped copy back, the client's last-writer-wins compare on pull (`>=`) lets it overwrite the edit (depends on the server, unverified).

## Steps / evidence
1. Device B (clock +1 day) edits job J: `UpdatedAt = now + 1 day`, pushed as is (`SyncMapper.cs:998`).
2. Device A pulls J. LWW accepts it (`local.UpdatedAt >= existing.UpdatedAt`, `SyncClientService.cs:1915`) and `UpsertFromSyncAsync` writes `UpdatedAt=@UpdatedAt` from the wire (`ScheduledJobService.cs:751`; insert path `:843`). No clamp to "now".
3. Next cycle on A: the push selects jobs with `WHERE UpdatedAt >= @Since` where `@Since = LastSyncTimestamp` (`ScheduledJobService.cs:154-157`, `SyncClientService.cs:1041-1043`), and adds all of them to the request with no further filter (`:1132-1138`). J qualifies, is counted in `pushedCount` (`:1152-1159`) and sent.
4. A non-empty push makes the cycle `Active` (`ClassifyCycle`, `:548-549`), which resets the idle counter (`UpdateIdleCycleCount`).
5. Steps 3–4 repeat in every cycle until `LastSyncTimestamp` (the server's time) passes J's `UpdatedAt`.

Not verified: whether the server stores the re-push as a new change (so every other device re-pulls J every cycle as well) or ignores an equal stamp; and whether the server applies LWW by `UpdatedAt` itself.

## Cause
`ScheduledJobService.cs:751` / `:843` persist a peer's `UpdatedAt` without bounding it, and `ScheduledJobService.cs:154-157` treats every row with `UpdatedAt >= cursor` as a local change, so a future stamp counts as "changed since the last sync" until the clock catches up.

## Suggested fix
Separate "changed locally" from "the row's LWW stamp": either keep a local dirty flag / `LocalModifiedAt` set only by local writes and select pushes by that, or clamp a pulled `UpdatedAt` to `min(wire, now)` when storing it and push only rows whose local stamp is newer than the cursor. Server side, consider rejecting or clamping `updatedAt` values more than a few minutes ahead of server time.

## Mac side
The Mac does not clamp a pulled `updatedAt` either (same rule as its todos), on purpose: a clamp on one client alone would rewrite WPF-authored stamps on its next push. It was left as a WPF and server item (R01 record, D11). A server-side clamp would fix both clients.
