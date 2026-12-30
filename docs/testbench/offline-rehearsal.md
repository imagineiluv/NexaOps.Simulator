# TestBench offline plan rehearsal / breakpoints

Open **오프라인 리허설 (중단점)** from the scenario preview, or
**오프라인 리허설** directly in the visual workflow editor after resolving
draft validation problems. This is deliberately an **OFFLINE** debugger-style
view of the actual selected mode's visible ScenarioPlan rows. An unsaved valid
workflow draft can be rehearsed without saving or loading it into TestBench.

- F9 (or the breakpoint button) toggles a marker on the selected planned row.
  F5 continues the cursor until the next marked row or the end of the plan.
  Continuing from a breakpoint proceeds to the next row, not the same mark.
- F10 advances exactly one visible planned row; Shift+F10 goes backwards.
  Shift+F5 pauses the UI preview. Reset returns to before the first planned
  row without losing in-memory breakpoints. Clear breakpoints removes them. Esc closes the
  window.
- The detail pane shows the selected row's planned message content, PLC
  signal/value, expected condition, timing limit and original plan JSON.
  These are **not** observed values or step outcomes.
- Preview pace is fixed and unrelated to PLC, SECS T3 or other device timing.
  The last cursor position does not mean a successful run. Breakpoints are
  local to the rehearsal dialog and not persisted into the profile.

The live runner is intentionally unchanged. Pausing a live protocol at a
breakpoint could invalidate transaction deadlines, expected sequence state,
PLC handshakes and safety checks. The rehearsal never creates a link desk,
scenario runner, real run record, verdict or network operation.
