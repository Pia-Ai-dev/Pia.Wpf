# Diarizer gives a near-zero (subnormal) embedding another speaker's label as a confident match

**Status:** draft, written 2026-11-28 from the Pia.Mac port (Wave 22); verified against develop d8ea5434 (re-ran an offline .NET 10 harness that compiles the unmodified `SpeakerIdentificationService.cs`, `ISpeakerIdentificationService.cs` and `IEmbeddingExtractor.cs` from d8ea5434; the three files are unchanged since c1e73ce4). Not filed. Re-checked on the WPF side 2026-11-28 at `043b1de9`; corrections in **Re-check** below and in [2026-11-28-fix-plan.md](2026-11-28-fix-plan.md).
**Affects:** `src/Pia.Wpf/Services/LiveTranscription/SpeakerIdentificationService.cs` — `Identify`, `CosineSimilarity`, `SpeakerCentroid.NormalizeInPlace` on d8ea5434.

## What happens
`SpeakerIdentificationService` has no check on the embedding the extractor returns. If the vector is tiny (norm below about 1e-19, so most of its `float` squares underflow to zero), the `float` cosine is wrong: it comes out above 1 for a direction that is far away from the stored speaker. The segment then gets that speaker's label as a confident match (`BelowMatchThreshold = false`).

This is the service `DirectTranscriptionService` uses for consent-gated meeting transcription (with `maxSpeakers: 0`). A confident match on a speaker who has already granted consent means the segment is treated as that speaker's speech, so it is forwarded under their consent. How likely the Sherpa extractor is to return such a vector (for example for near-silent audio) is not known. The arithmetic accepts it whenever it does.

## Steps / evidence
Harness with a stub extractor that returns fixed vectors (dim 192):
1. Segment 1: `e0` (1 at index 0, zeros elsewhere). Result: "Speaker 1", new speaker.
2. Segment 2: `e[0] = 3.8e-23`, `e[1..191] = 2.6e-23`. The true cosine to `e0` (computed in double) is **0.105**, an angle of **84.0°**.

| matchThreshold | Segment 2 label | BelowMatchThreshold |
|---|---|---|
| 0.30 | Speaker 1 | false |
| 0.50 | Speaker 1 | false |
| 0.95 | Speaker 1 | false |

The expected result is a new speaker ("Speaker 2") or no label, at every threshold.

## Cause
- `SpeakerIdentificationService.cs:234-248` (`CosineSimilarity`): `normA += a[i] * a[i]` sums `float` squares. For the vector above, the 191 squares of 2.6e-23 (6.8e-46) round to 0 and the one square of 3.8e-23 rounds to the smallest subnormal (1.4e-45). `MathF.Sqrt(normA)` is then about 3.7e-23, smaller than the true norm (3.6e-22), and `dot / denominator` is 1.015.
- The only guard is `denominator == 0` (`:247`). It catches a vector whose squares all become 0, but not one where a single square is left as a subnormal.
- `Identify` (`:68`, `:87`) passes the raw extractor output straight to the cosine and treats `bestSim >= _matchThreshold` as a confident match.
- The same tiny vector would also be stored as a centroid without being normalized when it registers first: `NormalizeInPlace` (`:285-292`) returns early for `norm <= 1e-12f`.

## Suggested fix
Check the embedding at the top of `Identify`, before the lock. Accept it only if its length equals `_extractor.Dim`, every element is finite, and the norm, with the squares summed in `double` (`(double)v * v`), is finite and above 1e-12 (the bound `NormalizeInPlace` already uses). Otherwise return "no speaker" (an empty label, no registration, no centroid update) and log it without the vector. With this check every accepted vector has an accurate norm and every stored centroid has unit length. Keep the existing `float` arithmetic for accepted vectors so the results for valid input do not change. Tests to add: the vector above after `e0`, and the reverse order (tiny first, then `e0` must become "Speaker 1").

`AdaptiveSpeakerIdentificationService` (used for the Teams attendee when "smart speaker detection" is on) is not affected in this way, judging from the code: its `Normalize` leaves the tiny vector unnormalized, and `RunningCentroid.Similarity` then returns about 0, so the vector does not match. Not run in the harness.

## Mac side
Fixed in Pia.Mac `Packages/PiaKit/Sources/PiaKit/Meetings/Speakers/SpeakerIdentificationService.swift` (`isUsable`: exact dimension, finite elements, a `Double` norm above 1e-12, and a finite non-zero `Float` sum of squares; a refused vector gets a nil label). A differential over 300,000 random streams shows the same results as WPF for valid input.

## Re-check
- Reproduced at all three thresholds; the adaptive service gives a new "Speaker 2" (no match), as the draft predicted.
- Reverse order also fails: tiny vector first, then `e0` — the real voice merges into the tiny speaker's "Speaker 1", because the tiny centroid is stored unnormalized.
- A NaN element registers a phantom speaker with a NaN centroid that never matches; the same validity check covers it.
- `NormalizeInPlace:288` squares in `float` before widening, so its double sum does not help. Production caller: `LiveTranscriptionEngineService.cs:183` (VAD-gated segments). Tests need a fixed-vector extractor in `SpeakerIdentificationTestDoubles.cs`.
