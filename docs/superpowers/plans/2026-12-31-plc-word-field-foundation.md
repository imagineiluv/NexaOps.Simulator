# PLC Word Field Foundation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox syntax.

**Goal:** Disjoint strict offline native PLC word field validation and value conversion, without enabling typed TestBench runtime.

**Architecture:** Immutable PlcWordField in NexaEmulator.Tags delegates native DeviceAddress and ItemCodec. Exact range/width and round-trip guards prevent silent lossy values. No additional wire implementation.

**Tech Stack:** .NET Framework 4.8, C# 9, existing NexaLogic.Plc.Simulator and NexaEmulator.Core, xUnit.

**Spec:** docs/superpowers/specs/2026-12-31-plc-word-field-foundation-design.md

## Global Constraints
- No changed TestBench runtime, profile schema, MCP, authoring/interchange, driver or network operation.
- No overlapping roadmap changed files. No external packages.
- Current user-approved scope: offline helper only; WORD-BIT masked writes deferred.
- Verify source path and remote roadmap/main changed paths before publishing.

## Review Focus
- 24-bit inclusive end-boundary; width overflows.
- Native MAP ZR decimal vs W hex; word-bit not treated as word.
- Numeric scale rounding or overflow; strict numeric input.
- ASCII nonprintable, embedded NUL, trailing-space ambiguity, exact width/padding.
- Short/long response arrays; never decode incomplete values to success.

### Task 1: strict native word field and acceptance matrix

Files:
- Create src/NexaEmulator.Core/Tags/PlcWordField.cs.
- Create tests/NexaEmulator.Tests/PlcWordFieldTests.cs.
- Modify src/NexaEmulator.Core/NexaEmulator.Core.csproj and tests/NexaEmulator.Tests/NexaEmulator.Tests.csproj: compile entries only.

Interface:
public sealed class PlcWordField: public static Parse(string address, ItemRepresentation representation, int wordCount, double multiplier=1); read-only McDevice Device, int Start, int WordCount, ItemRepresentation Representation, double Multiplier, string Address; public ushort[] Encode(string text); public string Decode(IReadOnlyList<ushort> words).

- [ ] Write failing tests exactly matching acceptance matrix, including EQ01 and MAIN_MAP existing fixtures if available via test project output.
- [ ] Run native MSBuild Release + focused VSTest when Windows slot available. Expected RED for missing PlcWordField. No overlapping processes.
- [ ] Implement class with native DeviceAddress and ItemCodec; enforce bounds, printable ASCII and exact numeric round-trip; no I/O.
- [ ] Build and run focused tests; expect all pass; run full NexaEmulator.Tests suite when slot available. Review no runtime/schema source touched.
- [ ] Record results, verify latest remote branch diff and commit exact tested isolated helper. Ask root before normal PR/merge; no publishing unverified behavior.