# Named gameplay animation graph references (PC)

Qualified against installed PC executable SHA-256 `ecf52321921387e683904e089082d76b973326fc093af14e524056715519c1cf` and archive index SHA-256 `e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4`. A **stored graph-node label plus exact typed clip reference**, not original filename recovery, character ownership, actual runtime evaluation, or cinematic playback. No names inferred from overlap, proximity, or model labels.

## Native schema evidence

- `GMK_ANIMATION_DATABASE` type4234 (0x108A) registration `0x140A5DE16/1C`; `GMK_ANIM` v31 registration `0x140A5DD22..5A`. Actual database ordinal9169 explicitly references type15000/id2 at 9171; the latter has a COM_CONT type29/id497 reference to ordinal9172. All nested clip identity resolution is scoped to the explicit container, not a global numeric ID.
- `MG_DATA` v37 registration `0x14041C237..24E`; reader `0x1404293C0 -> 0x14041C300`. Reads request-name and float-parameter name tables (`0x14041C7E0`, `0x14041C990`) then graph (`0x140407F40` at `0x14041C4A4`). Framed COM_CONT v6 / LOADCONT v2 / MG_DATA_ v37, variant1. Later graph sections remain uninterpreted; no write.
- Graph header `0x1404061A0`: 17 dwords (`0x1404061D0..1E3`), 40 kind counts (`0x14040621F..283`), 13 auxiliary counts (`0x1404062A0..2FC`). Native constructor `0x1404064F0` sets table descriptors. +0x128 table reader `0x140411720` consumes no serialized bytes, initializes defaults. +0x140 table reader `0x1404115B0` calls node reader `0x140405E50`.
- Node reader `0x140405E73/7F/8B/97/A3/B6`: kind u32, nodeID u16, two dwords, length-prefixed stored label, per-kind index u32. Exact native join `0x140405EF9..F2C`: kind selects `graph+0x158+kind*8` descriptor, stored index multiplied by node-kind payload stride and added to descriptor data offset. This proves the label's exact kind2 row linkage.
- Kind0 vtable `0x141DCF860` reader `0x140410410`: three dwords (`0x140410473/494/4B6`), 12 bytes per row. Qualified profile has zero kind1 rows. Kind2 vtable `0x141DCF800` assigned `0x1404067E1/7E9`; reader `0x1404102E0` loops runtime stride 0x140, calls `0x140424210`: 2x40-byte transforms (`0x1405FEF10`: rotation 16 bytes at `0x1405F9560`, two 3-float vectors at `0x1405FF1A0`); 2 dwords + 4 single bytes; four 11-byte v37 subrecords (`0x140412DC0`); 6 bytes (`0x140419370`); final 8-byte typed reference (`0x14042435D -> 0x14052C410`). Serialized stride150. Type2033 must uniquely resolve ANIMDATA in the explicit container. Ambiguous or missing members stay unresolved.

## Qualified sources

All 48 type15000 graph prefixes (40,831,508 bytes) checked: 40 v37 sources with 11,260 named graph reference rows and unique outer archive container type/ID. Eight older versions explicitly unsupported: 95831/158303/210050 (v33), 140732 (v32), 152428/233203 (v30), 156822/185938 (v29). This census is not proof all 11,260 nested members have been independently opened. Four actual source containers independently opened and member references resolved:

| Graph ordinal | Container ordinal | Graph uses | Unique member identities | First sample name/id |
|---:|---:|---:|---:|---|
| 4299 | 4300 | 21 | 16 | STD_CYC / 11510 |
| 9171 | 9172 | 421 | 241 | STD_COFFEECYC / 3400 |
| 9176 | 9177 | 760 | 271 | STD_CYC / 224 |
| 29095 | 29096 | 599 | 255 | TOWALK135R and DEFAULTSLO2_TOWALK135R / 3718 |

Graph29095 kind2 rows 180 and184 both reference `dc-object/75/2033/3718`. A separate exact TOWALK135R label refers to native clip8916; names are not collapsed. Existing compatible playback/export smoke selected the exact named locator, rejected wrong member path and other invalid selections, and produced changed geometry on all 48,179 evaluated Alice compatibility-test vertices in 2.4s (78 mapped relative motion tracks) plus FBX of 93,165,184 bytes SHA-256 `B02623BB1FCEE2E99A13CF49E3C62E92F8DFDB2DEEF7D208679476F0DF5B85EF`. **Alice compatibility, not original actor proof.** Existing exporter losses remain visible.

Animations view exposes per-graph search/sort by stored label, ID, timing, frames, primary tracks, usage count, exact source/member provenance. Character unresolved until independently proven. Timing derives from existing qualified ANIMDATA v14 table reader; absence does not erase a verified name/reference. Reads on demand, cancellation/drain-aware.

## Reproduction

`dotnet run --project tools/Deviant.GameplayAnimationGraphProbe -c Release` runs synthetic controls. Add `-- <BigFile_PC.idx> --coverage` for the four actual source sets and prefix census. `dotnet run --project tools/Deviant.GameplayAnimationGraphUiChecks -c Release -p:GenerateDesktopArtifacts=false -- <BigFile_PC.idx> <optional PNG directory>` runs hidden real Animations UI tests and optional actual RenderTargetBitmap screenshots, never showing a window. `Deviant.CompatibleClipSmoke` verifies exact named selector and existing preview/FBX. No extracted commercial assets included.
