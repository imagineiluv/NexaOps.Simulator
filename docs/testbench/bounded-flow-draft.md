# Bounded deterministic flow drafts (phase 1)

This is the first executable subset, not a dynamic PLC/SECS graph interpreter.
The original validated TestBench profile remains unchanged. The Core compiler
expands a chosen scenario into a new single-mode, single-scenario local profile
and the actual existing NexaFramework ScenarioWorkflowCompiler/WorkflowRunner
executes the materialized visible rows. There is no secondary runtime or retry.

## Public C# contract

Namespace NexaTestBench.Core:

    var result = ScenarioFlowDraftCompiler.Compile(new ScenarioFlowDraftRequest(
        originalProfileJson, "client", "scenario-id",
        [new ScenarioRepeatBlock(0, 1, 3)],
        [new ScenarioModeBranchBlock(1, 1, 1, "client")]));

The original source indexes are zero-based, not filtered/display positions.
Repeat blocks are contiguous and disjoint; repeatCount is 2..8. A branch declares
two contiguous nonempty alternatives, then followed by else. ModeEquals is an
exact existing mode ID, evaluated from the selected validated mode at compile
time. The branch decision cannot depend on live signal/message state. Both
arms are validated, including the unselected arm. Max 256 original/expanded
steps, 1 MiB each input/output. Invalid requests return diagnostics, no partial
draft or occurrence list.

Inspect result.IsSuccess, result.Diagnostics and result.RequiresReview. The
DraftJson is an unsent local draft; the UI must show its selected mode/scenario,
original indexes, repeated occurrences and explicit 미선택 (not selected) alternatives,
and ask for normal run initiation. No auto-execution. It can be opened by the
same ProfileFile and ProfileDraft APIs and converted to a canonical Framework
definition by ScenarioWorkflowCompiler.Compile. The generated profile has a
distinct deterministic ID and exactly one selected mode/scenario. It is not the
original profile and must not replace it on disk. Cross-scenario dependencies
that cannot be validated in the isolated draft refuse compilation.

Each result.Occurrences entry contains source index, repeat occurrence (1-based),
stable occurrence ID, output index, disposition and generated output-step SHA-256
for selected rows. The exact source text SHA-256 and entire occurrence manifest
are persisted in the generated profile (FlowSourceRevision, FlowSourceStepCount,
FlowOccurrences). Omitted branches and mode-hidden rows have no output index
and no pass/fail result. A selected-path Pass is not proof that unselected
alternatives ran. Attempted occurrences are correlated to StepRecord.Index using
the manifest, not label or position; a failure or stop does not fabricate records
for later occurrences. Source step notes are retained with added flow provenance.
An edit to a generated step invalidates its manifest; edit the original source,
then regenerate instead of silently changing the evidence identity. This is not
an authenticated signature.

## Executable subset and safety boundary

- Linkless scenarios: repeat zero-gap informational rows or manual observation
  rows (ask/expect, no explicit action). Every observation is independently
  prompted, recorded and judged. A failure in iteration 2 terminates iteration 3.
- Mode-equality branch: only explicitly informational check:none at-rows are
  conditionally selected; no mandatory criterion may disappear.
- Connected synthetic scenarios: only a terminal informational suffix after
  closed, unambiguous protocol primary/reply pairs may be transformed. No
  additional protocol send/receive, signal/action, PLC write, timer/limit,
  wait, replay, skipped step, fresh scenario, safety/interlock or caution.
  No existing protocol occurrence is removed or duplicated.
- Every effective connection must have literal IPv4 127.0.0.1. Generated
  profiles fail ordinary link validation for saved or edited nonloopback
  addresses, regardless of CLI allow flags; the runner checks actual opened
  addresses before preparation. No use of a live customer system is implied.

The existing PLC read observation caches reads/levels; repeating it does not
prove an independent fresh PLC sample or read by a peer. Such repeats are
refused. Native PLC startup/on-write triggers, delays, branches, repeat/call
nodes and native SECS advanced repetition/variables/conditionals that cannot be
converted by the existing conservative native importer remain unsupported.
A native scenario or branch is never silently flattened into the wrong flow.

## Next phase: occurrence-aware dynamic runtime

The pinned Framework V2 compiler rejects graph back-edges. Its selected output
ports and WorkflowSwitchNode with Any rejoin, and structured sequential
SubWorkflowForEachNode child graphs already provide safe building blocks.
Use these rather than canvas-only edges or unrestricted loops.

First design an explicit typed, read-only observation value and freshness
contract: source link, observation identity, timestamp/lifecycle, exact
comparison and unknown/missing/expired result (fail closed). A dynamic switch
must consume that validated observation, select exactly one port and record
a not-selected disposition; a missing/stale value cannot default to a pass.
For PLC observations, derive genuinely independent fresh evidence rather than
reusing the current global cached reads map.

Next use run ID + canonical node ID + child-workflow iteration/occurrence ID
as the evidence key, not the existing one-index dictionary. Preserve original
source identities, append attempt records, pending ACK ownership (connection,
S/F, System Bytes, original operation identity), signal state and monotonic
deadline anchors across each admitted selected edge. A bounded sequential
ForEach must stop on a failed/stopped iteration and never retry protocol sends
or automatically resume uncertain effects. A branch must not cross a pending
primary/secondary, interlock, timer or required criterion. The runtime must
validate the graph and exclusive local link session before any socket opens.

Acceptance gates: synthetic local client fixture, each selected branch separately
proven with zero unselected wire activity; missing/stale condition refused;
iteration 2 failure prevents any iteration 3 traffic, while both existing
attempts survive record reload; cancellation/timeout and ACK pairing remain
exact; unchanged linear workflow regressions pass. No live endpoint support
until these gates and independent equipment-specific acceptance are authorized.
