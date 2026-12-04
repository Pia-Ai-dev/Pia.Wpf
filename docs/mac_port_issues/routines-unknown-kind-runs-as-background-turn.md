# A scheduled job with an unknown kind runs as a background assistant turn

**Status:** draft, written 2026-11-28 from the Pia.Mac port (Wave 22); verified against develop d8ea5434 (code reading; the TEXT round trip of an unknown kind was executed in the Wave 22 harness on c1e73ce4, and the code on that path is unchanged). Not filed. Re-checked on the WPF side 2026-11-28 at `043b1de9`; corrections in **Re-check** below and in [2026-11-28-fix-plan.md](2026-11-28-fix-plan.md).
**Affects:** `src/Pia.Wpf/Services/ScheduledJobBackgroundService.cs` `ExecuteJobAsync`; `src/Pia.Wpf/Services/SyncMapper.cs` `FromSyncScheduledJob`; `src/Pia.Wpf/Services/ScheduledJobService.cs` `MapJob`.

## What happens
`ScheduledJobKind` crosses the sync wire as an int and is append-only (`Research = 0`, `AgentTask = 1`, `MeetingAttendance = 2`). When a newer client adds kind 3 (or a server sends any other value), this build does not leave the job alone: it runs it as a kind-0 background assistant turn with the job's query, provider and write grants. A job meant for a different engine (another tool set, another approval model) then runs unattended in the wrong one. This build only fires a job it owns, so the cases are: a job without an owner (see `routines-ownerless-job-fires-everywhere.md`), a PC that goes back to an older build after a newer one created the job, or a row written by a buggy or hostile client / server.

The model's own comment for the sibling enum says the opposite is intended: for `ScheduledJobStatus` "a peer on an older build receives the unknown ordinal … stores it verbatim … the job is inert there and round-trips unchanged" (`Models/ScheduledJob.cs:10-15`). For `Kind` the job is stored verbatim but is not inert.

## Steps / evidence
1. Pull a job with `"kind": 3`, `"status": 0` (Active), owned by this device (or with no owner).
2. `FromSyncScheduledJob` casts without `Enum.IsDefined`: `Kind = (ScheduledJobKind)(sync.Kind ?? 0)` (`SyncMapper.cs:1052` / `:1073`).
3. The row stores `Kind` as the TEXT `"3"`, and `MapJob` reads it back with `Enum.Parse<ScheduledJobKind>("3")`, which accepts numeric strings (`ScheduledJobService.cs:869`; executed in the Wave 22 harness: `(Kind)7` → `"7"` → `7`).
4. When it is due, dispatch falls through the default arm: `_ => ExecuteResearchAsync(job, ct)` (`ScheduledJobBackgroundService.cs:497-502`).

A related default: an unknown `Recurrence` (e.g. 9) is scheduled as Daily by the calculator's `_ =>` arm (`RecurrenceCalculator.cs:33`; executed: Recurrence 9 → next day at the job's time).

## Cause
`ScheduledJobBackgroundService.cs:501` maps every kind that is not `AgentTask` or `MeetingAttendance` to the background-turn leg, with no `Enum.IsDefined` check anywhere between the wire and the dispatch.

## Suggested fix
Make the dispatch explicit and fail closed:

```csharp
ScheduledJobKind.Research => ExecuteResearchAsync(job, ct),
ScheduledJobKind.AgentTask => ExecuteAgentTaskAsync(job, ct),
ScheduledJobKind.MeetingAttendance => ExecuteMeetingAttendanceAsync(job, ct),
_ => SkipUnknownKindAsync(job), // log once, do not advance or alter the row
```

Do the same for an undefined `Recurrence` (treat it like `Manual`: never due). Also exclude undefined kinds and recurrences in `GetDueJobsAsync` (it only excludes `'Manual'` today) so they are not picked up every tick. The dispatch guard is still required: `RunNowAsync` (`ScheduledJobBackgroundService.cs:320`) calls `ExecuteJobAsync` without the due query. Keep storing the value verbatim, so the row still round-trips for the newer client.

## Mac side
The Mac scheduler fires kind 0 only; every other kind is stored verbatim and skipped untouched (`Packages/PiaKit/Sources/PiaKit/Services/Scheduling/RoutineScheduler.swift`, `ScheduledJobRunPolicy`).

## Re-check
- Confirmed; Recurrence 9 → tomorrow at the job's time (harness).
- `Models/ScheduledJob.cs:3-7` already documents this fall-through; the code works around it only for MeetingAttendance by never pushing it (`SyncClientService.cs:814`, `:1136`; test `ScheduledJob_MeetingLink_NeverReachesTheWire`).
- In-repo precedent for the check: `ParseReasoningEffort` with `Enum.IsDefined` (`ScheduledJobService.cs:905`).
