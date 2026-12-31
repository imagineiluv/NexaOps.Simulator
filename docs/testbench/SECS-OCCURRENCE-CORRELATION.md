# SECS occurrence correlation

Workflow responses bind the exact accepted incoming W primary in its native HSMS connection epoch. An early subsequent primary is not substituted, duplicate identifiers in the same epoch are not accepted twice, and a previous epoch cannot authorize a response after reconnect. The receive deduplication ledger is bounded and fails closed on exhaustion. Outgoing paired requests bind the native matched reply and local operation identity; timeout or failure does not trigger automatic resend.

Actual RX wire records may now include sessionEpoch and operationId. These optional evidence fields describe the locally observed live connection and, when present, the exact matched outgoing request; TX records are local attempts and do not claim allocated SystemBytes or a matched operation. Old traces remain readable; replay correlation has not been expanded. A peer transmitting a matching packet on a new actual connection cannot be differentiated from another new packet by the old epoch alone.

Explicit finite repeat import and dynamic branching are separate changes.
