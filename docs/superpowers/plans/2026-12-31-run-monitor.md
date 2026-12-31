# Run monitor partition D implementation plan
**Goal:** Read-only progress across current single, repeat and batch operations, distinct actual and unattempted verdicts, and actual local resource/retention hints.

**Architecture:** Keep a bounded operation tracker alongside existing RunOne/Repeat/Batch orchestration, never alter run decisions, control commands or records. Sample snapshot only on demand (1-second monitor timer), not per network message. Use real monotonic time; estimate only repeated non-manual successful rounds, never external equipment. Expose at most 20 recent attempts, total count retained separately; display unknown for unavailable recovery/rotation measurements. Incrementally project existing PlanRow values without reformatting unchanged evidence.

**Spec:** docs/superpowers/specs/2026-12-31-intuitive-testbench-ux.md
- [x] RED actual single/batch/repeat/cancel monitor snapshots and no action in skipped cases.
- [x] GREEN bounded tracker and narrow RunOne/Groups hooks; test exact classifications and clock, evidence unsaved, projections.
- [x] Nonmodal read-only RunMonitorWindow with Nx theme, a single close action, timer stopped on close and no transport side effects; test unshown layout and scope/current status.
- [x] Verify targeted tests plus existing Runs/WorkflowGroup/desktop regression in serialized native lane; integration later exact root tree. No user PC live equipment, no remote push, no interacting with existing soak.
Evidence: expected 4 missing-entry RED; 7 model GREEN + 1 missing-window RED; 8/8 focused GREEN; 265/265 Desktop regression before surface/column visual-only refinement; locked Release build plus final 8/8 after refinement. Eight unshown renders in active/completed states, 720x520 and 980x660 light/dark, no desktop Show. 10,000-row pure projection equality and object reuse, not a timing SLA or full large-canvas rendering benchmark. Exact integrated regression remains the parent integration gate.