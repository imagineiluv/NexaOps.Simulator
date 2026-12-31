# TestBench native BIT arrays and read-only aliases

A native PLC MAP remains the authoritative declaration. BIT arrays preserve the native device number, offset, representation, multiplier and point count. The field's value is an exact string of 0/1 with the first character corresponding to the first addressed physical bit. There is no conversion to a decimal number or Boolean truthiness.

Examples:

```json
{
  "plcItems": {
    "ReadyArray": { "address": "B1A0", "representation": "BIT", "points": 3 },
    "RunStatus": { "address": "W1000.F", "representation": "BIT", "points": 3 },
    "ReadyView": { "address": "B1A1", "representation": "BIT", "points": 2, "readOnly": true }
  }
}
```

- B1A0 uses the native hexadecimal B-device address; W1000.F starts at bit 15 of the hexadecimal W1000 word. The next two points are bits 0 and 1 of W1001. In the MAP, word-bit Offset and Points are decimal pairs; TestBench uses the normalized address.bit and native bit count, not the legacy client word count. In a value such as "101", the first point is ON, the second OFF, and the third ON.
- A field must fit one native MC 3E command (7168 direct bits or a span of 960 containing words) and the 24-bit address range.
- A and H/B preserve existing native fixed word widths. I/SI, DBL/SDBL and EXP retain the original native width constraints. Native Points is not an element-count declaration for a hypothetical numeric array; ambiguous widths stay reference-only.
- Two writable physical ranges cannot overlap, including legacy bit declarations. A read-only alias is explicit; it can overlap another field and participate in automatic receive/value comparison, but cannot be sent by a TestBench mode. The PLC MAP importer's "선택 항목 읽기 전용 별칭 설정/해제" action toggles this only on selected typed rows. The source MAP is never edited. Preview validates every selected field before save.
- A single typed BIT declaration on F/SB enables native bit semantics for that device bank during the TestBench session. Existing untyped compatibility behavior is unchanged.
- Listener/server writes use one atomic local mask operation over native memory for a word-bit span, preserving neighboring bits. Dial/client writes use direct bit commands only for bit devices; remote masked word-bit writes remain forbidden because a read-modify-write over TCP cannot be atomic against another writer.
- The client checks exact typed reply lengths, canonical bit nibbles and same-session readback. Own writes and their alias readbacks set the comparison baseline; unknown outcomes suppress that field's receive evidence until reconnect. A later real peer mutation may be observed by polling; polling cannot prove a same-value rewrite between reads. No automatic resend or inferred ACK.

Test only against isolated loopback/synthetic native memory until a site-specific authorization and equipment acceptance plan exist. Not a field validation or equipment safety guarantee.
