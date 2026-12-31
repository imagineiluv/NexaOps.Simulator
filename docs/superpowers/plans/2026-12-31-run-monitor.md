# Run monitor partition D implementation plan
**Goal:** Read-only progress across current single, repeat and batch operations, distinct actual and unattempted verdicts, and actual local resource/retention hints.

**Architecture:** Keep a bounded operation tracker alongside existing RunOne/Repeat/Batch orchestration, never alter run decisions, control commands or records. Sample snapshot only on demand (1-second monitor timer), not per network message. Use real monotonic time; estimate only repeated non-manual successful rounds, never external equipment. Expose at most 20 recent attempts, total count retained separately; display unknown for unavailable recovery/rotation measurements. Incrementally project existing PlanRow values without reformatting unchanged evidence.

**Spec:** docs/superpowers/specs/2026-12-31-intuitive-testbench-ux.md
- [ ] RED actual single/batch/repeat/cancel monitor snapshots and no action in skipped cases.
- [ ] GREEN bounded tracker and narrow RunOne/Groups hooks; test exact classifications and clock, evidence unsaved, projections.
- [ ] Nonmodal read-only RunMonitorWindow with Nx theme, a single close action, timer stopped on close and no transport side effects; test unshown layout and scope/current status.
- [ ] Verify targeted tests plus existing Runs/WorkflowGroup/desktop regression in serialized native lane; integration later exact root tree. No user PC live equipment, no remote push, no interacting with existing soak.