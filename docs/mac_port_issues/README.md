# Issue drafts from the Pia.Mac port

Bugs in Pia.Wpf found while porting features to Pia.Mac (Mac Waves 21–22), each verified against `develop` @ `d8ea5434` on 2026-11-28 (by re-running an offline .NET harness on the unmodified WPF sources, or by code reading; each file says which). Drafts only: none is filed yet. One file per issue; the first line is the proposed issue title.

| File | Title |
|---|---|
| [`consent-negations-grant.md`](consent-negations-grant.md) | Spoken-consent classifier grants recording consent for sentences in which the speaker declines |
| [`routines-bad-day-or-month-blocks-pull.md`](routines-bad-day-or-month-blocks-pull.md) | One scheduled job with day 0 or month 13 stops every sync pull for good |
| [`routines-future-updatedat-repushed-every-cycle.md`](routines-future-updatedat-repushed-every-cycle.md) | A scheduled job with a future UpdatedAt is pushed again in every sync cycle |
| [`routines-monthly-yearly-clamp-extra-run.md`](routines-monthly-yearly-clamp-extra-run.md) | Monthly / yearly routine on the 29th–31st runs twice in the month after a short month |
| [`routines-ownerless-job-fires-everywhere.md`](routines-ownerless-job-fires-everywhere.md) | A routine without an owner device runs on every device that syncs it |
| [`routines-push-selection-text-compare.md`](routines-push-selection-text-compare.md) | Routine creates and edits made west of UTC are never pushed to the server |
| [`routines-pulled-one-off-armed-day-early.md`](routines-pulled-one-off-armed-day-early.md) | A one-off routine pulled from another device is armed a day early when it was authored east of UTC |
| [`routines-unknown-kind-runs-as-background-turn.md`](routines-unknown-kind-runs-as-background-turn.md) | A scheduled job with an unknown kind runs as a background assistant turn |
| [`routines-update-card-hides-new-grants.md`](routines-update-card-hides-new-grants.md) | The update-routine confirmation card hides the new write grants and the new query |
| [`speakers-counter-int-wrap.md`](speakers-counter-int-wrap.md) | Diarizer speaker counter wraps to "Speaker -2147483648" at the int limit |
| [`speakers-subnormal-embedding-confident-match.md`](speakers-subnormal-embedding-confident-match.md) | Diarizer gives a near-zero (subnormal) embedding another speaker's label as a confident match |
| [`vault-dedupe-slug-quadratic.md`](vault-dedupe-slug-quadratic.md) | Vault: `MarkdownVaultParser.DedupeSlug` is quadratic in repeated headings (one page can stall reads, the indexer and lint) |
| [`vault-lint-check-stale-type-name.md`](vault-lint-check-stale-type-name.md) | Vault lint: `CheckStale` reads the parsed `sources` value, which is a .NET type name, so every ingested page is flagged stale |
| [`vault-merge-reopens-hash-gate.md`](vault-merge-reopens-hash-gate.md) | Vault: a lint duplicate merge reopens the ingest hash gate, so every source of the merged-away page re-ingests |
| [`vault-missing-xref-lost-on-resynthesis.md`](vault-missing-xref-lost-on-resynthesis.md) | Vault lint: MissingXref appends its link into the AI-managed body, and the next re-synthesis drops it |
| [`vault-sources-line-unquoted.md`](vault-sources-line-unquoted.md) | Vault: the unquoted `sources:` line breaks a topic page for source names with ` #`, brackets or a comma (and the startup repair then loops) |
| [`vault-topic-identity-numbered-collide.md`](vault-topic-identity-numbered-collide.md) | Vault: `TopicIdentity` folds distinct numbered topics into one page ("Apollo 11" and "Apollo 13", "Windows 10" and "Windows 11") |

All drafts were re-checked on the WPF side on 2026-11-28 at `043b1de9`; each file ends with a **Re-check** section holding the corrections. The lead about `GetModifiedSinceAsync` is now [`routines-push-selection-text-compare.md`](routines-push-selection-text-compare.md). Fix plan: [2026-11-28-fix-plan.md](2026-11-28-fix-plan.md), tracked in [2026-11-28-fix-plan-checklist.md](2026-11-28-fix-plan-checklist.md).
