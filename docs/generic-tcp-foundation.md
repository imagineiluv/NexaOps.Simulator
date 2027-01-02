# Generic TCP shared transport (issue #183, foundation phase)

Both TestBench Links and the net48 Emulator already reference NexaOps.Common. The original TestBench framing and socket session have been moved there, preserving the legacy line JSON, length-header and PLC codec contracts. This is an in-process shared .NET Framework 4.8 transport, not a claim that the net8 Framework component can be loaded.

Compatibility evidence: the NexaFramework TcpComponent project at bc0987749e86a0bf6e98d724315a56baeef1c1e7 declares only net8.0 and uses TimeProvider and cancellation-aware net8 socket APIs. A native MSBuild restore of an isolated net48 ProjectReference to an exact copy of that project returned NU1201 (net48 unsupported). The original Framework checkout was not changed. No separate .NET 8 IPC host has been implemented or deployed. An IPC or upstream multi-target adapter remains a separate compatibility choice if required; the shared in-process implementation avoids an additional process and runtime dependency on existing net48 installations.

## Contract

- Explicit Start (listen/connect), explicit Stop, no implicit reconnect, no port open on configuration creation.
- Generic framing uses explicit bounded start/end byte sequences; CR, LF and CRLF are ordinary end sequences. Start bytes must match; malformed or oversized input ends only that connection. No socket read chunk is considered a message by itself.
- A connected peer obtains an opaque fresh session ID. Every delivered event carries device ID, session ID, sequence, UTC timestamp, wire bytes, payload and decoded text (null for undecodable bytes). Byte copies isolate consumers.
- Each session has independent read/dispatch tasks and a bounded ordered FIFO. Delayed callbacks cannot block reading another peer. Overflow closes the affected session, cancels active work, clears pending work and emits QueueFull; no silent coalescing and no automatic replay. A peer EOF or Stop cancels that connection's work and clears pending frames.
- Replies and explicit disconnect require the original live session ID; later connections cannot receive stale replies. Successful send indicates transport write only, not device acknowledgement. No automatic retry.
- Consumers must cooperate with cancellation; Stop awaits the associated tasks. No security or commercial hardware claim.

Boundary tests: five new loopback tests cover split/coalesced frames, binary prefix/suffix and limits, two simultaneous peers, delayed disconnect/reconnect, queue saturation, Connect and Stop/rebind. Focused native regression (legacy TCP/JSON and PLC shared-driver tests) passed 31/31. Actual equipment was not used.

This commit is a common transport foundation. Device settings, workflow event dispatch, node palette, UI/log integration and issue-specific reader/printer behavior are not declared complete.
