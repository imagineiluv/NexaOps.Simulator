# TestBench operations, offline installation and evidence

## 1. Offline Windows installation

NexaTestBench WPF and CLI are self-contained Windows x64 executables. The
operator does not need the .NET SDK, Node.js, a separate MCP server or a
network connection to use the approved package. Development builds require
the .NET 10 SDK and the private inputs documented in
[build/testbench/README.md](../../build/testbench/README.md). Do not publish
those inputs, licensed runtime bundles or raw/private logs.

Only use a package received through an authorized private channel. Obtain the
ZIP SHA-256 and manifest SHA-256 independently from the authorized packager.
Compare the ZIP before extracting. Use a new ordinary directory, not a
junction or a shared mutable install location.

```powershell
(Get-FileHash -LiteralPath .\NexaTestBench-authorized.zip -Algorithm SHA256).Hash
# Compare to the authorized ZIP digest before extracting.
Expand-Archive -LiteralPath .\NexaTestBench-authorized.zip -DestinationPath C:\Nexa\TestBench-New
.\tools\Verify-TestBenchInstallation.ps1 -PackageFolder C:\Nexa\TestBench-New\NexaTestBench-0.1.0-<revision>-<id> `
  -ExpectedManifestSha256 '<authorized-manifest-sha256>'
```

The verifier checks every relative filename, byte length and SHA-256, rejects
unlisted/duplicate/missing files, traversal paths and reparse points, checks
the required CLI/WPF executables and client sample/document, and validates
`NexaTestBench.Mcp.v1`. It does not import or execute package code by default.
Without an independent expected digest, the result is **IntegrityOnly**, not
publisher authenticity. A matching digest cannot substitute for authorization
or code signing.

For a verified package, an optional non-connecting CLI smoke lists the six
client demo scenarios and times out after 30 seconds:

```powershell
.\tools\Verify-TestBenchInstallation.ps1 -PackageFolder '<extracted-folder>' `
  -ExpectedManifestSha256 '<authorized-manifest-sha256>' -RunCliSmoke
```

Keep the previous install untouched until the new package verifies and the
operator has inspected it. Installation tools never start a real scenario.
The publisher prints both the ZIP and manifest digests. Package inventory and
marker changes should be reviewed independently of the source change.

## 2. Reproducible synthetic soak

This command builds only the dedicated C# harness with the exact authorized
Framework and GEM inputs. It creates two local synthetic client/TC/PLC peers
using the existing H01 fixture and real HSMS + MC3E loopback sockets. It
replaces addresses with two OS-assigned **literal 127.0.0.1** endpoints, then
reuses those same endpoints for fresh sessions. It never accepts a real
device profile, remote address, customer state database or credentials.

The direct runner defaults to a short three-cycle smoke; a 24h run always requires explicit duration/iteration arguments.

Quick 3-cycle smoke (normal, controlled HSMS disconnect after a real S2F41
arrival, recovery on the same endpoint):

```powershell
.\tests\Test-TestBenchSoakHarness.ps1
```

24h soak (schedule only when the workstation is available):

```powershell
.\tools\Run-TestBenchSoak.ps1 -DurationSeconds 86400 -MaxIterations 0 `
  -FaultEvery 10 -SegmentBytes 1048576 -RetentionSegments 8
```

Each fault is expected only if the opposite peer observes loss and at least
one run fails/stops. A following good scenario must execute both real
protocols and pass before recovery is counted. The test reconnects through
fresh logical sessions to the same loopback endpoints; it does **not** claim
that an interrupted production operation can resume or be blindly resent.
Unexpected verdict, missing correlation/PLC evidence or a scenario timeout
fails fast. The duration controls launch time; a pending fault recovery may
need one additional bounded cycle. Per-scenario cancellation is 25 seconds
with a 40-second hard pump deadline. Ctrl+C or creation of `stop.request`
in the printed run directory requests a stop; exit 3 denotes operator stop,
not a fully verified soak.

Artifacts stay under the ignored `build/testbench/artifacts/soak-...` directory.
`summary.json` includes the requested and observed duration, success and
failure classification, normal/fault/recovery counts, scenario throughput,
application-level HSMS request/reply RTT and p95, and resource start/peak/end
(private bytes, working set, managed bytes, handles and threads).
The HSMS RTT correlates the actual primary received at the synthetic peer to
the actual reply received locally; the start timestamp is the application's
pre-send event. PLC metrics count observed signal/read events, not raw
frame count or bit-rate. Histogram p95 is rounded upward to milliseconds,
with overflow count at the fixed 120-second bound. It does not retain all
latency samples in memory.

The journal contains only bounded cycle summaries, not message bodies. It
rotates only harness-owned files; the segment count/size bound is enforced.
The wrapper records the source commit/dirty state, exact authorized dependency pins, SDK, embedded fixture and built harness hashes in provenance.json after the run. The final summary retains aggregate counts even after old evidence rows
rotate out. Keep an authorized copy of the summary and selected evidence for
the report. Initial memory growth includes JIT, caches and initialization;
neither a short smoke nor one working-set delta establishes a leak or
24h stability. Report the 24h run separately with elapsed time, resource trend
and failure counts before claiming production readiness.

## 3. Evidence gate

The public TestBench workflow does not expose the authorized private inputs.
Native tests run only on an authorized same-repository job with access to
the exact pins. Forks or unavailable secrets produce **not verified**,
not a green test claim. The separate `testbench-evidence-gate` requires all
seven expected native test project TRX files, every reported test executed
and passed, and the short loopback smoke. It uploads no private binary, package
or raw logs. No repository secrets or branch-protection settings are changed.

A release decision needs an actual green native suite for the exact
candidate, package verification, and a documented 24h soak when approved.
Public hosted credentials missing, skipped test jobs, old branch results
or a short local smoke cannot substitute for those checks. The legacy
.NET Framework 4.8/VS2019 build and its inventory remain independent.
