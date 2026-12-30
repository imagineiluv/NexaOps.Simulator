# WPF optional informational-step SKIP control

In the visual workflow editor, the **정보 단계 건너뛰기** SKIP toggle explicitly
writes or clears the selected step's skip flag. It does not change the
step's check kind, criterion, payload, participant, timing, action or
dependencies in an attempt to make it skippable.

The Core validator is the source of eligibility. Only an otherwise eligible
informational check:none at-row can request SKIP. Protocol, PLC, manual
judgment, action, wait, limit/timing/dependency, fresh, replay, caution and
interlock contexts are rejected according to the shared safe-step-skip rules.
Connected runs additionally enforce the Core runtime loopback/effective
connection guard. Ineligible edits remain a draft validation error and cannot
be saved/executed; existing criteria are not removed.

WPF cards and preview show a **planned SKIP request** separately from any
observed result. An actual recorded Unchecked step with SKIP mark is shown as
SKIP / Unchecked in the scenario result, result detail and unified evidence
view. This does not count as Pass; a group batch stops on an Unchecked run.
An excluded scenario in a group batch inherits no step result at all.

Offline rehearsal only previews the plan; its SKIP annotation and breakpoint
do not change the live runner or manufacture any observed evidence.
