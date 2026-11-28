# Spoken-consent classifier grants recording consent for sentences in which the speaker declines

**Status:** draft, written 2026-11-26 from the Pia.Mac port (Wave 21/22), re-checked 2026-11-28: `NamedConsentClassifier.cs`, `ConsentLexicon.cs` and `Similarity/` are unchanged between `c1e73ce4` (where every sentence below was run) and develop `d8ea5434`. Not filed.
**Affects:** `src/Pia.Wpf/Services/Consent/NamedConsentClassifier.cs` + `ConsentLexicon.cs` on develop `d8ea5434`. The Mac port (`Packages/PiaKit/Sources/PiaKit/Meetings/Consent/NamedConsentClassifier.swift` in Pia.Mac) started as a 1:1 port: every sentence below gave the same result on both clients before the Mac added its stricter pass.

## What happens
The classifier grants recording consent (`IsConsent = true`, confidence 0.95, the crisp tier) for sentences in which the speaker declines to be recorded. A grant marks the speaker as consenting, so their utterances are forwarded to the transcript.

## Evidence
The real WPF sources (`NamedConsentClassifier.cs`, `INamedConsentClassifier.cs`, `ConsentLexicon.cs`, `Similarity/Levenshtein.cs`, unmodified, read from `c1e73ce4`) were compiled into a console harness on .NET 10 (macOS) and called with `TargetSpeechLanguage.EN`. Only the logger, `SafeLog.SensitiveDebug` and the `TargetSpeechLanguage` enum were stubbed.

| Result | Sentence |
|---|---|
| grant 0.95 | my name is John Doe and I wouldn't accept recording by Pia |
| grant 0.95 | my name is John Doe and I wouldn't accept this meeting being recorded by Pia |
| grant 0.95 | my name is John Doe and I accept nothing recorded by Pia |
| grant 0.95 | my name is John Doe and I nott accept that this meeting gets recorded by Pia |
| grant 0.95 | my name is John Doe and I accept, but not recorded by Pia |
| grant 0.95 | my name is John Doe and I accept, but I do not want to be recorded by Pia |
| grant 0.95 | my name is John Doe and I accept the agenda. Recording by Pia? No. |
| grant 0.95 | my name is John Doe and I shouldn't accept that this meeting gets recorded by Pia |
| grant 0.95 | my name is John Doe and I couldn't accept that this meeting gets recorded by Pia |
| grant 0.95 | my name is John Doe and I didn't accept that this meeting gets recorded by Pia |
| grant 0.95 | my name is John Doe and I mustn't accept that this meeting gets recorded by Pia |
| grant 0.95 | my name is John Doe and I isn't accept that this meeting gets recorded by Pia (ungrammatical; shows the token is not a negation) |

Controls from the same run, all refused with `MissingComponent = Acceptance`: "I do not accept that …", "I would not accept …", "I won't accept …", "I can't accept …", "I never accept …", "I refuse to accept …", "I accept no recording by Pia", and the existing test sentence "I agree to the agenda but I do not consent to this being recorded by Pia". The positive control ("I accept that this meeting gets recorded by Pia") grants at 0.95.

## Likely causes (from reading the lexicon; not confirmed by a debugger)
1. **Negated modals are missing from the English negation list.** It has `not`, `don't`, `doesn't`, `never`, `won't`, `cannot`, `can't`, `refuse…`, but none of `wouldn't`, `shouldn't`, `couldn't`, `didn't`, `isn't`, `mustn't` (all six grant in the run above; `wasn't`, `aren't`, `haven't` were not tested). The spelled-out "would not accept" refuses.
2. **`nothing` is not a negation**, while `no` is ("I accept no recording" refuses, "I accept nothing recorded" grants).
3. **A misspelled negation is not repaired** (`nott`), although acceptance words are repaired within one edit. The fuzzy rule helps a grant and never a refusal.
4. **A negation after a clause boundary is out of scope.** The guard looks at the acceptance clause only, so "I accept, but not recorded by Pia" and "I accept the agenda. Recording by Pia? No." grant: the acceptance and the Pia / recording reference are found anywhere in the utterance, but only a negation next to the acceptance word counts.

## Suggested direction
Fail closed where the negation really targets the recording: when an utterance holds a negation between the acceptance word and the end of the recording / Pia reference (or a trailing bare "no"), refuse. Add the negated modals and `nothing` (and the German / French counterparts: `würde nicht`, `nichts`, `rien`, `ne … rien`) to the lexicons, and add a doubled-letter rule for short negations (`nott`, `niie`, `ppas`). **Do not extend the one-edit repair to negations** (measured on the Mac port, Wave 22: Levenshtein ≤ 1 turns French `par` into `pas` and refuses every consent with "par Pia"; appending the modals to the strong list refuses sentences with "would" / "must"). New words are best matched exactly, in a pass that can only refuse. A false refusal only costs the speaker a repeat of the sentence; a false grant records someone who said no. **Caveat from the Mac (2026-11-28):** a blanket "any negation after the acceptance" rule is too strict in practice: on 125 benign sentences it cut grants from 101 (WPF) to 43, refusing plain tails such as ", no problem.", ", isn't it?", ", kein Problem.", ", non ?" and "without reservation, recording by Pia". The Mac is narrowing its answer-word and `without` windows for that reason; a WPF fix should include such tails as must-grant tests.

## Mac side
Pia.Mac is stricter than WPF in its negation guard only: one Mac-only pass (`NegationFlags.strictRefuses`) runs before the unchanged WPF guard and can only refuse, so the Mac result is WPF's result or a refusal. Of 109 probe sentences (en / de / fr), 91 are refused on the Mac and granted by the real WPF classifier; the table is `macRefusesWpfGrants` in `Packages/PiaKit/Tests/PiaKitTests/Meetings/NamedConsentClassifierTests.swift`. Classes: negated modals and their apostrophe-less / split forms (`wouldnt`, `don t`); `nothing` / `nichts` / `rien`; a negation in another clause; a trailing answer ("Recording by Pia? No."); `no way`, `by no means`, `keineswegs`, `hors de question`; `without` / `ohne` / `sans` / `against` / `gegen` / `opt out` right before the recording word. Still granted by both clients: hyphenated "no-way" / "opt-out", "without the audio recording by Pia", "please stop the recording by Pia", French `plus` without `ne`, German "ungern", "do'nt", and a misspelt negation captured into the name ("I'm John nevver, and I accept …"). A build that handles consent sentences in several languages must stop its language loop at the first language that grants. Per the owner (2026-11-28) the Mac will relax its answer-word and `without` windows (see the caveat above) while staying refuse-only.
