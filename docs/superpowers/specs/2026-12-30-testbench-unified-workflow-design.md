# TestBench unified workflow design

Approved scope (2026-12-30): reuse the existing Simulator/Emulator flowchart and common WPF layout, link it to actual editing and execution, introduce branch and repeat in verified stages.

## Approaches
1. Display-only flowchart: lower risk, but duplicates state and does not meet the requested editing/execution linkage.
2. Shared canvas presentation/adapter with authoritative TestBench profile and Framework compiler/runner: chosen. Preserve legacy apps and workflow semantics.
3. Replace the current runtime with a general graph interpreter: rejected for now because pending SECS ACKs, PLC writes, timing and audit identities could silently change.

## UI phase
Common NexaForge/NexaFramework theme/resources at compatible target, existing layout and interactions where practical. Top project/connection/run controls; left group/search/skip; center workflow graph and sequence/signal charts; right authoritative property/condition/validation editor; lower observed communication/evidence/results. Keep one authoritative saved profile; graph nodes reference stable original step indexes, changes apply to draft/undo/redo/validate/save, and execution uses the exact validated source. Graph positioning must not imply execution order changed. Show observed status only; skipped/not attempted never passed. Dark theme, keyboard access, 96/144 dpi. Avoid breaking legacy net48/VS2019 builds.

## Engine stages
Phase 1 deterministic bounded expansion from validated draft, stable source step and occurrence identifiers; execute selected supported blocks through the existing Framework compiler/runner. Mode-based branch and bounded repeat of safe informational or read-only blocks only if validated; no arbitrary live predicates, writes, protocol retries or omission of obligatory ACK/criteria/timer anchors. Report omitted branches as not run. Legacy linear profiles unchanged. A future occurrence-aware runtime must handle observed-condition branching and repeated protocol action semantics with validated pairing, timing and audit evidence. Reject unsupported imported native control flow rather than approximating.

## Verification and deployment
C#/.NET only. Work in isolated clone based on dbe686e; no edits to ongoing 24h candidate or PR172. No physical equipment, unapproved network or model calls, no authorization changes or private asset release. Native Windows TDD for UI and engine; actual synthetic/fake/loopback execution evidence, then integrate and run full serial suite and package smoke. Hosted private-dependency evidence gate must pass before merge. Remote branch only after validated candidate; never overwrite concurrent work.