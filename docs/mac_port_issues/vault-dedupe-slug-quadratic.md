# Vault: `MarkdownVaultParser.DedupeSlug` is quadratic in repeated headings (one page can stall reads, the indexer and lint)

**Status:** draft, written 2026-11-28 from the Pia.Mac port (Wave 22); verified against develop d8ea5434 (offline harness: the real `MarkdownVaultParser` compiled against YamlDotNet 18.1.0, Release build). Not filed. Re-checked on the WPF side 2026-11-28 at `043b1de9`; corrections in **Re-check** below and in [2026-11-28-fix-plan.md](2026-11-28-fix-plan.md).

**Affects:** `src/Pia.Wpf/Infrastructure/Vault/MarkdownVaultParser.cs` (`Parse`, `DedupeSlug`).

## What happens
Each `## Heading` gets a document-unique slug. For a repeated heading, `DedupeSlug` probes `-2`, `-3`, … from 2 every time. N identical headings cost about N²/2 hash-set probes. Every vault read parses the whole file, so a single large page with many equal headings stalls every reader: the indexer, recall, ingest's page reads, and lint, which reads every page.

Such pages are realistic. Examples are a long log or import with a `## Notes` or `## Update` per entry, or a pasted export.

## Steps / evidence
Parse a page of N repetitions of `## Notes\nx\n`:

| N headings | page size | parse time |
|---|---|---|
| 1,000 | 10 KiB | 57 ms |
| 2,000 | 21 KiB | 203 ms |
| 4,000 | 42 KiB | 448 ms |
| 8,000 | 85 KiB | 1,290 ms |
| 16,000 | 171 KiB | 5,145 ms |

The time roughly quadruples per doubling. The Mac measured the same algorithm at 125,000 headings and it did not return within 3 minutes.

## Cause
`MarkdownVaultParser.cs:145-159`: `var n = 2; while (!assigned.Add($"{slug}-{n}")) n++;` restarts at 2 for each duplicate. It is called once per heading at `:83`.

## Suggested fix
Keep a per-base cursor next to `assignedSlugs`: `Dictionary<string, int> nextSuffix`. Start the probe at `nextSuffix.GetValueOrDefault(slug, 2)` and store `n + 1` afterwards. The result is identical: slots below the cursor are already taken, and a natural heading such as `notes-5` that took a slot earlier is still skipped by the `Add` probe. The Mac compared the old and new loops on 20,000 random documents with 0 slug differences, and 200,000 headings parse in about 60 ms.

## Mac side
Fixed on the Mac in V07 with exactly this cursor (`Packages/PiaKit/Sources/PiaKit/Vault/MarkdownVaultParser.swift:126-138`). Both clients must keep producing the same slugs, because section references (`path#slug`) cross clients.

## Re-check
- Reproduced (timings within 30 % of the table). The cursor gave 0 differences over 20,000 random documents including natural `notes-2` / `notes-2-2` headings; 200k duplicates parse in 48 ms. Pinned tests `MarkdownVaultParserTests.cs:30-47` still pass.
