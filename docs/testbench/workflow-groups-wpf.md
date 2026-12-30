# WPF workflow groups and scenario batch exclusions

The scenario pane now filters existing **Scenario.Group** metadata with
**전체 그룹** (All), **그룹 없음** (Ungrouped), or a named group. The original
scenario order is kept. Named group identity is ordinal/case-sensitive after
trimming surrounding whitespace; the ungrouped/all choices are separate
kinds, not magic group names.

In the visual workflow editor, **시나리오 그룹 편집** assigns or clears the
selected scenario's group. The optional group-wide rename updates only group
metadata (IDs and all other fields remain intact). Group edits participate in
undo/redo and the existing validated Save/Save As. Unknown future fields stay
in the draft; if the current profile schema rejects them, saving is blocked
instead of silently dropping them.

Press **SKIP** on any scenario to leave it out of group or remaining
batches. A skipped scenario has a coloured SKIP badge and a struck-out name. Repeat is disabled for a selected excluded scenario. A single
explicit scenario start is a separate operation. Current skip counts and IDs
are visible; clear them explicitly, or change profile/mode to reset the
selection. Changing a group filter preserves current mode exclusions but
never starts a run.

- **그룹 전체 시험** runs all nonexcluded scenarios in the selected group in
  original profile order, regardless of which row is selected.
- **이어서 시험** runs the filtered suffix from the current scenario, excluding
  selected skip IDs. The confirmation shows exact included and excluded
  IDs before execution. Selection, filter, profile, mode or skip changes
  invalidate that approval. All-excluded requests are Not Run.
- Existing per-case safety checks still apply. Preparation and fresh cases
  receive individual confirmation. Fresh resets TestBench links only, not
  client, PLC or SECS runtime state. Verify required equipment preconditions
  independently.
- The batch stops at a failed, unchecked, stopped, unpersisted or cancelled
  attempt, readiness failure, residual signal, or a stop request. No later
  case is automatically started.
- **배치 결과** displays requested, skipped, actually attempted, successfully
  completed, unattempted and all not-run IDs separately for the most recent
  batch. Excluded scenarios never invoke the runner or create a pass/fail
  record. This summary is in-memory, not a substitute for saved historical
  result records. Prior historical results are not rewritten.

Scenario batch exclusion is independent of a step's actual verdict or the
separate, restricted optional informational-step skip capability.
