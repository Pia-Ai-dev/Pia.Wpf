# Vault lint: MissingXref appends its link into the AI-managed body, and the next re-synthesis drops it

**Status:** draft, written 2026-11-28 from the Pia.Mac port (Wave 22); verified against develop d8ea5434 (code reading; not run). Not filed. Re-checked on the WPF side 2026-11-28 at `043b1de9`; corrections in **Re-check** below and in [2026-11-28-fix-plan.md](2026-11-28-fix-plan.md).

**Affects:** `src/Pia.Wpf/Services/Wiki/LintService.cs` (`CheckMissingXrefsAsync`), `src/Pia.Wpf/Services/Wiki/IngestService.cs` (`SynthesizePageAsync`).

## What happens
Clean up's MissingXref fix appends `See also: [[topics/<target>]]` lines at the end of the file. On an ingest-managed topic page the end of the file is inside the managed body (after `<!-- pia:managed -->`). The next ingest, rebuild or merge that touches the page rewrites everything after the sentinel from the model's output. The appended links are gone unless the model happened to link the same targets.

The user sees Clean up report "inserted [[…]]", and later the link is missing. Each Clean up re-inserts it and each re-synthesis drops it again (churn, plus a `log.md` line each time).

There is also a second, smaller effect. The fix writes the whole raw text back with `WriteAtomicAsync`, outside `AutoIngestService`'s serial lock, so it can race an ingest that rewrites the same page.

## Steps / evidence
1. Topic pages `acme` and `contoso` exist. The managed body of `contoso` mentions "Acme" without a link.
2. Clean up appends `See also: [[topics/acme]]` at EOF of `contoso.md`, below the sentinel.
3. A new source about Contoso is ingested. `SynthesizePageAsync` writes frontmatter, the manual preamble, the sentinel, and then only the new model body (`IngestService.cs:651-652`). The `See also` line is gone.

## Cause
- `LintService.cs:322-331` appends at EOF of `RawText`, for any memory page, without looking for the sentinel. The write happens at `:344`.
- `IngestService.cs:640-656`: by design, only the manual preamble (above the sentinel) survives a re-synthesis.

## Suggested fix
Pick one:
- On a page with the sentinel, insert the `See also` lines into the manual preamble (just above `<!-- pia:managed -->`), which survives re-synthesis. Keep EOF only for pages without the sentinel (hand-written notes and projects).
- Or don't auto-fix managed pages: flag them, and pass the missing targets to the next synthesis as known slugs to link.

Either way, do the write as one read-modify-write under the same lock as ingest, so it cannot race an ingest of the same page.

## Mac side
The Mac (V07) only auto-fixes topic pages with the sentinel, through the gated `IngestService.appendSeeAlso(page:slugs:)` (one read-modify-write). It still appends at the end of the managed body, so the link is also lost on re-synthesis there (accepted as WPF parity). Other pages are flag-only.

## Re-check
- It can fail within one Clean up: `CheckDuplicatesAsync` runs right after `CheckMissingXrefsAsync` (`LintService.cs:97-99`), and a merge re-synthesizes the keeper seconds after the link was reported inserted.
- Writing into the manual preamble is a product decision (Clean up then edits the user's area); see gate G2 in the fix plan. The existing test `LintServiceTests.cs:184` seeds pages without the sentinel and stays valid.
