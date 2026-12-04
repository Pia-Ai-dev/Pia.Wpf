# Vault: `TopicIdentity` folds distinct numbered topics into one page ("Apollo 11" and "Apollo 13", "Windows 10" and "Windows 11")

**Status:** draft, written 2026-11-28 from the Pia.Mac port (Wave 22); verified against develop d8ea5434 (offline harness: the real `TopicIdentity` and `VaultSlug` compiled and run on 26 name pairs; the ingest effect is from code reading). Not filed. Re-checked on the WPF side 2026-11-28 at `043b1de9`; corrections in **Re-check** below and in [2026-11-28-fix-plan.md](2026-11-28-fix-plan.md).

**Affects:** `src/Pia.Wpf/Infrastructure/Vault/TopicIdentity.cs` (`Canonicalize`), `src/Pia.Wpf/Services/Wiki/IngestService.cs` (ingest pre-pass, `BuildTopicIndexAsync`).

## What happens
Ingest maps each discovered subject to a page through `TopicIdentity.Canonicalize`. The key drops a trailing all-digit word and trailing "form" words (`services`, `software`, `group`, `holding`, …), and keeps only `[a-z0-9]`. Distinct things therefore share a key:
- Across runs, a source about "Apollo 13" is synthesized into the existing "Apollo 11" page, under the title "Apollo 11". The new topic never gets a page of its own.
- Within one run, the second subject is dropped (`claimedSlugs`) and its facts go into the first subject's page.

## Steps / evidence
`Canonicalize` on pairs of different things. Each pair below gets the same key:

| Pair | Key |
|---|---|
| Apollo 11 / Apollo 13 | `apollo` |
| Sprint 12 / Sprint 13 | `sprint` |
| Windows 10 / Windows 11 | `windows` |
| Python 2 / Python 3 | `python` |
| Release 2.0 / Release 3.1 | `release` |
| Besprechung 2026-09-01 / Besprechung 2026-10-05 | `besprechung` |
| ISO 9001 / ISO 27001 | `iso` |
| Room 101 / Room 102 | `room` |
| Anna Meier (Kassel) / Anna Meier (Fulda) | `anna-meier` |
| SAP Services / SAP Software | `sap` |
| ACME Group / ACME Holding | `acme` |

Of 20 Latin-script pairs of different things, 19 collide; only "Q3 2026" / "Q4 2026" stay apart. The intended folds (DAX 40 / DAX, Meta / Meta Platforms, Azure OpenAI / … Service, The Beatles / Beatles) were left out of that count.

Non-Latin titles (北京 / Москва, 東京 / Αθήνα) also collide, but earlier: `VaultSlug.Slugify` already maps every one of them to `section`, so they share the page path itself (a related, separate slug problem).

## Cause
- `TopicIdentity.cs:46-56`: `IsDroppable` strips any trailing `word.All(char.IsAsciiDigit)` and the suffix list. Parentheticals are removed at `:41`.
- `IngestService.cs:190-205` reuses the identity's slug. `IngestService.cs:688-715` builds the map from existing pages' titles.

## Suggested fix
A pure `Canonicalize(string)` cannot both keep the intended folds pinned by `TopicIdentityTests.cs:11,14,15,17` and `IngestServiceTests.cs:300-312` (DAX / DAX 40, NASDAQ / NASDAQ 100, Pia / Pia (…), Acme Corp / Acme Corporation) and split the pairs above. Consult the page index instead:
- Keep `Canonicalize` as the loose key and add `TopicIdentity.Strict` (keeps numbers, parentheticals and form words).
- Match an exact strict key first; fold onto a loose match only when the existing page is the bare form (its strict key equals its loose key). DAX 40 folds into DAX; Apollo 13 does not fold into Apollo 11.
- Add a regression set of numbered names to the identity and ingest tests.

The key is never persisted and page paths come from `VaultSlug.Slugify`, so no slugs move; content already filed under the wrong page stays there.

## Mac side
The Mac's Linter treats identity-equal pairs as flag-only "possible duplicate" findings, never as a merge (V07). Its ingest still collapses on the same key for WPF parity (`Packages/PiaKit/Sources/PiaKit/Wiki/IngestService.swift:544`, `:912`), so it has the same bug at ingest.

## Re-check
- Reproduced; `iPhone 15` / `16` and `Windows` / `Windows 11` also collide.
- C++ / C# is a `VaultSlug` collision (both slugify to `c`), not an identity one; it belongs with the non-Latin slug problem. The key alphabet is `[a-z0-9-]`.
- Ship in the same wave as the Mac, or the two clients file the same source onto different pages.
