# Vault: the unquoted `sources:` line breaks a topic page for source names with ` #`, brackets or a comma (and the startup repair then loops)

**Status:** draft, written 2026-11-28 from the Pia.Mac port (Wave 22); verified against develop d8ea5434 (offline harness: the real `MarkdownVaultParser`, `SourcesProvenance` and `VaultSlug` compiled against YamlDotNet 18.1.0, plus verbatim copies of the private `WriteSourcesLine` / `ReplaceKeyLine` / `TryFindFrontmatterBlock` and the `VaultRepairService` predicate; the repair loop itself is from code reading). Not filed. Re-checked on the WPF side 2026-11-28 at `043b1de9`; corrections in **Re-check** below and in [2026-11-28-fix-plan.md](2026-11-28-fix-plan.md).

**Affects:** `src/Pia.Wpf/Services/Wiki/IngestService.cs` (`WriteSourcesLine`, `RewriteSourcesFrontmatterAsync`), `src/Pia.Wpf/Services/Wiki/SourcesProvenance.cs` (`ParseFlowList`), `src/Pia.Wpf/Services/Wiki/VaultRepairService.cs` (`RepairUnparseableTopicPagesAsync`), `src/Pia.Wpf/Bootstrapper.cs` (startup call).

## What happens
Ingest records provenance as `sources: [a, b]` with each source path pasted in as is. Two kinds of file names in `sources/` break this:
- **` #`, `[`, `]`, `{`, `}`** (for example `Meeting #3.txt`, `[draft].md`). The line is no longer valid YAML. The page loses its whole frontmatter (no title, id or category), and at the next launch `VaultRepairService` archives and deletes the page and drops the ingest state. The reconcile re-ingests the source, which writes the same broken line again. This repeats at every launch. Each round costs LLM calls (one extraction plus the syntheses), mints a new page `id` and overwrites the only archive copy, which holds the user's manual preamble (`memory/.archive/<name>` is written by plain name).
- **`, `** (for example `a, b.txt`). The YAML stays valid, but every reader splits the item into two refs. The real ref never survives a read. Removing the source never matches it, so the page keeps the two bogus refs. A later re-synthesis from another source reads `sources/a` and `b.txt`, finds neither, and drops this source's text from the page without a warning. The Vault view's "pages citing" lists miss it too.

## Steps / evidence
A synthesized page built the way `SynthesizePageAsync` builds it, parsed by the real parser:

| `sources:` line written | frontmatter keys | repair predicate | `ReadSourceRefs` |
|---|---|---|---|
| `[sources/notes.txt, sources/plan.md]` | 9 | false | 2 refs, correct |
| `[sources/Meeting #3.txt]` | 0 | **true** | `sources/Meeting #3.txt` |
| `[sources/[draft].md]` | 0 | **true** | `sources/[draft].md` |
| `[sources/{x}.md]` | 0 | **true** | `sources/{x}.md` |
| `[sources/notes.txt, sources/Q3 review #2.md]` | 0 | **true** | 2 refs |
| `[sources/a, b.txt]` | 9 | false | **`sources/a` and `b.txt`** |

Nothing sanitizes a source name before ingest (`AutoIngestService.Normalize` only trims and fixes slashes).

## Cause
- `IngestService.cs:835` and `:881` build the line with `"sources: [" + string.Join(", ", refs) + "]"`: no quoting or escaping.
- `SourcesProvenance.cs:76` splits on `,`.
- `MarkdownVaultParser.cs:118` turns a `YamlException` into empty frontmatter. `VaultRepairService.cs:48-50` treats that as corrupt, and `:63` overwrites the archive copy (`Bootstrapper.cs:329-337` runs it at every start).

## Suggested fix
- Write each ref as a YAML double-quoted scalar (`"sources/Meeting #3.txt"`, escape `\` and `"`), in both writers.
- Teach `ParseFlowList` to read quoted items and only split on commas outside quotes, while still accepting today's unquoted lines.
- Order matters, because the Mac reads and writes the same pages: ship the tolerant reader in both clients before either writer quotes.
- Independently, make the repair ignore a failure that comes only from the `sources:` line (re-parse the block without it), archive under a unique name, and never repair the same page twice in a row.

## Mac side
The Mac writes the same unquoted line (`Packages/PiaKit/Sources/PiaKit/Wiki/IngestService.swift:1053`) and has the same comma split (`SourcesProvenance.swift`). Its reader never depends on YAML for `sources:`, and it has no startup repair (not ported, because of this loop), so on the Mac only the comma case bites. Quoting needs the coordinated change above.

## Re-check
- Reproduced every row. Only interior ` #`, `[`, `]`, `{`, `}` and `,` matter; `x#y`, `a: b`, `&`, `*`, `!` and quotes mid-ref are harmless.
- The loop needs auto-ingest on and a provider (`AutoIngestService.cs:203-207`, `:256`). The repair itself is unconditional, so with auto-ingest off the page is archived and deleted without a loop.
- `id` churn starts before any repair: with an empty parsed frontmatter, `VaultFrontmatter.BuildPreserving` mints a new `id` and `created` on every re-synthesis.
- `ConsentFrontMatter.cs:132` is a second `ParseFlowList` consumer and already has `Unquote` (`:267`) and `SplitOutsideQuotes` (`:204`) to promote into `SourcesProvenance`.
- Today's reader keeps the quotes on a quoted line, so the reader-first ordering is required. Quote only when needed so plain refs stay byte-identical, and do not reuse `VaultYaml.EncodeScalar`, which collapses whitespace.
