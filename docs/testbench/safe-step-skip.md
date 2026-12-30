# Explicit informational-step SKIP

A TestBench scenario may mark an existing **informational** row as excluded:

    {"t":0,"at":"client","label":"Info","check":"none","text":"Informational annotation","skip":true}

The default is false. Skipping is not a general debugging jump or operator override.
The original step index, position, Framework node, timestamps and trace remain.
The runner preserves the ordinary no-action display behavior and records SKIP /
StepResult.Unchecked, never Pass. An otherwise successful run becomes
RunVerdict.Unchecked; a failure or stop still takes precedence.
Other required judgments must still run. No authorization or manual answer is inferred.

Only explicitly configured non-caution (caution:false), non-fresh, non-replay,
non-interlocked scenarios qualify. The selected informational row must be an
at / check:"none" row with no send/receive, signal, link, action, manual
question, expectation, payload, observation, timed wait, limit, or warning/fail tone.
It cannot bypass pacing or a timer / since / implicit limit anchor. In particular,
a required manual or automatic criterion cannot be converted to SKIP merely to get
a passing verdict.

Linkless scenarios qualify. Connected synthetic scenarios additionally require
all scenario link definitions to use a literal 127.0.0.1 endpoint, and every
effective scenario link must already be connected at the selected endpoint before
runtime preparation and at SKIP. The actual opened endpoint is captured when
the connection object is created; editing a setup cannot disguise an already
open external endpoint. SKIP does not connect, transmit, read or write PLC bits,
consume a message, confirm a manual action, or resume a stopped scenario.

Profile parsing rejects an invalid SKIP; ScenarioPlan.SkipProblem(originalIndex)
is available for the visual editor. The canonical workflow still contains every
visible row, and a profile revision change invalidates an exported older workflow.
An external adapter must implement the same semantics and supply the validated
profile; exporting a definition is not authorization to execute it.

For isolated client integration, skip entire selected scenarios/groups when a case is
out of scope. Arbitrary protocol-step skipping is deliberately unavailable in
connected execution; use offline editing/preview to rearrange a debugging draft,
then independently validate that draft.
