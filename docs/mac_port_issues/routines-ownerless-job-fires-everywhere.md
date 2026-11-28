# A routine without an owner device runs on every device that syncs it

**Status:** draft, written 2026-11-28 from the Pia.Mac port (Wave 22); verified against develop d8ea5434 (code reading). Not filed.
**Affects:** `src/Pia.Wpf/Services/ScheduledJobService.cs` `CreateAsync`, `GetDueJobsAsync`, `IsOwnedByThisDeviceAsync`, `ResolveLocalDeviceIdAsync`; `src/Pia.Wpf/Infrastructure/SqliteContext.cs` (the `OwnerDeviceId` column migration).

## What happens
A routine whose `OwnerDeviceId` is empty is treated as "owned by this device" on every PC. Once it is synced, each signed-in PC that holds it runs it at the same time: the same query and write grants run N times, and N result chats and notifications appear.

## Steps / evidence
How a row gets no owner today:
1. `CreateAsync` stamps `OwnerDeviceId = await ResolveLocalDeviceIdAsync()` (`ScheduledJobService.cs:99`). That helper returns null when `AppSettings.SyncDeviceId` is empty (`:796-800`); it does not mint an id the way `DeviceKeyService.GetDeviceId()` does. `SyncDeviceId` is only minted when something calls `GetDeviceId()` (E2EE, device management, sync). So a routine created before the user ever signs in to sync is stored with a NULL owner.
2. Rows from before the owner column: the migration adds `OwnerDeviceId TEXT NULL` with no backfill (`SqliteContext.cs:826-830`), unlike `UpdatedAt` two lines above it.
3. Nothing stamps a NULL owner later: the only owner writes are `CreateAsync`, `ReassignOwnerAsync` (`WHERE OwnerDeviceId = @From`, `:644`), the sync claim (which returns early for a NULL owner, `:785-786`) and the sync UPDATE / insert, which copy the owner from the wire (`:735`). How the server stores a NULL owner was not verified.

The user then signs in on PC A. The first push sends the job with no `ownerDeviceId`, and PC B imports it unchanged (`SyncMapper.cs:1064` / `:1085`). Both PCs now select it as due: `WHERE … AND (OwnerDeviceId IS NULL OR OwnerDeviceId = @LocalDevice)` (`ScheduledJobService.cs:130`). Run-now and the Routines list also treat it as owned on both PCs (`IsOwnedByThisDeviceAsync`, `:150`: "a NULL owner is a legacy row that stays device-local to whichever machine made it"). That comment's premise ("device-local") no longer holds once the row is synced.

## Cause
`ScheduledJobService.cs:130` and `:150` accept a NULL owner as local, and NULL owners are created (`:99`, `:796-800`) and synced (`SyncMapper.cs:996`) without ever being stamped.

## Suggested fix
1. Give every job an owner before it can leave the device: in `CreateAsync` use `IDeviceKeyService.GetDeviceId()` (mints on demand), and at startup / before the first push run a one-time `UPDATE ScheduledJobs SET OwnerDeviceId = @Local, UpdatedAt = @Now WHERE OwnerDeviceId IS NULL` for local rows.
2. Treat a PULLED row with no owner as not runnable here (inert, shown with a "no owner" hint, and claimable with an explicit "Run on this PC" action), instead of runnable everywhere. Fixing (1) alone still leaves NULL-owner rows that are already on the server.

## Mac side
The Mac fires a job only when `UUID(owner) == UUID(syncDeviceId)`; a NULL owner never fires (`LiveScheduledJobService.isOwnedByThisDevice`, used by `RoutineScheduler`), and Mac `create` always stamps an owner (minting the device id when needed).
