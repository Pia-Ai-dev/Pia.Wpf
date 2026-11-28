# Vault: a lint duplicate merge reopens the ingest hash gate, so every source of the merged-away page re-ingests

**Status:** draft, written 2026-11-28 from the Pia.Mac port (Wave 22); verified against develop d8ea5434 (code reading; not run). Not filed. Re-checked on the WPF side 2026-11-28 at `043b1de9`; corrections in **Re-check** below and in [2026-11-28-fix-plan.md](2026-11-28-fix-plan.md).

**Affects:** `src/Pia.Wpf/Services/Wiki/IngestService.cs` (`MergeTopicPagesAsync`), `src/Pia.Wpf/Services/Wiki/AutoIngestService.cs` (`IsStillIngestedAsync`, `AutoRunAsync`), `src/Pia.Wpf/Services/Wiki/LintService.cs` (`CheckDuplicatesAsync`).

## What happens
Clean up (lint with fixes) merges a duplicate topic page into its keeper and deletes the loser. The ingest state rows of the sources that wrote the loser still list the loser in `TouchedPages`. The hash gate treats a missing touched page as "not ingested", so at the next reconcile (the next launch) or the next watcher event every one of those sources is ingested again from scratch: one extraction plus up to one synthesis per discovered topic, each an LLM call.

When the extraction names the subject again and its identity key differs from the keeper's (the lint duplicate test is a cosine ≥ 0.9, not an identity match), the re-ingest can mint the loser page again. Clean up then undoes itself.

## Steps / evidence
1. Source `sources/a.txt` was ingested and its state row records `TouchedPages = [memory/topics/acme-corp.md]`.
2. Clean up finds `acme-corp.md` a duplicate of `acme.md` (cosine ≥ 0.9) and calls `MergeTopicPagesAsync(acme, acme-corp)`. The loser is archived and deleted, and its sources are unioned into `acme.md`. The state row is not touched.
3. Next launch: the reconcile calls `IsStillIngestedAsync` for `sources/a.txt`. The hash matches, but `ReadAsync("memory/topics/acme-corp.md")` returns null → false → `ExecuteAsync` re-ingests.
4. After the re-ingest the old row's `acme-corp.md` is in `dropped` and gets a `RemoveContributionsAsync` on a page that no longer exists.

Nothing re-derives `TouchedPages` from the pages' `sources:` lines: `ScanPagesForSourceAsync` is only a fallback for a missing row on removal.

## Cause
- `IngestService.cs:490-553`: the merge moves provenance on the pages but never updates `IngestStateStore`.
- `AutoIngestService.cs:411-429`: the gate requires every recorded touched page to exist. It is checked at `:274` and `:307`.
- `LintService.cs:448` is the only caller.

## Suggested fix
After a successful merge, rewrite every state row whose `TouchedPages` names the loser so it names the keeper (deduplicated within the row). Do it before re-synthesizing the keeper. The hash then still matches, the keeper exists and the gate stays closed. `TouchedPages` is JSON text (`IngestStateStore.cs:48`, `:97`), so `IngestStateStore.ReplaceTouchedPageAsync(oldPath, newPath)` reads, rewrites and upserts the rows in one transaction. `IngestService` has no `IngestStateStore` dependency: route the merge through `AutoIngestService` (under `_serial`, like `RebuildPageAsync`) and point `LintService` at it.

## Mac side
Fixed on the Mac in V07: `mergeTopicPages` calls an injected `onMerged` that runs `IngestStateStore.replaceTouchedPage(loser, with: keeper)` (`Packages/PiaKit/Sources/PiaKit/Wiki/IngestStateStore.swift:90`).

## Re-check
- Worse than a re-ingest: deleting a source after a merge leaks. `RemoveAsync` (`AutoIngestService.cs:158-179`, and the reconcile at `:224-231`) uses the stale non-empty `TouchedPages`, no-ops on the missing loser and deletes the row; the keeper keeps the deleted source in `sources:` and in its body for good.
- The merge and its keeper re-synthesis run outside the ingest lock: lint gets the raw `IngestService` (`Bootstrapper.cs:594`, `:601`), so they can race an ingest of the same page.
- The `acme` / `acme-corp` example does not show re-minting: both share the identity `acme`, so a re-ingest collapses onto the keeper. The LLM cost still applies.
