# TestBench Unified Workflow Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement task-by-task. Steps use checkbox syntax.

**Goal:** Shared WPF flowchart with authoritative edit/execute linkage and safely staged branch/repeat.
**Architecture:** Adapt existing canvas presentation to TestBench profile graph and observed runner records. Develop bounded control-flow compilation separately before combining. No secondary execution interpreter.
**Tech Stack:** C# .NET 10 WPF, NexaFramework Workflow pinned package, existing legacy WPF controls.
**Spec:** docs/superpowers/specs/2026-12-30-testbench-unified-workflow-design.md

## Global constraints
Exact base dbe686e; preserve existing working products, native Windows tests and private dependency restrictions. No live equipment. No existing PR or soak alteration.

## Review focus
- Reordered layout cannot change actual order. Verify drag/layout and saved steps separately.
- Selected node matches exact draft and observed run record; no success from preview.
- Skipped and omitted branch nodes are Not Run, not Pass; no mandatory ACK/timing bypass.
- Repeated occurrence IDs distinct and finite; invalid count and unsupported action blocks fail closed.
- Legacy targets, dark mode, keyboard and 96/144dpi regression.

### Task 1: Common canvas and WPF UI
Files: src/NexaTestBench.Wpf, tests/NexaTestBench.Wpf.Tests, existing common WPF control/theme only if compatible.
- [ ] Test the stable node/draft edit and existing group/skip UI behavior.
- [ ] Use shared presentation where feasible and source-backed node selection, real run/evidence state and draft edits. Preserve current sequence and signal charts and run interlocks.
- [ ] Native focused WPF regression, inspect screenshots 96/144dpi, confirm legacy builds unaffected. Commit only changed source/tests/docs.

### Task 2: Bounded control-flow compiler and safe execution
Files: src/NexaTestBench.Core, src/NexaTestBench.Runs, tests for Core/Runs; document public contract.
- [ ] Test selected deterministic branch, excluded branch not run, finite repeat distinct occurrence, unrecognized predicate/control or unsafe action rejected, legacy linear unchanged.
- [ ] Define validated draft contract, compile safe selected steps into existing Framework runner. Preserve exact profile identity, occurrence/source mapping and fail-closed behavior.
- [ ] Execute synthetic profile through real runner with fake or loopback links, inspect results. Document limits and later dynamic runtime design, commit.

### Task 3: Integrated validation
- [ ] Review actual diffs/commit ownership; integrate only disjoint tested commits into isolated branch.
- [ ] Verify UI interacts with authoritative saved draft + runtime; expose only supported control-flow capabilities, no fake success.
- [ ] Run full Build-TestBench.ps1 with TRX, package verification and local loopback; review legacy native build where affected.
- [ ] Remote branch PR base management respecting #172 hold. No merge without passing evidence gate.