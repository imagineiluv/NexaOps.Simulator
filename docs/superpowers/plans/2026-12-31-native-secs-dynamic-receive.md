# Bounded native SECS dynamic receive Implementation Plan

> **For agentic workers:** implement isolated, test-first, exact native verification. Coordinate shared files and Windows native test slot with root.

**Goal:** Preserve native SMD repeating-list receive semantics in TestBench, without guessed fixture counts or values.

**Architecture:** An imported local-only selected SMD snapshot is derived from the actual native SMD definition; its source digest, selected message and normalized snapshot digest travel with the explicit receive-only step. Existing native SmdCheck determines matching, with a conservative bounded shape preflight, actual indexed observation and no value capture or sending. Exact fixtures from #254 remain the default.

**Tech Stack:** C#/.NET Framework 4.8, existing NexaSimulator.Core/SmdFile/SmdCheck, NexaGEM Item, existing TestBench Core/Runs/Links/Traces, WPF/MCP.

## Global constraints
- No new dependencies, protocols, equipment connections or external model. Synthetic data and loopback only. No full native source file or endpoint copied; selected normalized bounded native snapshot only. No raw XML or values in error diagnostics.
- Explicit nativeShape receive-only step; values flag controls only fixed nonrepeat subtree literal checks, matching native SmdCheck. Repeated subtree values always unspecified. Reject shape-only use in a send/auto-answer, unsupported replay, capture/vary/renew/key, inconsistent message definition, changed digest, ambiguity and malformed source.
- At most 64 repeated children per occurrence, 16 levels, 2048 total actual nodes, 4096 ASCII bytes per scalar, 1 MiB text total; max 64 KiB normalized single-definition snapshot; no DTD, external resolver, comments or arbitrary metadata retained.
- Source SHA256 and selector record provenance, not authentication. Digest validates snapshot edits; exact source remains the canonical authority.
- Preserve existing exact and fixed-list mode entirely.

## Task 1: canonical native receive contract
Files: Core/NativeSecsShapeContract.cs (+ project compile item), Core.Tests/DynamicSecsContractTests.cs (+ project compile item).
API: TryCreate(string selectedSmd, string sourceSha256, string selector, bool values, out NativeSecsShapeContract? contract, out string? problem). Contract exposes SourceSha256, Selector, SnapshotSha256, Snapshot, Shape; TryRead validates canonical/digest. Observe(Item? actual) returns a structured shape-valid result and indexed fields/counts; no values removed from actual evidence and no expected values invented.
- [ ] Test native SmdCheck parity with repeated count 0/1/2 and independent indexed values, fixed DATAID checks only when values:true, ASCII max boundary, wrong type/order/count, unknown/empty/mixed template, malformed scalar type, DTD, modified digest, extra arbitrary attrs, unrepresentable placeholder outside repeat, limits and actual observation safety.
- [ ] RED on exact parent baseline before helper; if compilation fails only because API missing, use reflection assertion for baseline functional rejection and explicit test.
- [ ] Implement native parse/normalized canonical selected snapshot, use actual SmdCheck.Compare for validity and independent bounded preflight. No raw native exception messages copied.
- [ ] GREEN helper tests and inspect exact differential checks against native.

## Task 2: per-step receive-only contract
Files (root coordination required): Profile.cs, ProfileShape.cs, ProfileRules.cs, ProfileDraft.Contents.cs; MessageWork.cs only SECS branch; after correlation merge, incoming HsmsMessage.LocalSecsRole and two actual RX sites in HsmsLink.cs (opened explicit role metadata).
- [ ] Test dynamic step profile loads with exact contract, no items, no auto-answer/capture; wrong digest, source selector, direction, SxFy, W, send/hidden/manual mode and replay fail; legacy fixtures unaffected.
- [ ] RED.
- [ ] Add per-step native contract fields; require shape agreement and one supported incoming HSMS plan with explicit effective SECS role/direction, no inferred TCP role. MessageWork Build rejects dynamic receive; Compare uses native contract preflight+SmdCheck; actual indexed count/values in ContentOf, actual immutable opened role from inbound envelope rather than mutable setup, only explicit shape criterion and fixed literal criteria checked, no RunValues mutation. No edits to ScenarioRun.
- [ ] GREEN Core and Runs, actual loopback with malformed body and 0/one/multiple count.

## Task 3: native importer and local surface
Files: NativeWorkflowImporter.Secs.cs (root coordination), relevant tests.
- [ ] RED import native receive and reply when observed by TestBench; reject dynamic step needing surrogate send, source code/role mismatch, unknown templates and repeated set overrides; warn native shape-only semantics and bounds. MCP preview-only and WPF editor roundtrip no auto-save/connect.
- [ ] Import selected normalized native snapshot once per explicit receive and keep source selector/hash. Outgoing native sends use existing exact fixture mapping.
- [ ] GREEN relevant tests; full six integrated native assemblies and package smoke on exact candidate; only parent-authorized normal PR.

## Review focus
- Native SmdCheck uses first repeated template and values:false recursively. Extra template definitions must not mask structure disagreement.
- Native ASCII maximum length is not equivalent to exact fixture A<n> fixed length; preserve maximum with canonical source.
- Malformed shape must produce a failing comparison, not accepted or skipped; observation of raw invalid body must not become named known evidence.
- No flow where dynamic match reaches an outgoing Build or reuses observed data as later commands.
- Local snapshot hashes are provenance and accidental edit checks, not claims of source authorization or authenticity.