# TestBench profile reload implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task.

**Goal:** Detect and safely reload a changed TestBench profile.

**Architecture:** BenchViewModel owns disk revision and safe application; MainWindow supplies debounced polling and manual reload. Use existing ProfileFile validation and LinkDesk lifecycle, no wire replay.

**Tech Stack:** .NET Framework 4.8, C# 9, WPF, xUnit.

**Spec:** docs/superpowers/specs/2026-12-31-profile-reload.md

- [x] Red: native WPF header reload control test on the existing EditorTests.
- [x] Add view-model reload state, exact selected file comparison, stable observation and guarded reload. Preserve mode/scenario IDs, clear obsolete preview/skip state and block stale connect/run.
- [x] Wire header reload, keyboard shortcut, and timer. Preserve modal edits and existing safety/backup rules.
- [x] Native tests: external valid change, invalid/deleted change, same-length/time change, disconnected/connected deferral, no activation, manual reload and duplicate-id rejection. Run full WPF and relevant CLI/Core/Links/Runs tests before remote branch.
