# Vault lint: `CheckStale` reads the parsed `sources` value, which is a .NET type name, so every ingested page is flagged stale

**Status:** draft, written 2026-11-28 from the Pia.Mac port (Wave 22); verified against develop d8ea5434 (offline harness: the real `MarkdownVaultParser` compiled against YamlDotNet 18.1.0, plus a verbatim copy of `LintService.ParseFlowList`). Not filed. Re-checked on the WPF side 2026-11-28 at `043b1de9`; corrections in **Re-check** below and in [2026-11-28-fix-plan.md](2026-11-28-fix-plan.md).

**Affects:** `src/Pia.Wpf/Services/Wiki/LintService.cs` (`CheckStale`, private `ParseFlowList`).

## What happens
Ingest writes `sources:` as a YAML flow list. The parser turns non-scalar values into `value.ToString()`, so `Frontmatter["sources"]` is `System.Collections.Generic.List`1[System.Object]`. `CheckStale` parses that string as the source list, so on every page that has a `sources:` line it reports one Stale finding: "references missing source 'System.Collections.Generic.List`1[System.Object]'".

The reverse is the real loss: a page that cites a source that really was deleted is never flagged, because the real refs are never read. The Stale check is noise on every ingest-written topic page and silent on actual staleness.

## Steps / evidence
Pages built the way `SynthesizePageAsync` writes them, parsed by the real parser:

| `sources:` line | `Frontmatter["sources"]` | `CheckStale` checks |
|---|---|---|
| `[sources/notes.txt, sources/plan.md]` | ``System.Collections.Generic.List`1[System.Object]`` | that one string (never exists → Stale) |
| `[sources/notes.txt]` | same | same |
| `[]` (all sources removed) | same | same |

`SourcesProvenance.ReadSourceRefs` on the same pages returns the correct refs.

## Cause
- `LintService.cs:222` reads `page.Doc.Frontmatter["sources"]` and parses it at `:228` with the private `ParseFlowList` (`:566`).
- `MarkdownVaultParser.cs` `ParseFrontmatter` (`_ => value.ToString()`) flattens the list. `IngestService.cs` and `SourcesProvenance.cs` already document this and read the raw line instead.

## Suggested fix
In `CheckStale`, use `SourcesProvenance.ReadSourceRefs(page.Doc.RawText)` and delete the private `ParseFlowList` copy. Add a lint test with a page that cites one existing and one missing source, expecting exactly one finding.

## Mac side
The Mac's Linter reads the refs with `SourcesProvenance.readSourceRefs` on the raw text (V07), so it reports only really missing sources.

## Re-check
- Reproduced. The existing test `LintServiceTests.cs:156-166` passes only because the type-name string also does not exist.
- Impact is log spam: Stale findings reach the user only as `memory/log.md` lines; the Clean up dialog shows only Duplicate and MissingXref (`VaultViewModel.cs:942`).
- Until `vault-sources-line-unquoted.md` is fixed, comma-named sources will give false Stale findings after this fix.
