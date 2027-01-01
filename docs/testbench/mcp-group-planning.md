# TestBench MCP and CLI group planning (offline)

Existing single-case tb_plan / tb_run_start inputs remain supported. Select a
group explicitly rather than sending a scenario ID:

    { "profile": "profiles/site.json", "mode": "client",
      "group": "Material handoff", "skipScenarioIds": ["CASE-02"] }

For cases without a group, use ungrouped:true instead of group. Group labels are
trimmed and compared ordinally (case-sensitive), so names such as "All" are not
special. skipScenarioIds is optional, a unique exact-ID array belonging to the
requested mode-visible group. No dynamic step skip is accepted. The validated
profile's static skip:true informational rows appear at their original indexes.

tb_plan returns status:not-run, ordered memberIds, selectedIds, skippedIds,
notRunIds, eligibleIds, group kind/name, effective profile link metadata and
original/static-skipped step indexes per member. No case has been attempted.
If every case is excluded, allSkipped=true and noEligibleCase=true; no pass,
connection, result directory or run is created.

The planFingerprint is SHA-256 over the exact validated profile revision,
mode, normalized selector, original ordered members and canonical skip selection.
The MCP process remembers the latest preview per canonical profile path/mode.
It refuses to silently discard a bound preview; reopening a process does not
reuse an old preview as authorization. A single-case preview does not clear
an existing group binding.

For **one individual case**, separately confirm operator/client reset and owner
approval. Supply the exact scenario, group selector and fingerprint returned by
the same MCP session (and optional original skipScenarioIds):

    { "profile": "profiles/site.json", "mode": "client",
      "scenario": "CASE-01", "group": "Material handoff",
      "planFingerprint": "<exact 64 lowercase hex from tb_plan>",
      "confirm": true, "resetConfirmed": true, "timeoutSeconds": 60 }

tb_run_start refuses missing/mismatched selector, fingerprint, excluded/blocked
case, reset or changed profile revision before creating results or opening a
socket. It revalidates the local profile and stable plan at admission, snapshots
the approved case, and writes group-plan.json into the new run directory with
the fingerprint, selected/skipped IDs and exact admitted scenario. It never
executes a group automatically. tb_run_retest must also satisfy an active group
binding, in addition to its previous-run evidence and explicit reset rules.
Reset is operator attestation; literal loopback is not proof of simulator identity.

CLI parity is read-only:

    NexaTestBench.Cli.exe profiles/site.json --mode client --group "Material handoff" --skip-scenario CASE-02 --list
    NexaTestBench.Cli.exe profiles/site.json --mode client --ungrouped --list

The JSON preview uses the same plan fingerprint and source-order membership.
CLI group selection without --list, or with runtime arguments, is rejected.
Exit code 0 means a successful preview with eligible cases, not a test pass;
exit 2 means no eligible case (Not Run). Ordinary single-case CLI behavior
is unchanged. For a validated static step SKIP, CLI checks the effective
machine override and any already-open link address before attempting ReachAsync,
then records the engine's SKIP/Unchecked marker; it never bypasses protocol,
PLC, timing or manual checks.

## Device preflight

The single-case tb_plan response and each group member include a devices object.
Match startOrder and disconnectOrder IDs to links for the protocol, role and port.
The isolated MCP runner initiates listeners before outbound connections, waits
for all links to connect, and requests disconnect in reverse order. Shutdown
tasks can overlap. For fresh scenarios the steps control connection timing,
so the preview reports step-driven with empty order arrays.

A duplicate-listener conflict names the port and listener IDs, including other
listeners reserved by the mode. A self-connection conflict identifies a local
dial that could connect to a listener in the same case. Resolve these conflicts
before starting. Preview opens no sockets and cannot guarantee that other
processes will leave the ports free.
