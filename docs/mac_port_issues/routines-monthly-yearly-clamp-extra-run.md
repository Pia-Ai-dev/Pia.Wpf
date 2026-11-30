# Monthly / yearly routine on the 29th–31st runs twice in the month after a short month

**Status:** draft, written 2026-11-28 from the Pia.Mac port (Wave 22); verified against develop d8ea5434 (re-run harness: the unmodified `RecurrenceCalculator.cs` compiled offline on .NET 10, with a firing loop that models `MoveScheduleOnAsync`). Not filed. Re-checked on the WPF side 2026-11-28 at `043b1de9`; corrections in **Re-check** below and in [2026-11-28-fix-plan.md](2026-11-28-fix-plan.md).
**Affects:** `src/Pia.Wpf/Services/Scheduling/RecurrenceCalculator.cs` `ComputeNextMonthly`, `ComputeNextYearly`; called from `ScheduledJobService.ComputeNextFireAt` (every arm / re-arm) and from `ReminderService` (same calculator, so monthly / yearly reminders are affected too).

## What happens
A routine set to "monthly on the 31st" runs on the last day of every short month (correct) and then, in the following month, runs on the clamped day AND on the 31st. Over 2026 it runs 17 times instead of 12. A yearly routine for 29 February runs on 28 February in every leap year and then again on 29 February.

## Steps / evidence
Monthly, `DayOfMonth = 31`, 08:00, created 2026-01-15. Each fire re-arms with `ComputeNextFireAt(job, fireTime + 1 s)` (the scheduler re-arms from `DateTime.Now` after dispatch). Same result in Europe/Berlin, Asia/Tokyo and America/New_York:

```
2026-01-31 02-28 03-28 03-31 04-30 05-30 05-31 06-30 07-30 07-31 08-31 09-30 10-30 10-31 11-30 12-30 12-31
```

Extra runs: 03-28, 05-30, 07-30, 10-30, 12-30. `DayOfMonth = 30` gives an extra 03-28. Yearly 02-29 from 2026-01-01: `2026-02-28 2027-02-28 2028-02-28 2028-02-29 … 2032-02-28 2032-02-29`.

Single calls (executed in the Wave 22 harness on c1e73ce4; `RecurrenceCalculator.cs` is byte-identical on d8ea5434): Monthly 31 from 2026-04-30 09:00 → 2026-05-30 (expected 05-31); from 2027-02-28 09:00 → 2027-03-28 (expected 03-31); Yearly 02-29 from 2027-03-01 → 2028-02-28 (expected 2028-02-29).

Derived variant (code reading, not executed): `create_scheduled_research` without `dayOfMonth` stores `DayOfMonth = null` (`ScheduledJobToolHandler.cs:178`, `ScheduledJobService.cs:83`), and the calculator then uses `now.Day`. Created on the 31st after its time, such a Monthly job is armed for the 28th / 30th of the next month; the startup `BackfillRecurrenceDaysAsync` then pins `DayOfMonth` from that clamped `NextFireAt`, so that job stays on the 28th / 30th for good. (The Routines editor always sends a day, so it does not take this path.)

## Cause
`RecurrenceCalculator.cs:48` clamps `targetDay` to the CURRENT month; when that candidate is in the past, `:53` clamps the already clamped value again for the next month (`Math.Min(targetDay, …)`), so the next month gets 30 instead of 31. The same at `:61` / `:66` for Yearly: the Feb-29 target is clamped to 28 in the non-leap current year and stays 28 for the leap year. On the run that follows, the calculator starts again from the stored 31, finds the 31st still ahead in the same month, and arms it: the second run.
`ScheduledJobService.cs:674` / `:677-678` (backfill) pins the clamped day for the null-day variant.

## Suggested fix
Clamp the next month / year from the original target, not from the clamped value:

```csharp
var original = targetDay;
targetDay = Math.Min(original, DateTime.DaysInMonth(now.Year, now.Month));
…
targetDay = Math.Min(original, DateTime.DaysInMonth(next.Year, next.Month));
```

(same for Yearly). Add tests: Monthly 31 from 04-30 09:00 → 05-31; from 2027-02-28 → 2027-03-31; Yearly 02-29 from 2027-03-01 → 2028-02-29; and a one-year firing loop that expects exactly 12 runs. For the backfill, pin from the user's intended day where known, or skip pinning when `NextFireAt.Day` is a month-end clamp.

## Mac side
Fixed on the Mac on purpose (owner decision, note 41 Q6): `Packages/PiaKit/Sources/PiaKit/Services/Scheduling/RecurrenceCalculator.swift` clamps the next period from the stored day. Only the owner device fires a job, so the two clients never double-fire; they only show different next dates for such jobs.

## Re-check
- Reproduced in Berlin, Tokyo and New York: Monthly 31 runs 17 times in 2026, as listed.
- Wider than stated: `DayOfMonth = 29` also double-fires (extra 03-28, 13 runs), and Yearly month 2 with day 30 / 31 (allowed by the editor) double-fires like 02-29.
- With the clamp taken from the original day, days 29 / 30 / 31 give exactly 12 runs, and Yearly 02-29 / 02-31 one run per year.
- Reminders confirmed affected: `ReminderService.DismissAsync` re-arms from `DateTime.Now` (`ReminderService.cs:205-207`). The backfill runs at startup from `App.xaml.cs:226`.
