# Shared PLC implementation

NexaEmulator and TestBench remain two entry points with their existing
runtime/lifecycle requirements. The common PLC engine is the already
authorized `lib/NexaLogic/NexaLogic.Plc.Simulator.dll` (netstandard2.0,
version 0.2.0 + commit 7872e5e10014800f6585a962ea9d570f42dbb938).
This change references the exact existing binary; no vendor source or new
vendor binary has been published.

## Shared

- Native Emulator `PlcDevice` already uses `MitsubishiMcSimulatorServer` /
  `McStationMemory`. TestBench now uses the same **McStationMemory
  HandleCommand** for validated MC3E 0401/1401 requests and host signal
  reads/writes. It no longer stores a second dictionary of bit/word values
  or independently converts bit-addressed words.
- `src/NexaOps.Common/Mc3EBinary.cs` is the single C#9 binary frame/packing
  implementation. The legacy classic net48 project explicitly compiles it;
  modern `NexaTestBench.Links` source-links it (without pulling the entire
  incompatible net48 assembly). Native `McClient` and TestBench's codec
  use it for request headers, length, standard binary word/bit data and
  response framing. The native relay also uses the shared MC3E header/length parsing while retaining 4E/ASCII translation and fault-response payload policy. The native client retains its fixed 0010 monitor timer;
  TestBench retains its configured timer.
- Native vendor netstandard2.0 depends on the Bcl async-interface facade;
  modern Links explicitly references the same 10.0.16 package as the
  legacy core. This is not another vendor binary.

## Intentionally separate policy and compatibility

The TestBench server retains its TcpComponent framing, eight-peer
lifecycle, cancellation, connection state, poll grouping and diagnostic
contract. It accepts only existing TestBench 0401/1401 binary operations,
including its legacy swapped header/nibble convention. Unsupported
commands/subcommands still return C059, invalid point counts/type C051,
and malformed write lengths C061. Old surplus read bytes are deliberately
ignored; noncanonical bit nibbles are normalized with the old mask before
the native driver sees them. Unknown address warnings remain once per raw
device; signal read/write observations are emitted with the original
TestBench names/order. Native Emulator still supports its separate
ASCII/4E/0406/1406, MAP/IOConfig and relay fault features; these are not
silently enabled in TestBench.

The older driver does not implement SM (0x91). TestBench historically
supports SM signals and permits word access to other undeclared raw codes
(F/SB are word-only here, although native considers them bit devices).
For **only the old TestBench wire contract**, an explicit isolated
`McStationMemory` compatibility bank per incompatible raw code maps SM to
native M and word-only codes to native D. These are disjoint memory
instances, so SM/M and unknown/D never alias. The same vendor execution
and storage is used after validation; there is no private fallback model.
Canonical writes require a correlated synchronous native Client Written event (even no-op writes); an empty driver payload alone is ambiguous. Per-request handlers are serialized and detached in finally. Unrecognized raw bit requests remain rejected; the native Emulator's
device support is unchanged. This is a synthetic TestBench compatibility
policy, not a claim of real-device support.

The transport stack remains distinct: native `McClient` is a sequential
NetworkStream client with net48 cancellation/abort, while TestBench uses
the Framework TcpComponent ExchangeAsync for polling, lifecycle and
concurrent operations. Replacing transport would change behavior and is
not necessary for sharing the MC3E wire codec and server memory engine.

## Reproducible verification

```powershell
.\tools\Test-SharedPlcLoopback.ps1
```

This command compiles the actual classic net48 Emulator core/probe using
Roslyn 3.11, and modern TestBench/fixture with .NET 10. The probe uses
the real compiled `PlcDevice` relay/vendor server in one direction and
the real compiled `McClient` in the other, with generated native binding
redirects. It exercises bit/word mapping, host signal read/write, poll,
native client reconnect and shared state on only literal 127.0.0.1
OS-assigned test endpoints. It never references a real controller.
The dedicated Windows Links tests additionally verify memory identity,
native driver interoperability, malformed framing, error codes, standard
and swapped formats, SM, isolated unknown/F word banks and limits.

Neither the synthetic interoperability test nor reuse of the exact
vendor library establishes field compatibility with all PLC models,
native transaction semantics under real equipment failures, or the
TestBench 24-hour production soak. These remain separate evidence.
