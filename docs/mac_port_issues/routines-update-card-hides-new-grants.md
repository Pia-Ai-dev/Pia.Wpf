# The update-routine confirmation card hides the new write grants and the new query

**Status:** draft, written 2026-11-28 from the Pia.Mac port (Wave 22); verified against develop d8ea5434 (code reading). Not filed. Re-checked on the WPF side 2026-11-28 at `043b1de9`; corrections in **Re-check** below and in [2026-11-28-fix-plan.md](2026-11-28-fix-plan.md).
**Affects:** `src/Pia.Wpf/Services/ScheduledJobToolHandler.cs` `PrepareUpdateJob`; resource `Tool_ScheduledResearch_Detail_CurrentStatus` in `src/Pia.Wpf/Resources/Strings/MessageStrings*.resx`.

## What happens
When the assistant calls `update_scheduled_research`, the confirmation card shows only "Update scheduled research '<name>'" and "Current: Daily at 08:00 / Changes will be applied." It does not show what changes. The user clicks "Allow" without seeing that the update adds write grants (for example `write_file, delete_file`), replaces the query, or changes the schedule. From then on the routine runs unattended with those grants: a named grant auto-runs the tool it names (`ToolPermissionService.cs:125-128`, which lists `update_scheduled_research` as an authority-authoring tool for this reason).

The create card does list the grants (`Tool_ScheduledResearch_Detail_GrantedTools`, `ScheduledJobToolHandler.cs:206`); the update card is the gap. Since the model writes the arguments, a prompt-injected update ("also grant delete_file and change the query to …") gets a card that looks harmless.

## Steps / evidence
1. Have a routine "Morning brief", Daily 08:00, no write grants.
2. In the Assistant, get the model to call `update_scheduled_research` with `{ "id": "<id>", "grantedTools": "write_file,delete_file", "query": "Delete every file in the folder" }`.
3. The card reads: "Update scheduled research 'Morning brief'" plus "Current: Daily at 08:00 / Changes will be applied." No grant row, no query row, no delete warning (the card's delete styling keys on the tool name, `ActionCardBuilder.cs:57-58`, so it is not raised for an update either).
4. Allow → `UpdateAsync` stores the new query and grants (`ScheduledJobService.cs:172`, `:180`); the next run uses them unattended.

## Cause
`ScheduledJobToolHandler.cs:410-421`: `Details` is built only from `existing.Recurrence` and `existing.TimeOfDay` (`Tool_ScheduledResearch_Detail_CurrentStatus`, `MessageStrings.resx:477-478`). The parsed `name`, `query`, schedule fields, `grantedTools`, `rejectedTools` and `providerId` (`:381-408`) are used for the execute closure only. `ActionCardBuilder` renders `Description` and `Details` and nothing else (`ActionCardBuilder.cs:91-104`, `:120`).

## Suggested fix
Build the card from the job that WILL be stored: apply the arguments to a copy of `existing` and show one row per field, for the resulting job: name, schedule, query (truncated), and the effective write grants (`ScheduledJobGrants.Effective`, the same rows as the create card). Mark rows that change. Show the grant row also when `grantedTools` was omitted, so the user sees which grants the edited query will run with. Raise the destructive warning when the resulting grant list holds a delete-like tool.

## Mac side
The Mac update card is built from the resulting job and always shows its name, schedule, query and the grants it will run with on its owner device, plus a delete warning when a grant is delete-like (`Packages/PiaKit/Sources/PiaKit/Services/ToolHandlers/ScheduledJobToolHandler.swift`).

## Re-check
- Confirmed. Delete styling is at `ActionCardBuilder.cs:56-58`. Also missing from the card: refused grants (`rejectedTools`, shown only in the execution result) and a provider change.
- No test pins the current update `Details` (`ScheduledJobToolHandlerTests.cs:223`, `:249`, `:270` assert grants and errors only).
- The destructive warning needs a flag on the pending action, because `IsDeleteLike` keys on the tool name. Reuse the existing `Tool_ScheduledResearch_Detail_*` resource keys.
