# TestBench WPF visual workflow editor and unified evidence

Open **워크플로우 편집기** (Workflow editor) for the current profile from
the desktop header. Stop active runs and close connections before editing.
Select a scenario and a mode. All original steps remain visible as a vertical
sequence, including steps hidden in the selected mode. The card's protocol
and step kind are derived from the existing profile and ScenarioPlan.

- Add a manual, message, PLC or wait step. Edit common fields and advanced
  JSON payloads/conditions in the inspector, then apply those edits. Incomplete
  templates are drafts; the same ProfileDraft/ProfileFile validation blocks
  invalid saves.
- Move adjacent steps with the arrow buttons or Ctrl+Up/Down. By default the
  chronological time slots stay in place while the steps move; toggle this
  off to retain each step's original timestamp. Existing since/timer indices
  are remapped by ProfileDraft. Moving steps can invalidate timing
  relationships or limits: fix reported validation errors, not invented
  branching or silently adjusted limits.
- Delete requires confirmation; undo and redo restore whole draft edits.
  Ctrl+Z/Y operate on the workflow unless a text editor has keyboard focus.
- Save or Save As checks the full profile and writes an atomic replacement.
  A changed external original is never overwritten. The installed default
  profiles are immutable; save a local copy. The previous destination
  remains in .bak. Unknown JSON fields survive structured edits.
- **저장본 TestBench 열기** explicitly loads the last saved copy; no connection,
  transmission or scenario execution starts from the editor. The existing
  full profile editor remains available for participants, links, messages,
  signals, and scenario metadata.

From the scenario tab, display an actual run and choose **PLC / SECS 통합 근거**.
The step table shows planned seconds, recorded actual seconds, verdict and
observed value checks; unrecorded steps remain blank/unknown. The communication
timeline separately loads the selected run's saved native wire record on
request, verifies its profile/mode/scenario header, and shows PLC and SECS
events on the same observed wall-clock-derived timeline. Step time is the
scenario clock, whereas wire time is relative to the first recorded event;
the UI does not assert that these clocks are synchronized. The timeline is
discrete observations, not an inferred continuous PLC signal waveform.
Decoded events retain their original file and line reference; reader errors
are surfaced. The detail table shows up to 5,000 selected events, while the
timeline paints all decoded points. Records over 128 MiB should be inspected
in the existing log analysis workflow. No live connections are opened.
