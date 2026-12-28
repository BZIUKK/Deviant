# Cinematic alias nested reference evidence

The movie inspector exposes a **raw nested reference key** only under a qualified QD alias entry. This is not established scene-entity identity, skeleton identity, or playback semantics.

The observed path is:

- Alias child array, property hash `0x076023F3`.
- Object child with integer marker `0x04F8E898 == 0x093609D3`.
- Child array, property hash `0x08FD4173`.
- Object child with integer markers `0x0069ED58 == 0x050DC364` and `0x04F8E898 == 0x08E0A244`.
- One nonzero 64-bit signed-integer-encoded raw value at property hash `0x090BADA4`, preserved as its unsigned bit pattern and resource-relative value offset.

The marker values identify the observed serialized structure, not decoded property names. Multiple qualifying branches/fields are ambiguous; malformed or absent optional data does not invalidate the alias or timeline. Unknown fields outside this path are accepted.

## Exact archive comparison

These findings apply to index content ID `e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4`.

- Type 4288 ordinal 9187 / native ID 13169: range [282, 1268), QD payload [1274, 3040), 127 nodes, four aliases.
- Type 4288 ordinal 9190 / native ID 13170: range [282, 1268), QD payload [1274, 3034), 127 nodes, four aliases.
- Type 4288 ordinal 9300 / native ID 16631: range [281, 1294), QD payload [1300, 30255), 2105 nodes, 90 aliases.

| Origin ordinal | Raw nested key | Origin value offset | 9300 value offset |
| --- | --- | ---: | ---: |
| 9187 | 5E6438A4028081BA | 1867 | 8714 |
| 9187 | 9564983E6125FEE9 | 2813 | 9028 |
| 9187 | 6F258EB6A4B5324A | 2189 | 9350 |
| 9190 | 224EC3DCCC811D40 | 2174 | 15297 |
| 9190 | A216121F6B4FC02C | 2807 | 15611 |
| 9190 | 1265C2764B562429 | 2493 | 15933 |

All six values occur exactly once in the qualified 9300 alias entries; two of the corresponding script-local labels differ. This establishes a stored cross-script correlation independent of matching labels. It does not establish the native key namespace or a runtime scene/model target. A bounded raw-byte search over ordinals 9050-9349 (293 available records within the 2 MiB per-record cap, 22,476,233 bytes) found these values only in 9187, 9190 and 9300. A raw stored-byte pass over all 855 type-63 records and all 2649 type-3 records found no exact values or the selected full labels. Compressed scene object metadata outside the bounded adjacent probe has not been exhausted.

The real-archive verification is in `Deviant.MovieTimelineInspectorProbe`; the standalone synthetic test verifies that malformed, zero, wrongly scoped, duplicate and extra unknown fields behave correctly.
