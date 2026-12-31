# TestBench UX Next Implementation Plan

> **For agentic workers:** use test-driven-development; implement and test task-by-task.

**Goal:** Implement approved ten UX improvements without changing equipment behavior.
**Architecture:** Four independently reviewable partitions, isolated clones from 0f31bce and integration on a separate branch. Reuse Nx resources, existing model/guards and immutable evidence.
**Tech Stack:** C#, native WPF, existing .NET targets and xUnit.
**Spec:** docs/superpowers/specs/2026-12-31-intuitive-testbench-ux.md

## Work packages
- [ ] A Shell workspace, layout, density, command/search palettes, detached observer. Own MainWindow shell/theme/prefs and new UX UI classes. Tests for focus reset, disabled commands, shortcuts, persisted layout, accessibility.
- [ ] B Workflow editor tabs and batch edits. Own WorkflowEditorWindow*, dedicated core draft transaction APIs and focused editor tests. Tests for copied/moved batch validation, stable identity and undo, unsaved drafts preserved, no invalid save.
- [ ] C Communication timeline, field viewer, observer and data-scale projection. Own LinkPage*, BenchViewModel.Links*, new timeline/decoder UI and tests, no protocol client changes. Test actual correlation vs missing evidence, filters, pause view only, large synthetic data, bounded retention and no guessed values.
- [ ] D Run monitor and UI performance, own BenchViewModel.Runs*, new run monitor window/controller and focused tests, root hooks. Distinguish active/inactive unknown progress, aborted/NG, memory samples and retained vs rotated, no physical or automatic resend. Test fake monotonic clock and large synthetic data, no soak modification.
- [ ] Integrated diff review, exact candidate build and all regressions; WPF native visual proof once safe. Push one verified candidate, normal merge and branch cleanup per standing user preference.

## Verification constraints
Single bounded native build/test lane on Windows; do not compete with current soak or other sessions over desktop. Agents report RED/GREEN and exact commits; no external calls or actual equipment. Do not touch other agent's checkout or running soak. If resource or desktop contention, wait and report rather than claiming completion.