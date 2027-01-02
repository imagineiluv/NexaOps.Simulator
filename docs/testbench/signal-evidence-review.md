# Signal evidence review (NexaCoder #293 / Simulator #191)

`tb_spec_preview` remains the existing strict `nexa-signals/1` wire operation. Its result fields, exact row echo, draft and native workflow semantics remain unchanged. The underlying implementation is now in TestBench.Core for reuse by other TestBench surfaces.

## Additive offline operation: `tb_spec_review`

Required: `json` (a string containing the existing `nexa-signals/1` document), `map` (explicit project-relative `.xml` source). The document has 1–128 rows with the legacy string columns. Raw evidence is not a path or executable instruction. Only selected MAP is read; no other source is fetched. Duplicate JSON members, unknown columns, excessive text and malformed types are rejected. The current representable scope remains one explicit MC3E single BIT trigger/reply pair; unsupported protocols and semantics are not guessed.

Initial result has `schema: nexa-signal-review/1`, original `rows`, separate `canonicalRows`, `selectedRows` and `excludedRows` (zero-based original indices), `revision`, `mapRevision`, issue list with `field`, `code`, original `indices`, and draft/workflow/settings/expectation only if all selected rows are consistent. Canonical values are limited to case-insensitive protocol/role/type/relation and native address formatting. Actual source fields are preserved. Physical overlap aliases and change conflicts reference both source rows. Native importer MAP errors are mapped to a corresponding source relation where the diagnostic locator uniquely identifies it; complete native diagnostics are also returned. Native workflow/profile validation is required before the result is marked valid. `references` link each selected evidence row to the verified scenario step, native workflow node/trigger and expectation/client lines. Exact duplicate evidence is not treated as an additional device.

To explicitly exclude conflicting evidence, resubmit the exact evidence JSON and same MAP with `selectedRows: [0,1]` and `expectedRevision` from initial review. Changing input or MAP raw bytes invalidates revision; missing/duplicate/out-of-range indices are rejected. The input string itself is pinned, so preserve it verbatim between preview and selection. An excluded row is still returned as original evidence; it is not silently discarded. The MAP revision is SHA-256 of the bounded raw bytes, not decoded text. The server receives copied evidence, not actual Excel/PDF file paths; it cannot attest the source workbook or PDF bytes. Selection is NOT approval to save or execute. Every result has `requiresReview: true`, `saved: false`, `executed: false`.

This phase does not introduce full-package creation, project merge, desktop review UI, or general document extraction. Those remain coordinated follow-up work. The shared authoring capability catalog and generic client remain separate integration work. Existing `tb_create_draft` remains unchanged; it is not a substitute for future atomic package creation.

## Focused gate

`SignalEvidenceReviewKeepsOriginalRowsAndRequiresExplicitCurrentSelection`, `SignalEvidenceReviewDiagnosesPhysicalOverlapAndOutOfRangeBeforeDraft`, existing `SignalEvidenceMustAgreeWithMapBeforeOfflineDraftCompilation` and `SignalImpactReportsAConflictWithoutSavingOrExecuting` exercise the local MCP path without network/real model/equipment.
