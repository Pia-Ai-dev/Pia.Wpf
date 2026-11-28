# A one-off routine pulled from another device is armed a day early when it was authored east of UTC

**Status:** draft, written 2026-11-28 from the Pia.Mac port (Wave 22); verified against develop d8ea5434 (re-run harness: the unmodified `RecurrenceCalculator.cs` + `SyncScheduledJob.cs` with the pull's Web JSON options, run in Europe/Berlin, Asia/Tokyo and America/New_York; the store / due-query part from code reading). Not filed.
**Affects:** `src/Pia.Wpf/Services/ScheduledJobService.cs` `UpsertFromSyncAsync` (first import); `src/Pia.Wpf/Services/SyncMapper.cs` `FromSyncScheduledJob`; `src/Pia.Wpf/Services/Scheduling/RecurrenceCalculator.cs` (`Once` arm).

## What happens
A user in Germany creates a one-off routine for 2 December, 14:00, on PC A. PC B (same account, also in Germany) imports it at the next sync and arms it for **1 December**: PC B's Routines list shows "Next run 01.12.2026 15:00" (`RoutinesViewModel.cs:1706` formats `NextFireAt`) while the job's date reads 2 December. If PC B may fire the job (an ownerless job, see `routines-ownerless-job-fires-everywhere.md`), it fires a day early. Other ways for a device to first-import a job it owns were not traced.

## Steps / evidence
The push sends `SpecificDate` as the author's local midnight converted to UTC (`SyncMapper.cs:1015` / `:1033`): Berlin 2 December → `"2026-12-01T23:00:00Z"`. The pull deserializes it as a `DateTimeKind.Utc` value and the mapper copies it unchanged (`:1060` / `:1081`). On first import `UpsertFromSyncAsync` computes `NextFireAt` from that value (`ScheduledJobService.cs:717`), and the calculator takes `specificDate.Value.Date + timeOfDay` (`RecurrenceCalculator.cs:24-25`). Executed, time of day 14:00:

| Wire `specificDate` (author) | `NextFireAt` stored | `SpecificDate` read back (Berlin reader) |
|---|---|---|
| `2026-12-01T23:00:00Z` (Berlin, 2 Dec) | `2026-12-01T14:00:00.0000000Z` | 2026-12-02 |
| `2026-12-01T15:00:00Z` (Tokyo, 2 Dec) | `2026-12-01T14:00:00.0000000Z` | 2026-12-01 |
| `2026-12-02T05:00:00Z` (New York, 2 Dec) | `2026-12-02T14:00:00.0000000Z` | 2026-12-02 |

For every author east of UTC the stored day is the day before. Also, because the value keeps its UTC kind, the stored `NextFireAt` carries a `Z`: the time of day is read as 14:00 UTC, not 14:00 local, in every zone (New York author included). The due query compares `NextFireAt` as TEXT against a local `"O"` string (`ScheduledJobService.cs:130`), so the exact firing minute depends on that comparison. Either way, the job is armed for 1 December.

Only the first import is affected. A later re-arm (`UpdateAsync` `:192`, `EnableAsync` `:290`) reads `SpecificDate` back from the database via `DateTime.Parse`, which gives the local date. A sync update of an existing row does not recompute `NextFireAt` at all (`:723-724`).

## Cause
`ScheduledJobService.cs:717` passes the pulled UTC-kind `SpecificDate` to the calculator, and `RecurrenceCalculator.cs:25` takes `.Date` of it without converting to local time first.

## Suggested fix
Convert at the sync boundary: in `FromSyncScheduledJob` set `SpecificDate = decrypted.SpecificDate?.ToLocalTime().Date` (and the same for the plain branch), so the local model always holds a local calendar date, as a job created on this PC does. Alternatively, convert in `ComputeNextFireAt` when `specificDate.Kind == Utc`. Add a test that imports `"2026-12-01T23:00:00Z"` in a UTC+1 zone and expects `NextFireAt` = 2 December 14:00 local.

## Mac side
The Mac stores the wire instant and derives the day in its one Gregorian calendar before computing (`Packages/PiaKit/Sources/PiaKit/Services/Scheduling/RecurrenceCalculator.swift`, `ScheduledJobCalendar`); tested over 2 author zones × 6 device zones × 240 rows on real .NET, no changed dates.
