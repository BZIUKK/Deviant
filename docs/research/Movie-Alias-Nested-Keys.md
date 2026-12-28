# Cinematic alias target ObjectId and Context evidence

The movie inspector exposes the serialized **GC_ALIAS.AliasTarget ObjectId and Context** under a qualified QD alias entry. This is a native game-object reference, not a resolved registry entry, scene mesh, skeleton, or playback result.

The following path has both exact QD graph evidence and native executable registration/parser evidence:

- Alias child array Components (hash 0x076023F3).
- Object child with IdHash (0x04F8E898) equal to GC_ALIAS (0x093609D3).
- Child array Attributes (0x08FD4173).
- Object child with TypeHash (0x0069ED58) equal to GCA_GAME_OBJECT (0x050DC364) and IdHash equal to AliasTarget (0x08E0A244).
- Nonzero signed-integer-encoded ObjectId (0x090BADA4) and optional Context (0x0A65ACB4). Native signed widths 1/2/4/8 are accepted and sign extended. Text Context is hashed with the native signed-byte ELF algorithm; empty text explicitly yields zero. The source value and resource-relative offsets remain available.

Multiple qualifying branches/fields are ambiguous; malformed or absent optional Context is not assigned a guessed identifier and does not invalidate the ObjectId, alias, or timeline. Unknown fields outside the path are accepted. The separately registered FallBackAliasTarget (0x0DDDAA74) and OldAlias (0x02882AE3) are not silently substituted.

## Native semantic evidence

Verified executable SHA-256: ecf52321921387e683904e089082d76b973326fc093af14e524056715519c1cf. This is static native analysis, not an observed running registry.

- 0x1405B19B0 computes a signed-byte ELF hash of the requested property name then compares the stored QD child name hash (compact child offset +1). The pinned executable contains the exact names at 0x141DD7FC8 (Components), 0x141DD7FE8 (Attributes), 0x141DD8064 (IdHash), 0x141DD8D18 (GC_ALIAS), 0x141DDA7B8 (TypeHash), 0x141DD08D0 (GCA_GAME_OBJECT), 0x141DDA9E0 (AliasTarget), 0x141DD2780 (ObjectId), and 0x141DD2960 (Context). Computing the native hash of each literal matches its serialized field or marker, as do Guid, ParentGuid and Label.
- GC_ALIAS registration 0x140480DF0 calls 0x1404A3510. At 0x1404A3720, its description string is "Alias' target."; 0x1404A3758 names AliasTarget, 0x1404A37C3 selects GCA_GAME_OBJECT via 0x140433E40, and 0x1404A3808 specifies attribute offset +0xF0. The fallback attribute is separately registered at +0x110.
- The GCA_GAME_OBJECT property parser 0x1404510D0 reads ObjectId using the compact signed integer widths and Context using either an integer or text, then stores the pair at attribute +0x10/+0x18. 0x14046AFA0 hashes exact string bytes (including sign extension of each byte); an empty string returns zero. The numeric helper 0x1402E4960 sign-extends the smaller widths.
- The GC_ALIAS constructor 0x140498330 initializes the primary and fallback reference pairs. Its virtual method 0x1404984B0 reads primary ObjectId/Context at +0x100/+0x108 and fallback at +0x120/+0x128, and calls 0x1404630E0 with the owning object's source pair. 0x140462EA0 looks up the alias map by exact equality of both 64-bit fields before returning the mapped pair.
- The native movie action method 0x140ACE3C0 sends the stored Entity, RelativeTo, and ParentEntity fields to 0x140723680. Its lookup path uses the movie owner's context at +0x2D8 and a global registry lookup at 0x1404652E0 which compares both 64-bit fields. The runtime registered object and its model/rig are not yet qualified; stored Context=0 is not a claim that the entire running scene has context zero.

## Exact archive comparison

These findings apply to index content ID e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4.

- Type 4288 ordinal 9187 / native ID 13169: range [282, 1268), QD payload [1274, 3040), 127 nodes, four aliases.
- Type 4288 ordinal 9190 / native ID 13170: range [282, 1268), QD payload [1274, 3034), 127 nodes, four aliases.
- Type 4288 ordinal 9300 / native ID 16631: range [281, 1294), QD payload [1300, 30255), 2105 nodes, 90 aliases.
- Type 4288 ordinal 22138 / native ID 13322: range [281, 1294), QD payload [1300, 29939), 2082 nodes, 89 aliases.
- Type 4288 ordinal 22152 / native ID 16632: range [281, 1294), QD payload [1300, 30255), 2105 nodes, 90 aliases.

| Origin ordinal | AliasTarget ObjectId | Origin value offset | 9300 value offset | 22138 value offset | 22152 value offset |
| --- | --- | ---: | ---: | ---: | ---: |
| 9187 | 5E6438A4028081BA | 1867 | 8714 | 20947 | 8714 |
| 9187 | 9564983E6125FEE9 | 2813 | 9028 | 21261 | 9028 |
| 9187 | 6F258EB6A4B5324A | 2189 | 9350 | 21583 | 9350 |
| 9190 | 224EC3DCCC811D40 | 2174 | 15297 | 14057 | 15615 |
| 9190 | A216121F6B4FC02C | 2807 | 15611 | 14371 | 15929 |
| 9190 | 1265C2764B562429 | 2493 | 15933 | 14693 | 16251 |

All six ObjectId/Context pairs occur exactly once in each qualified comparison record; two of the corresponding script-local labels differ. Each Context is explicitly stored as an empty string and hashes to zero. This establishes a stored cross-script reference correlation independent of matching labels, not a resolved scene/model target.

A bounded raw-byte search over ordinals 9050–9349 (293 available records within the 2 MiB per-record cap, 22,476,233 bytes) found these values only in 9187, 9190 and 9300. A raw stored-byte pass over all 855 type-63 records and all 2649 type-3 records found no exact values or the selected full labels. The ten adjacent type-29 metadata-only containers had no exact key/label candidates.

A new bounded search of all 865 type-4288 records in packages 1–10 (12,813,493 raw stored bytes, no skips) found **no** exact 64-bit compact QD Guid field for any of the six IDs. It did find all six exact ObjectId fields in 22138 and 22152, both package 1; the production parser verifies their unique ObjectId/explicit-empty-Context pairs. This negative Guid search is limited to the indicated class, packages, and compact wire encoding; it does not exclude native binary or compressed object definitions elsewhere.

The real-archive verification is in Deviant.MovieTimelineInspectorProbe; the standalone synthetic test verifies malformed, zero, wrongly scoped, duplicate and additional unknown fields, native signed widths, and exact text/numeric Context encodings.
