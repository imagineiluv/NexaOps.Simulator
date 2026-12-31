# Typed native workflow and explicit interleaving implementation plan

Goal: import a reviewable native PLC/SECS scenario for the HCM-under-test without losing known typed fields or ordering.

Architecture: extend the existing offline NativeWorkflowImporter, reuse native PlcMapReader, WriteList and PlcItemDefinition, and keep existing TestBench validation and Framework execution. Never execute source code, inject unknown payloads or open sockets during import.

- [x] Add RED core tests for explicit typed ASCII/word-bit and an exact cross-protocol locator permutation.
- [x] Add NativeWorkflowImportRequest.ExplicitStepOrder (source-kind + ":" + source step location); require a bijection, source-local monotonic order and immediate primary/secondary pair; report missing locators without returning partial rows. Reject concatenation and explicit order together.
- [x] Resolve exact unique native items, reject malformed/fallback representation and multiplier, preserve typed plcItems and legacy bits; reject templates, atomic multiple writes and unsafe unsupported shapes. Propose bounded exact receive deadline for typed client trigger with review.
- [x] Expose Desktop explicit-order mode and MCP tb_import_native array. Preserve original concatenation choices and explicit no-save/no-run policy.
- [ ] Native locked full Core, Runs, Desktop, Console tests; synthetic HCM golden source with D2001 LOT001, B1A0 ready, S6F11 and correlated S6F12, D2101 result 7. Confirm source locations, exact RunRecord values and wire primary/secondary system bytes on actual independent loopback peer (not a physical HCM).
- [ ] Exact branch package and normal merge; post-merge golden regression.

Deferred scope: native dynamic branches, waits, infinite/repeat-until-stop, variables and native delays must be rejected rather than flattened. Existing ScenarioFlowDraftCompiler disallows connected protocol actions inside repeat/branch blocks, so it cannot be used as an unsafe shortcut. A separate finite native static repeat proposal could expand only literal source-declared counts (2-8), bound total emitted rows, tag each occurrence by its exact native source path, keep closed independent SECS transactions, reject nested/dynamic or unbounded counts and test unique transaction system bytes. Review with existing roadmap before integration; no repeated physical commands or automatic retry.
