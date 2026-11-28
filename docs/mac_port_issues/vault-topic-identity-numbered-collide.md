# Vault: `TopicIdentity` folds distinct numbered topics into one page ("Apollo 11" and "Apollo 13", "Windows 10" and "Windows 11")

**Status:** draft, written 2026-11-28 from the Pia.Mac port (Wave 22); verified against develop d8ea5434 (offline harness: the real `TopicIdentity` and `VaultSlug` compiled and run on 26 name pairs; the ingest effect is from code reading). Not filed.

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
| C++ / C# | `c` |

Of 20 Latin-script pairs of different things, 19 collide; only "Q3 2026" / "Q4 2026" stay apart. The intended folds (DAX 40 / DAX, Meta / Meta Platforms, Azure OpenAI / … Service, The Beatles / Beatles) were left out of that count.

Non-Latin titles (北京 / Москва, 東京 / Αθήνα) also collide, but earlier: `VaultSlug.Slugify` already maps every one of them to `section`, so they share the page path itself (a related, separate slug problem).

## Cause
- `TopicIdentity.cs:46-56`: `IsDroppable` strips any trailing `word.All(char.IsAsciiDigit)` and the suffix list. Parentheticals are removed at `:41`.
- `IngestService.cs:190-205` reuses the identity's slug. `IngestService.cs:688-715` builds the map from existing pages' titles.

## Suggested fix
- Stop dropping a trailing number, or only drop it when the stripped name already exists as a page (the "DAX 40" → "DAX" case) and no other numbered sibling exists.
- Drop a form word only when it is the last word after a company-like name, and never collapse two different form words onto each other ("SAP Services" vs "SAP Software").
- Keep parenthetical qualifiers.
- Add a regression set of numbered names to the identity tests.

## Mac side
The Mac's Linter treats identity-equal pairs as flag-only "possible duplicate" findings, never as a merge (V07). Its ingest still collapses on the same key for WPF parity (`Packages/PiaKit/Sources/PiaKit/Wiki/IngestService.swift:544`, `:912`), so it has the same bug at ingest.
