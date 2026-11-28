# Fix plan checklist: Pia.Mac port issues

Plan: [2026-11-28-fix-plan.md](2026-11-28-fix-plan.md). Tick each box in the commit that lands that step.

**Effort:** `XS` under a day, no new types · `S` 1–2 days · `M` 3–5 days, new types or a new surface · `L` a week or more, a new subsystem.
**Value:** `High` user-visible or a real risk closed · `Med` worthwhile, not headline · `Enabler` little standalone value, unblocks a High.

## Decision gates

| Gate | Question | Blocks |
|---|---|---|
| G1 | Does the Mac ship the tolerant `sources:` reader first, and in which wave? | E4b |
| G2 | May Clean up write into the manual preamble? | E3 (xref part) |
| G3 | Strict-then-loose topic identity, and the reverse-order rule? | E5 |
| G4 | Server: reject or clamp a future `updatedAt`, and with what window? | B1 |

## A. Routines and sync (WPF)

- [x] **A0 Correct the drafts.** Fold the corrections from the plan into the issue drafts and file the README lead as its own issue. *Deps:* — · *Effort:* XS · *Value:* Enabler
- [ ] **A1 Push selection by UTC instant.** `GetModifiedSinceAsync` filters by `ToUniversalTime()` in C#, so routine edits made west of UTC are pushed. *Deps:* — · *Effort:* XS · *Value:* High
- [ ] **A2 Total recurrence calculator.** Clamp the next period from the original day, and return `Never` for an out-of-range day / month or an undefined recurrence. *Deps:* — · *Effort:* XS · *Value:* Med
- [ ] **A3 Fail-closed kind dispatch.** Explicit dispatch arms plus a due-query filter, so unknown kinds and recurrences never run. *Deps:* A2 · *Effort:* XS · *Value:* Med
- [ ] **A4 Per-row pull isolation.** A throwing row is skipped and counted instead of stopping the page and the cursor. *Deps:* A2 · *Effort:* S · *Value:* Med
- [ ] **A5 Owner stamping.** Mint the device id on create, stamp NULL owners once at first sync, then treat a NULL owner as not runnable. *Deps:* — · *Effort:* S · *Value:* High
- [ ] **A6 Update card shows the resulting job.** The confirmation card lists the resulting query, schedule and grants, and warns on delete-like grants. *Deps:* — · *Effort:* S · *Value:* High
- [ ] **A7 UTC-kind SpecificDate.** Convert the Kind (not the instant) before `.Date`, so pulled one-offs arm on the right day. *Deps:* — · *Effort:* XS · *Value:* Med

## B. Server

- [ ] **B1 Clamp future `updatedAt`.** The server rejects or clamps stamps ahead of its clock, so a skewed peer cannot drop edits at push. *Deps:* G4 · *Effort:* S · *Value:* Med

## C. Consent

- [ ] **C1 Refuse-only negation pass.** Add pre-verb contractions, a negation check on the recording / Pia target, the trailing-answer rule and must-grant tests. *Deps:* — · *Effort:* S · *Value:* High

## D. Speakers

- [ ] **D1 Embedding validity gate.** Refuse embeddings with the wrong dimension, non-finite elements or a tiny norm before matching. *Deps:* — · *Effort:* XS · *Value:* Med
- [ ] **D2 Counter bound.** No label at `int.MaxValue` instead of wrapping to negative. *Deps:* — · *Effort:* XS · *Value:* Med

## E. Vault

- [ ] **E1 Slug cursor.** A per-base suffix cursor in `DedupeSlug`, linear and with identical output. *Deps:* — · *Effort:* XS · *Value:* Med
- [ ] **E2 CheckStale reads raw refs.** Use `SourcesProvenance.ReadSourceRefs` and delete the private parser. *Deps:* — · *Effort:* XS · *Value:* Med
- [ ] **E3 Vault mutations under the ingest lock.** Merge and See-also go through `AutoIngestService._serial`, the merge rewrites `TouchedPages`, and See-also lands above the sentinel. *Deps:* G2 for the xref part · *Effort:* S · *Value:* High
- [ ] **E4a Tolerant `sources:` reader.** Quote-aware split and unquote, still reading unquoted lines. *Deps:* — · *Effort:* XS · *Value:* Enabler
- [ ] **E4b Quoting `sources:` writer.** Quote a ref only when it needs it, at both write sites. *Deps:* E4a, G1 · *Effort:* XS · *Value:* High
- [ ] **E4c Repair hardening.** Skip pages broken only by `sources:` and archive under a unique name. *Deps:* — · *Effort:* XS · *Value:* High
- [ ] **E5 Strict-then-loose topic identity.** Numbered and qualified topics get their own pages, and the intended folds stay. *Deps:* G3 · *Effort:* M · *Value:* High

## Suggested order

1. A0, then A1, C1, E4c, E2, E1: cheap and decisive, and A1, C1 and E4c close the High risks.
2. A2, then A3 and A4: one calculator change feeds all three.
3. A6 and A5: authority and duplicate-run risks.
4. D1, D2, A7.
5. E4a now; E4b once G1 clears.
6. E3 after G2.
7. E5 after G3, in a wave coordinated with the Mac.
8. B1 in the Pia repo after G4.
