# MCP companion build implementation plan

> **For agentic workers:** Use test-driven development and verification before completion.

**Goal:** Desktop output is ready for NexaCoder MCP discovery on a normal Build/F5.
**Architecture:** Use build-only ProjectReference metadata for the two console hosts (legacy Desktop) or CLI (TestBench Desktop). Stage only the trusted host runtime files via an MSBuild inline C# task, verifying shared dependency hashes and retaining owned-file information in obj. Existing publish scripts remain authoritative for releases.
**Spec:** docs/superpowers/specs/2026-12-31-mcp-companions-design.md

- [x] RED: run a synthetic MSBuild fixture with two companion outputs and an empty destination; confirm no generated companion on existing source.
- [x] GREEN: add a staging target and task validating required host artifacts and conflicting shared dependencies; compare hashes, stage only recognized output files, track generated files and avoid reparse paths.
- [ ] Add build-only project references and import target for both legacy desktops and TestBench WPF/WinForms; disable IDE fast up-to-date skipping where necessary. No cross-framework dependencies. Verify locked restore remains valid.
- [x] Exercise synthetic fresh output, updated owned dependency, conflicting source and modified destination, missing marker/file, Debug/Release isolation.
- [ ] Native Windows normal Build of each product and MCP initialize/list, then regression build/publish checks; no heavy parallel build while current soak running. Only then push separate verified branch.
