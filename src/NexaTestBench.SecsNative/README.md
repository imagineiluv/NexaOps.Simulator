# Shared native SECS subset

NexaSimulator.Core remains a VS2019-compatible .NET Framework 4.8 project.
TestBench uses .NET 10. This project compiles the *same source files*, not ports
or private copies, against the already authorized TestBench NexaGEM package:

- native SML parser, scalar encoder and SMD model (`SmlText`, `SmdFile`, `SmdValues`);
- native response selection and default S1F1/F13 response shape (`ReplyFinder`);
- native session-setting defaults and range validation (`SecsSessionSettings`);
- native `AtomicFile`, dependency of SMD Save, which the offline importer does not invoke.

Native `SecsSessionSettings`, `ReplyFinder` and `AutoReplyMode` were extracted
from the legacy session into separately compiled files without changing their
namespace or original public methods. Core references this SDK project, so the
same library reaches TestBench's Links, CLI, WPF and other consumers via normal
project references. No native .NET48 executable or assembly is loaded by TestBench.

The TestBench adapter keeps its existing fixed ASCII padding, strict scalar
validation, decimal display, exact profile comparison, handshake readiness,
identity (TESTER / 0.1), retry/cancellation and LinkDesk scenario arbitration.
The only automatic HSMS replies in HsmsLink remain the two communication
messages S1F1 and S1F13. Native SMD reply selection is **not activated** on
TestBench connections; the explicit TestBench expected-message and reply rules
remain authoritative.

The offline importer first applies its existing bounded XML parsing and then
uses the actual native SMD model to validate the explicitly selected definition.
Its strict representable projection still rejects native arrays, repeating lists,
unsupported types and unrepresentable runtime semantics. Effective native
placeholders cannot silently become literal wire values; a literal override is
allowed. The native YAML inspector uses the shared session defaults/limits and
validation, and retains its stricter literal-loopback/role policy. It does not
read referenced files or apply native configuration.

The complete native session engine still couples logging, durable ReplayLedger,
fault injection, autonomous SMD replies, remote/server control, workflow timing
and a materially different handshake. It is **not** embedded or replaced. Full
session reuse requires a separately verified transport/lifecycle abstraction,
explicit reply arbitration and durable-evidence equivalence; a declared parity
flag or importing an SMD file alone is not sufficient. NexaGEM transport/codec
itself is unchanged. The legacy project keeps its existing bundled NexaGEM
references; this project keeps TestBench's authorized package.
