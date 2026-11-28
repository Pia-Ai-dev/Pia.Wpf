# Diarizer speaker counter wraps to "Speaker -2147483648" at the int limit

**Status:** draft, written 2026-11-28 from the Pia.Mac port (Wave 22); verified against develop d8ea5434 (re-ran an offline .NET 10 harness that compiles the unmodified `SpeakerIdentificationService.cs` from d8ea5434, unchanged since c1e73ce4; the adaptive service was checked by reading the code). Not filed. Low severity: this is a latent defect. With today's callers the counter can only get near the limit after about 2^31 registered speakers. Re-checked on the WPF side 2026-11-28 at `043b1de9`; corrections in **Re-check** below and in [2026-11-28-fix-plan.md](2026-11-28-fix-plan.md).
**Affects:** `src/Pia.Wpf/Services/LiveTranscription/SpeakerIdentificationService.cs` — `Identify`, `ContinueNumberingAfter`; `AdaptiveSpeakerIdentificationService.cs` — `ProcessEmbedding`, `RunPassUnderLock`, `ContinueNumberingAfter` on d8ea5434.

## What happens
The speaker counter is an `int` that is incremented without a bound check. The build does not enable checked arithmetic, so at `int.MaxValue` the next new speaker is called "Speaker -2147483648", and the next ones count up from there.

Speaker labels are keys for consent, renames and revocations. `DirectTranscriptionService.HighestSpeakerNumber` reads earlier labels with `NumberStyles.None`, so it cannot parse a negative label and skips it. On a retry the new session therefore continues from 2147483647 again, wraps again, and reissues "Speaker -2147483648". That reuses a label from an earlier session, which is exactly what the comment at `DirectTranscriptionService.cs:348-350` says must not happen ("a reused number would let a rename or a revocation reach a second person").

## Steps / evidence
Harness, `SpeakerIdentificationService` with a stub extractor, threshold 0.50, three orthogonal voices:
1. `ContinueNumberingAfter(int.MaxValue - 1)`.
2. Three segments, one per voice. Labels: `Speaker 2147483647`, `Speaker -2147483648`, `Speaker -2147483647`.

## Cause
- `SpeakerIdentificationService.cs:123` `_counter++` and `:197-200` `ContinueNumberingAfter` (only `Math.Max`, no upper bound).
- `AdaptiveSpeakerIdentificationService.cs:165` and `:324` `++_speakerCounter`; `:429-432` `ContinueNumberingAfter`.
- `DirectTranscriptionService.cs:767-780` `HighestSpeakerNumber` ignores labels it cannot parse, so it never sees a wrapped label.

## Suggested fix
Before incrementing, check `if (_counter == int.MaxValue)` and fail closed: assign no label for that segment and do not register a speaker (in the manual service, return an empty label, as an unplaceable segment would get), and log a warning. Apply the same check to both increments in the adaptive service. As an alternative, wrap the increment in `checked` and handle the exception in the same fail-closed way. Add a test: `ContinueNumberingAfter(int.MaxValue - 1)` followed by two new voices gives "Speaker 2147483647" and then no label.

## Mac side
Pia.Mac `Packages/PiaKit/Sources/PiaKit/Meetings/Speakers/SpeakerIdentificationService.swift` clamps `continueNumberingAfter` to `Int(Int32.max)` (`maxCounter`) and returns a nil label once the counter is at that limit, instead of wrapping. This is a deliberate difference from WPF that only shows at the limit.

## Re-check
- Reproduced for both services; `int.TryParse("-2147483648", NumberStyles.None)` is false; no `CheckForOverflowUnderflow` anywhere.
- The `DirectTranscriptionService.cs` comment is at `:349-350`.
- The adaptive `ContinueNumberingAfter` has no production caller: its only caller (`DirectTranscriptionService.cs:351`) never uses the adaptive service (`ShouldUseAdaptiveDiarizer` is hard-coded `false`, `:1079`). A null label is dropped by the forward loop (`ConsentForwardLoop.cs:257`).
