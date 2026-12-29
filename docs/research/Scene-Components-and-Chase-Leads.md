# Read-only scene component inspection and stored chase leads

## Exact scene sources

Installed PC index v18 SHA-256 `e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4`; dependency sidecar SHA-256 `c47f0fde7bd550ac88fca73ce67c97500460b788af5add98d18e756892ffee9e`. All identities below refer only to this source revision.

| Scene | Top-level ordinal | Archive pair | NODE count | Entity count | Native frames | Uniquely associated nodes |
|---|---:|---|---:|---:|---:|---:|
| FUN_FAIR_CYCLO | 64905 | 29/5729 | 110 | 110 | 244 | 109 |
| FUN_FAIR_OUTSIDE | 61016 | 29/2305 | 1454 | 1454 | 3042 | 1452 |

CYCLO includes ENTCATLG v2 entity 2207/34333 on NODE 2002/394759 with catalog 3/2666 (archive ordinal64906, stored name FUN_FAIR_CYCLO), and entity 2207/34334 on NODE 2002/394765 with catalog 3/2376 (ordinal64740, SKY_FUNFAIRNIGHT). OUTSIDE's ENTCATLG v2 stored names include FUN_FAIR_OUTSIDE (catalog 3/1068, ordinal61017) and FUN_FAIR_OLDSHOP (catalog 3/1069, ordinal64031), and the same SKY_FUNFAIRNIGHT.

Read the first serialized subclass only at the established COM_CONT v6 / LOADCONT v2 / ENTITY v7 boundary. The four ENTITY v7 typed pairs are Node and unnamed Reference1–3, each read at its exact source extent; absent 0/0 stays absent. Resolve only local native typed identity in the owning directory; even a same-number archive entry or different native type is not a match. Unknown fields retain original source memory/extent, including unqualified subclass bodies and optional trailing additions. No runtime behavior, script ownership or scene membership is inferred from names or numeric proximity.

| Native type | Serialized first subclass | CYCLO instances |
|---|---|---:|
| 2220 | PEMITINS v1 | 88 |
| 2064 | TRANSFOR v2 | 5 |
| 2019 | PARTICLE v21 | 4 |
| 2190 | PART_COL v3 | 4 |
| 2211 | IBLLIGHT v13 | 3 |
| 2207 | ENTCATLG v2 | 2 |
| 2007 | CAMERA__ v20 | 1 |
| 2050 | LIGHTABC v25 | 1 |
| 2174 | SCE_ZONE v20 | 1 |
| 2218 | LITPBV__ v8 | 1 |

The exact 2220/PEMITINS v1 first subclass has one 8-byte typed pair, all 88 CYCLO instances reference unique local PARTICLE 2019/8571. OUTSIDE independently has 1190 PEMITINS v1 entries (476→2019/8300, 476→8301, 238→8303, three unique local targets). TRANSFOR v2 has one raw flag byte after its tag/version, not a meaning assertion. Example native frame 2220/40038 on node 2002/486573 has exact subclass bytes `50 45 4D 49 54 49 4E 53 01 00 00 00 E3 07 00 00 7B 21 00 00`; base reference 2064/15386 resolves a TRANSFOR v2 member on node 2002/486572. No source payload media data retained.

Standalone scene component reader and probe passed 19 tests, including actual two-scene census, existing independent local resolver node association, unique/missing/ambiguous type-scoped edges, exact extents, unknown tag, unknown extra bytes, malformed subclass, raw flag, malformed base and foreign/cancel cases. Source model stores full source/revision, native typed reference, candidate identities, resolution and provenance. Future debug arrows must use only uniquely resolved exact links with independently known target/source placement, not raw or unbound edges.


## Selected-object inspector UI

Scenes → Inspector → Components displays the exact selected node identity and native component cards. A stored serialized tag/version and typed source identity are separate from interpreted fields. Resolved and unresolved/absent local references appear separately, with an Open local target button only when the unique same-section candidate can actually navigate to a known node/entity. Model-local mesh placement is not treated as scene provenance. Unknown subclass extent and at most 32 preview bytes are shown, along with complete card identity/revision and bounded candidate identity previews. No script or event ownership inferred, no editing or playback, no debug arrows yet.

Focused Release build (GenerateDesktopArtifacts=false) passed with 0 warnings/errors. Hidden actual FUN_FAIR_CYCLO scene UI probe passed 11 checks, covering initial empty controls, selected PEMITINS card and exact local Particle link, absence list, local navigation, TRANSFOR selection with raw flag (its legitimate typed Reference2 points back to emitter40038), canceled selection, unbound node clearing, and workspace unloading. The optional screenshot shows a detached inspector-only panel, not a full viewport, theme or animated sidebar acceptance test. No foreground application or installed game state changed.

## Selected-object debug reference arrows

Default-off toggle in Components. Only a selected scene NODE with an exact source ENTITY Node edge can provide the start. A unique local native target must be either an exact scene NODE or an independently decoded ENTITY whose own Node edge resolves uniquely to an exact local scene NODE. Source and target transforms must be available, finite and affine; coincident positions, self, absent/missing/ambiguous references, foreign identities and nonspatial resources remain inspector-only. Bound the display to 16 exact edges; original component list is unchanged.

Actual CYCLO NODE486573, ENTITY2220/40038, world (-30,10,-210) has exactly three qualified directed links:

| Stored field | Native target | Exact target NODE | World position |
|---|---|---|---|
| Reference1 | 2064/15386 | 2002/486572 | (0,0,0) |
| Reference3 | 2220/40039 | 2002/486574 | (-30,10,-190) |
| Particle | 2019/8571 | 2002/486525 | (-0.013246609,10.23914,-0.047054607) |

The actual source Node reference is self and is not drawn; Reference2 is absent, retained in the inspector. No script or event arrows are inferred.

The WPF diagnostic layer uses the current Helix camera view-projection and actual viewport size, never scene mesh geometry, never hit testing, with distinct field colors/typed labels and arrowheads terminating at the actual projected target. Direct3D positive-w and clip-space checks require both endpoints in-frame; no invented offscreen target, no arrow when projections coincide. Reproject only when camera matrix/size changes during the existing composition handler. Clear selected source immediately on selection change, toggle off, cancellation, suspend and scene unload. Actual scene preview admission required; structure-only browsing doesn't display floating arrows.

Focused Release builds passed 0 warnings/errors; 26 native-reader checks and 29 hidden WPF checks passed (including real target coordinates, invalid/missing/coincident/foreign/cancel cases; actual Helix camera projection, camera motion, duplicate, offscreen/behind, rendered pixel proof, default-off toggle, structure-only refusal, exact selection replacement, cancellation and unload clearing). The hidden UI lifecycle fixture uses actual CYCLO decoded world positions and a lightweight synthetic preview-admission state, not a live geometry render or a game launch. Projection-only raster has no scene geometry or sidebar; its two near-collinear long edges retain identical physical endpoints and distinct solid/dashed colors. Labels use a bounded collision-avoidance layout; a crowded label may be omitted (all exact references remain listed in the Components pane).
## Independent stored movie/event leads (not scene-linked)

The exact ordered dependency sidecar lists 244 entries for CYCLO and 3042 for OUTSIDE: no direct type63 script-bundle, type4288 cinematic, type4241 GMK or type2212 animation event references. Reverse scan of relevant scene and catalog pairs found the exact type3 scene/cat roots and type29 catalog bodies, but no direct cinematic owner. This is not absence of a runtime link by another mechanism. Global stored script name evidence is separate from verified scene-reference graphs.

A bounded read of all 5,479 type4288 scripts (360,678,901 source bytes, one resource at a time, no extraction/cache) yielded actual framed names:

| Script ordinal/native id | Exact name | SCRIPT v5 tag offset | MOV_MISC v7 tag offset | MOV_ELEM v1 offset; declared elements |
|---|---|---:|---:|---|
| 238101 / 15759 | CHASE_CARS | 488 | 543 | 598; 22 |
| 238437 / 17030 | CHASE_CAR | 496 | 550 | 604; 22 |
| 232613 / 16453 | LookForFunFair | 16860 | 16919 | 16978; 86 |

These three names are duplicated in independently length-prefixed SCRIPT v5 and MOV_MISC v7 framing. Stored script232195/native15769 additionally contains SCRIPT v5 `Evt_SNOW_CAM_CYCLO_ON` (tag6337) and `Evt_SNOW_CAM_CYCLO_OFF` (tag6572), with class0x1240/6 common action prefix and MOVIEABC v6 after SC_FRM_W v0. Script232195 and script232170/native15184 both contain QD length-prefixed property strings `FUN_FAIR_CYCLO - Alias` and `FunFairCycloA - Alias`, not an independently verified scene-binding yet.

CHASE_CARS script SHA-256 `e57a180dab6b1efa1cb6a3d2e71492bb959420e1dcd114ecbc4fadee6b710b97`; CHASE_CAR `8684d3118566b49a137cb1f9c8cb0b3eda7732c717c5262c5d15e6cae367822d`. Both lists start with class0xFD8/6 named `TimeControl`, followed at offsets823 and829 by a complete class0xFBA/6 MOVIE_PLAY_ANIM_ACTION; existing MovieTimelineReader independently decoded exact extents [823,1195) and [829,1201) with stored action name `X0701K_CHASE_HUNT_KF_X07KBADBOYCAR01_BEFORECARCRASH02_3`, same typed clip 2033/38257, distinct full primary alias keys 5955760879506070921 and10928209014645323112. No claim this is deleted, unreachable, or currently playable.

## Native executable qualification for next timeline milestone

Pinned installed executable SHA-256 `ecf52321921387e683904e089082d76b973326fc093af14e524056715519c1cf`, image base 0x140000000. Native class registration and serialization callbacks inspected read-only from this executable (no game launch or live attachment).

- Registration 0x140AE6441 supplies id0xFD8, 0x140AE6447 references exact string TIME_CONTROL_ACTION. MTICOA tag registration at0x140AE6310, v1 reader0x140AE65B0 and writer0x140AE66E0. Stored tag is padded MTICOA__ v1. Reader/writer consume 4 floats (+0x2a8/2ac/2b0/2b4), 1 byte (+0x2b8), 2 u64 keys (+0x2c0/2c8); total33 serialized body bytes. Property reader0x140AE73E0 names FadeInTime (+0x2ac), FadeOutTime (+0x2b0), RatioTarget (+0x2b4), UseSystemTime (+0x2b8), RatioVariable (two u64 fields); +0x2a8 computed as end minus start. No time-unit inference. Both chase samples' exact payload values are duration33333.33203125, fade-in0, fade-out0, ratio0.20000000298023224, flag0, distinct first ratio-variable key, common second key. Exact next class confirmed at offsets823/829.
- Registration 0x14080DCD1 supplies id0xFF7, 0x14080DCD7 references exact string MOVIE_EVENT_CAMERA_SYSTEM. MOVCAMSY v1 reader0x14080DDE0, writer0x14080DE60; distinct from MOVIE_ACTION_CAMERA_SYSTEM 0xFCC with later versions. LookForFunFair first action at16994 is class0xFF7/6, named `CamSys Event`, subclass MOVCAMSY v1 at17159. Native property helper0x14080D6A0 names TagExpression, CamSys Interpolation, and Use zoning. Reader/writer use counted string (actual value `introparc`), two raw flag bytes, then a collection helper (reader0x1409BFAD0/writer0x1409BFC80). Collection body not yet qualified; do not skip arbitrary bytes or claim complete timeline traversal. Current timeline decoder stops on these unsupported classes, so full chase/funfair list and exact scene-script ownership remain unresolved.

No scene overrides, editing, script execution or game launch in this milestone.
## Stored GameObject registry and scene-level script aliases

Validated installed PC archive index `e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4` and dependency sidecar `c47f0fde7bd550ac88fca73ce67c97500460b788af5add98d18e756892ffee9e`. This is a **stored alias target**, not runtime activation or a native scene NODE identity.

- Native type19000 GAME_OBJECT_GROUP `NOCHK___` v1 contains direct QD root `Objects` array hash `0x0590BAE3`; full-width `Guid` (`0x0004EBF4`) and explicit local Context are mandatory. Type19001 GAME_OBJECT_GROUP_COLLECTION `GOGCCHK_` v0 declares group membership by typed pairs. Duplicate GUIDs, group IDs, collection IDs, nonlocal/absent context and foreign source revisions cannot qualify.
- `GC_MESH` (`0x0B941A38`) `GCA_COM_INSTANCE` (`0x000106C5`) Catalog (`0x098A8317`) typed pair -> unique type3 COM_CONT v6 -> unique type29 environment owner via exact DEP table pair. Owners are candidates until independently decoded scene section identity and revision agree.
- `GC_SCRIPT_OBJECT_REFERENCE` (`0x0FCB7055`) contains Properties (`0x06CCD6A3`) `GCP_DYNAMIC_ENTITY_PATH` (`0x0B859988`) QdTransform (`0x080E6D0D`) Name and Mesh GCA_GAME_OBJECT full GUID + explicit context. This provides a child registry path rooted in an exact GameObject; mapping to native NODE/ENTITY and world position remains unqualified, even when a similar name exists.
- Scripts 232170/232195 have distinct full alias keys `DEA237FF66DFF47C` / `74754F64B220FF2E` for `FUN_FAIR_CYCLO - Alias`; both target ObjectId `674236051278EB15`, explicit local context. Group516 (`19000/6828`), collection33 (`19001/725`), Catalog3/2667 record64904, scene29/5729 record64905. Child `FunFairCycloA - Alias` targets `3083530B5E2BA5C6`, path `ARC_FUNFAIRCYCLO_ARC_FUNFAIRCYCLO_FUNFAIRCYCLOA` and exact Mesh GUID above; NODE unknown.
- Script232613 `FUN_FAIR - Alias` key `DF0192C5669018ED`, ObjectId `16CB54B2BF45C599` explicit local context. Group512 (`19000/5125`), collection32 (`19001/649`), Catalog3/1071 record61015 -> scene29/2305 record61016. Both actual scenes independently decoded in probe.
- Bounded installed archive census: 1,153/1,156 groups qualified, 218 collections, 41,742 declarations, 67 scene-root candidates. Exactly three group QD decodes (352,493,1126) hit the existing 128MiB cap; exact readable envelope and full-width GUID-marker negative census exclude unrelated targets within that profile only. A positive raw marker is **not** a declaration and blocks uniqueness; unknown encoding or unreadable envelope/collection remains unqualified. No raised memory cap.
- All 5,479 script containers visited, 5,092 qualified QD aliases/trailers, 6,357 qualified stored alias links spanning 63 candidate scene owners. Scene panel opt-in only, paged local results, shared retained-memory admission, source revision validation, cancellation releases all partial reservations. Navigation opens the exact source script roles, not an inferred action. No script runtime invocation, no source rewrite, no guessed script arrows; live scene/editor behavior remains later work.

Verification: `Deviant.SceneGameObjectRegistryProbe <BigFile_PC.idx> --all` and hidden `Deviant.SceneLinkedScriptUiChecks <BigFile_PC.idx>`; no game launch or visible UI window required.

## Read-only FX_EVENTS scene event inspector

Native type2193 FX_EVENTS single-class `FX_EVNT_` v3 qualified from exact native registrations 0x140217ced / 0x140217d07, reader 0x140219840, writer 0x140219cb0. Writer 0x140219f20..0x140219fc7 consumes a counted name, two raw flags, two counts and the first count's typed reference pairs; 0x140219fd1..0x14021a023 emits each second-count list's word count and raw uint32 words. No semantic guesses for raw flags or secondary lists. Only the exact typed local member, independently qualified ENTITY v7 Node pair and unique decoded NODE can navigate. An event has no proven spatial source, so the Events tab selects targets instead of fabricating arrow origins. No direct script-to-event bridge based on names.

Actual FUN_FAIR_CYCLO (record64905) frame236, type2193/native2638, payload [849732,851796), SHA-256 `a4dc24eab31feb47f53b217f9e06d897f81436cb52876880694dbf0ad87e7c36`. Name FUN_FAIR_CYCLOMAIN; opaque embedded LuaQ chunk [849774,851525), SHA-256 `08cc10c1f14337d2c39b67491621a9892748d22999607498f7f3d75fc2e66f9c`. Five counted events consume exact endpoint. CYCLO_OFF [851620,851680), CYCLO_ON [851680,851739) each declare three type2019 targets 8574/8575/8576, exact ENTITY v7 Node pairs2002/486569,486570,486571. CLASSIC OFF/ON reference2019/8571→NODE486525; onRegister contains no typed references. Embedded bytes, extents and hashes are read-only, never executed or decompiled; additional suffix bytes retained. Unqualified or truncated FX event frames do not discard other qualified frames, while duplicate/foreign/missing references never become navigation targets. The tab reads only the loaded scene on demand, cancellation clears partial results, and scene replacement/unload removes the old event result.

`Deviant.SceneEventUiChecks <BigFile_PC.idx>` verifies actual CYCLO events and exact target selection in hidden WPF controls, plus unknown trailing bytes, counted secondary lists, malformed/truncated and foreign inputs, cancellation, ambiguity, missing target and stale scene switching. No foreground UI or game launch.

### Embedded LuaQ bytecode (read-only)

The actual FUN_FAIR_CYCLOMAIN chunk has header `1b4c75615100010404040400`: standard Lua 5.1 binary shape, little-endian, 4-byte integer, size_t, instruction and floating number. Independently parsed entire 1,751-byte chunk to exact EOF: root `@FXEvent`, five child prototypes, 73 total instruction words, complete string/constant/line/local/upvalue tables. Format references: [Lua 5.1 chunk reader](https://www.lua.org/source/5.1/lundump.c.html) and [instruction field definitions](https://www.lua.org/source/5.1/lopcodes.h.html). This does not imply VM compatibility or runtime execution.

The exact straight-line root code creates `QDR.FX.FUN_FAIR_CYCLOMAIN` then stores five specific closures under the five unique event-name constants; the binding reader qualifies the whole initializer, exact registers, constant indices, unique child indices and same-frame event names. No other profile receives inferred bindings. CYCLO_OFF prototype0.2 lines29–38 has 16 words: three complete SELF/false-literal/CALL patterns for `SetActive`, then three SELF/CALL `Clear` patterns. CYCLO_ON prototype0.3 lines41–46 has ten words with three true-literal `SetActive` patterns. Stored debug locals identify parameters PRT_SNOW_CYCLO_MAINShape, PRT_SNOW_CYCLO_NEARShape and PRT_GROUND_SMOKE_CYCLOShape; no native argument-to-entity mapping inferred. onRegister prototype0.4 contains two complete stored literal `InvokeFXEventNow` patterns for CLASSIC_OFF and CYCLO_ON. Pattern summaries are not a decompiler, call execution, runtime guarantees, or cross-script identity.

`Lua51EventChunkReader` is bounded (2MiB chunk, depth32, 2,048 prototypes, 100,000 words/constants, 200,000 debug records, 64KiB string), exact hash/source extent/EOF checked. Unsupported header/chunk stays opaque in the scene event frame; unknown instruction opcode retains the raw word, raw SETLIST extension and CLOSURE upvalue words are labeled separately, malformed required counts reject. Events > selected event > Inspect bytecode shows exact static binding, prototype, constants, debug locals, words with offsets and bounded direct call patterns. UI listing is capped to first128 constants/locals/calls and first256 words, not an execution environment. Existing target selection remains independent. Hidden actual UI + parser checks include CYCLO six prototypes, 73 words, five exact bindings, direct patterns and literal strings, unsupported/truncated/oversized/mismatched source and stale selection; 39 total checks passed.

## Archive-wide scene-root schema census

The current exact source classification is the ordered PC v18 IDX/DEP owner table, type29 owner with an explicit type2202 environment reference. The independently validated installed table (373,748 rows, 1,002,543 dependency pairs) has 67 such candidates across 13 packages; **not a claim about unrecognized scene representations or every model-local container**. Production `SceneNativeSchemaIndex` reads only aligned SEGS v1 segment table and needed decoded class prefixes, exact DC_INFO v3 directory and DC_DATA22/23 object-wrapper extents. Direct QZIP is also supported at exact source bounds. One exact SCN_GLBL v17 frame required per root. Source revision checks include the IDX, dependency stamp and affected volumes; no disk cache or full geometry extraction. Whole scan is opt-in and capped 512MiB accounted physical input, 3 minutes, 4,096 roots/profiles, 1M frames, 2MiB logical range per request; shared asset budget, cancellation discards partial summaries and unload releases retained budget. Existing PEMITINS/TRANSFOR selected-component readers dispatch via the shared exact class registry, no scene-specific exceptions.

Installed actual production census: all 67/67 root candidates, 80,145 native frames, 37 distinct numeric-type/class-chain profiles, zero unavailable root diagnostics, 47,104,748 bytes accounted input including IDX and DEP (only ~10.6MB scene metadata reads), ~97KB retained summary. Independent full decoded CYCLO, OUTSIDE and third root1626 frame counts match the streamed metadata census. A profile's field-decoder availability is **not** a guarantee each body or every field is understood. Unknown tags/versions/deeper class boundaries remain raw. Schema tab lists counts, number of scenes, full observed tag/version chain, observed vs declared layers, reader capability and physical/decoded identity examples, searchable/paged only upon explicit index action. Same-revision archive scene switches reuse the result.

| Most-derived observed native prefix | Instances | Scene roots | Interpretation |
|---|---:|---:|---|
| 2002 NODE v5 | 37,122 | 67 | Typed hierarchy/matrix profile |
| 2220 PEMITINS v1 | 23,331 | 39 | Typed reference, remainder raw |
| 2137 FILETEXT v24 | 4,076 | 67 | Declared4/observed3: deeper raw |
| 2048 LIGHTABC v25 | 3,567 | 61 | Declared5/observed4: deeper raw |
| 2178 LIGHTABC v25 | 2,606 | 57 | Declared5/observed4: deeper raw |
| 2211 IBLLIGHT v13 | 1,977 | 67 | Existing typed light projection |
| 2049 LIGHTABC v25 | 1,364 | 57 | Declared5/observed4: deeper raw |
| 2164 BILBOARD v19 | 859 | 26 | Generic typed base, subclass raw |
| 2208 BILBDATA v19 | 859 | 26 | Observed raw |
| 2181 PORTAL__ v11 | 654 | 35 | Generic base, subclass raw |
| 2219 DECALPRO v4 | 439 | 10 | Generic base, subclass raw |
| 2064 TRANSFOR v2 | 386 | 67 | Typed raw flag, remainder raw |
| 2009 MESH____ v29 | 267 | 35 | Scene schema base; other model readers separate |
| 3 LOADCONT v2 | 251 | 67 | Generic container prefix |
| 2207 ENTCATLG v2 | 251 | 67 | Typed instance/name/catalog pair |
| 2019 PARTICLE v21 | 240 | 42 | Base references, subclass still raw |
| 2007 CAMERA__ v20 | 217 | 67 | Base, subclass raw |
| 2218 LITPBV__ v8 | 214 | 67 | Base, subclass raw |
| 2195 LENSE_FL v10 | 200 | 33 | Base, subclass raw |
| 2174 SCE_ZONE v20 | 188 | 67 | Declared5/observed4: deeper raw |
| 2133 SHADCUST v91 | 177 | 50 | Generic prefix; material readers separate |
| 2231 FOGDVOL_ v1 | 130 | 28 | Base, subclass raw |
| 2020 PARTICLE v28 | 112 | 42 | Distinct raw single-class profile |
| 2190 PART_COL v3 | 110 | 42 | Base, subclass raw |
| 2177 ACDB____ v7 | 98 | 44 | Observed raw |
| 2222 EVZONE__ v1 | 68 | 20 | Base, subclass raw |
| 2193 FX_EVNT_ v3 | 67 | 67 | Typed event framing; Lua optional |
| 2202 SCN_GLBL v17 | 67 | 67 | Typed scene-root profile |
| 2232 DECALMAT v4 | 64 | 10 | Generic prefix |
| 2050 LIGHTABC v25 | 54 | 47 | Declared5/observed4: deeper raw |
| 2221 RAINGLOB v10 | 52 | 52 | Observed raw |
| 2130 MESHDATA v41 | 36 | 35 | Declared3/observed1: deeper raw |
| 20001 VIDEORES v1 | 15 | 2 | Generic prefix; Movies reader separate |
| 2168 VIDETEXT v13 | 15 | 2 | Generic prefix |
| 2217 PROCTEX_ v7 | 9 | 4 | Generic prefix |
| 2173 CAMSHDER v33 | 2 | 2 | Generic prefix |
| 2223 FXFLTVAR v1 | 1 | 1 | Observed raw |

`Deviant.SceneSchemaUiChecks <BigFile_PC.idx>` validates exact class dispatch, unknown version/numeric type, harmless opaque addition, malformed header, foreign revision, all-root current counts and budget, real cross-scene source receipts, UI filtering/unknown deeper, cancellation and unload. No foreground/game launch. The next typed-reader candidates should be the globally occurring PARTICLE and LIGHTABC families, not individual scene instances.

Production classification: 7 typed-reader profiles / 63,201 instances, 24 generic-prefix profiles / 15,786 instances, 6 raw metadata profiles / 1,158 instances. Final 26 schema + 29 existing component WPF gates passed (55 total), Release 0 warnings/errors.

## Particle emitter and particle-shape typed profiles

Pinned executable class registrations: native type2019 (0x7E3) `PARTICLE_EMITTER` at 0x1402a0236/0x1402a023c; type2020 (0x7E4) `PARTICLE_SHAPE` at 0x1402aece2/0x1402aece8. They share serialized tag `PARTICLE`, **different versions and class chains**: emitter COM_CONT v6 / LOADCONT v2 / ENTITY v7 / PARTICLE v21; shape single-class PARTICLE v28. PEMITINS v1 remains the emitter-instance reference layer. Existing registry dispatch keyed exact numeric type, eight-byte tags, class count and versions, not scene names.

`PARTICLE_EMITTER` v21 native reader0x1402a1ee0 / writer0x1402a24f0: exact body is 195 + 4×stored-float-array-count bytes, including four typed local reference pairs. First reference is independently verified type2020 particle shape; native SetParticleShape registration 0x14029f5a1 supplies type0x7e4 formal parameter. Native named properties at 0x14029f37f onward validate object offsets LifeTime(+0x1e4), WindStrength(+0x1d8), WindDirection(+0x1dc), WindInfluence(+0x1e0), SpawnOnVel(+0x420), SpawnOnRot(+0x424), TrailAmount(+0x4a8), SecondaryAmount(+0x4a4), Distribution(+0x3ac), SpecialBehavior(+0x3a8), CollisionLayer(+0x49c). Other slots are labeled raw native object offsets (including word0x418, not assumed particle maximum/count). Exact raw values and byte extents retained; no guessed time/distance units.

`PARTICLE_SHAPE` v28 reader0x1402b1df0: five variable opaque shader table blocks at native offsets0x98/0xc8/0x38/0x68/0xf8 via reader0x14067edd0. Each has counted members; for nonempty table two raw header words; each nonzero-size member has size, mode, 16 raw identifier bytes and the counted opaque blob. These are never executed/compiled and their contents are not exported by this inspector. Exactly 193 fixed serialized bytes follow. Typed source pair at native0x220 references the local shader controller; native reader's post-load checks 0x1402b2726.. explicitly look for type0x855 (=2133). Native registration0x1402ae48d onward names MaxParticleSize, SpawnVel/Variation/Spread, SpawnInertia, SpawnLOD and size LOD parameters, LifeTime/LifeVar, Weight/WeightVar, Damping/Stickyness, Size0/1/2/Mid/Var/Ratio, VelStretch, Vortex0/1/2/Mid/Freq, Bouncyness, RotSpeed/Mode and related flags. Unlabeled fields remain raw. No arbitrary seek from end or filename-based mapping; every variable block is traversed to reach fixed fields safely, and trailing optional bytes remain opaque.

Actual representative source scenes records64905 (FUN_FAIR_CYCLO),61016 (OUTSIDE),2343 and3803 contain 16 emitters and 13 shapes; all required profiles decode to exact frame endpoints, all sampled emitter shape and shape shader typed pairs resolve uniquely in the same source. Examples: CYCLO2019/8574→2020/2102→2133/85665; stored emitter LifeTime3/raw word0x418=15000, shape LifeTime3/SpawnVel≈1.2/MaxParticleSize≈0.037. OUTSIDE2019/8300→2020/2099; emitter LifeTime3/raw word0x418=1500, shape LifeTime≈3.8. No semantics inferred from these numerical differences. Selected emitter or exact PEMITINS reference card shows corresponding source identity, related shape, named and raw fields, opaque shader table counts/extents; unresolved/ambiguous links do not fabricate shape association. Existing debug arrows use direct spatial references only. No particles rendered or simulation executed. UI displays up to128 scalar values per profile, all parsed values retained in the model.

`Deviant.SceneParticleUiChecks <BigFile_PC.idx>`: exact endpoints and local links in four independent sections, named fields, opaque shader data, additive trailing bytes, malformed/truncated required fields/counts, unsupported version, foreign revision, ambiguous shape, actual selected emitter and emitter-instance controls, unload. 25 focused actual/negative checks passed, Release 0 warnings/errors. Schema census now advertises these two dedicated reader profiles, not a claim every payload has qualified; no other profile changed.

Class-wide follow-up: headless Deviant.SceneParticleCensus <BigFile_PC.idx> uses the same exact dependency/root/SEGS prefix walker with an explicit selected-particle payload validation mode (128MiB global cap, selected frames only). All 42/42 particle-containing roots: 240/240 emitters,112/112 shapes, 240 unique local type2020 shape links,112 unique local type2133 shader links. Zero absent/other/ambiguous links, unknown suffixes or diagnostics. Accounted 50,947,257 source bytes including IDX/DEP, all reservations released; no full geometry or disk cache. The normal UI schema census remains metadata-prefix only. Capability classification now 9 typed-reader profiles/63,553 instances,23 generic-prefix/15,546,5 raw/1,046. Existing 26 schema and29 component/arrow gates also pass.

## LIGHTABC v25 and native light subclass families

Native pinned callbacks: base LIGHTABC v25 reader0x140271710 with helpers0x140271800,0x140271d70,0x140272460. Exact serialized base: 22 raw flags/words, twelve scalar floats, typed pair at body+70, four additional floats only when type is neither 0 nor 0xffffffff and id is nonzero, then 34 bytes and counted stored name. The fifth class is reached by this exact framing, not tag scanning. RGB object light-data+0x40/44/48, Intensity +0 and Radius virtual slot0x408 are corroborated by native SetIntensity/SetRadius wrappers 0x140273080/0x1402733d4. ShadowAttenuationFar object+0x1e0 is corroborated by property callbacks0x14027d150 and0x140285030; other base flags/floats remain raw. No presumed units.

| Native class | Versioned tag | Reader/writer callbacks | Typed profile |
| --- | --- | --- | --- |
| 2048 SPOT_LIGHT | SPTLIGHT v33 | 0x1402837a0/0x140283a70 | 45-byte subtype; raw fields; no guessed cone-angle mapping |
| 2049 POINT_LIGHT | PTLIGHT_ v28 | 0x14027b920/0x14027b9a0 | 9-byte subtype; raw face flags and scalar fields |
| 2050 DIRECTIONAL_LIGHT | DIRLIGHT v30 | 0x140268ed0/0x140269060 | Optional shadow body; count, LightFar, raw scalar/split fields |
| 2178 PROJECTOR_LIGHT | PRJLIGHT v8 | 0x14027fb90/0x14027fd90 | 44-byte subtype; ProjectionWidth/Height, PenumbraWidth/Height, ProjectionFar |

Native LIGHTABC body+3 flags word is assigned to light-data+0x80 by0x140271a04. Directional callback0x140268eeb/0x140268ef2 tests bit1; if clear the subclass has no required body, if set it reads 17+4*splitCount bytes. All seven real empty-tail variants follow that exact flag; an enabled but truncated body is still rejected. LightFar registered at0x1402683aa, split count method0x1402683e7. Projection width, height, penumbra width/height and far callbacks0x140261e00/0x140281700/0x140281710/0x140281720/0x140281730 corroborate object offsets0x4d0/0x4d4/0x4dc/0x4e0/0x2c0. Unknown values retain raw bit patterns, source byte extents; unsupported fifth version keeps raw subclass. Selected entity inspector shows actual stored light name, exact subtype, fields and local typed reference, without rendering or simulating light. Conditional-disabled pairs remain visible raw, not graph edges.

Independent representative metadata in FUN_FAIR_CYCLO64905, OUTSIDE61016, Ambassador Bridge2343, Amanda Garden3803 qualified all230 light bodies; exact counts are not scene-specific parsing logic. Global headless Deviant.SceneLightCensus <BigFile_PC.idx> qualifies all67 exact classified scene roots, all7,591 lights: 3,567 spot / 1,364 point / 54 directional / 2,606 projector. Of scoped reference pairs 787 resolve uniquely within owning native directory; 6,804 are absent or conditional-disabled; zero unresolved, unknown suffixes or diagnostics. Seven directional omissions have bit1 clear. Physical accounting 47,653,857 bytes including IDX/DEP, far below 128MiB selected-payload cap, all memory reservations released. Normal schema index stays metadata-only; no full geometry, raw data extracted to disk, game launch or rendering claim.

26 focused headless checks cover exact numeric tags/version, class chain, conditional reference, required truncation, flag-clear optional omission, additive suffix, unsupported subclass, foreign revision, bounded count, cancellation and entire actual root inventory. Desktop and updated schema UI test project compile clean; UI not launched during this milestone.

## CAMERA v20 native scene optics profile

Native numeric type2007 (0x7d7) confirmed at class registration0x1401e5ba6; version20 callback registration0x1401e5ab2/0x1401e5ace points to reader0x1401e6d90 and writer0x1401e7460. Exact chain COM_CONT v6 / LOADCONT v2 / ENTITY v7 / CAMERA__ v20. Reader/writer serialize a fixed 170-byte body, not a camera motion track.

Native direct property registrations0x1401e5031..0x1401e5744 confirm the named clipping planes, FieldOfView(+0x19c), AspectRatio(+0x1a4), Scale(+0x1a8), depth-of-field flags/parameters and focus ranges, lens focal length(+0x1e4) and aperture(+0x1e8), exposure mode, tone mapping, HDR and auto-exposure flags, bloom and brightness, stars and shutter speed/ISO. The registered TakeScreenshot byte is presented as stored value only, no execution. Reader helper0x1405e4f00 reads the 16-byte BloomColor1 vector in writer order +0x254,+0x248,+0x24c,+0x250; component semantics remain raw. No inferred angle units, camera trajectory, animation, runtime projection, color conversion, or shader association. CameraShader native property registration exists at0x1401e5782, but no separate typed shader pair proven in the 170-byte camera body, so the inspector does not fabricate one. Existing ENTITY reference slots are retained as exact local reference evidence.

Deviant.SceneCameraCensus <BigFile_PC.idx> headless selected-camera pass uses the same bounded dependency/scene directory prefix walker. All217 actual CAMERA v20 bodies across all67 currently classified scene roots qualified with exact endpoints. Every one has an exact unique local type2002 NODE pair; zero absent/other nodes, unknown suffixes or diagnostics. 47,120,495 physical source bytes including IDX/DEP, memory budget released, no disk extraction or geometry. The normal schema census remains metadata-only. Twelve focused headless checks (named exact value offsets, raw flags/enums, class/version scope, additive trailing bytes, required truncation, foreign revision/type, cancellation and global actual corpus). Desktop and existing schema UI checks compile Release clean; no UI launch.

## Camera system banks, not scene CAMERA object references

Native GC_CAMERA_SYSTEM registration0x1407a2b04 uses metadata registration0x140b2dd70, which names "Load Camera System" and "Camera". Attribute COMResource at0x140b2dfca with "Base type" at0x140b2e011..0x140b2e02b explicitly supplies native type0x109e (4254), registered under CAMERA_SYSTEM_BANK at0x140b1ae06. GC_CAMERA_ZONE registration0x14079bada uses compatibility metadata0x1408ee210 (ZonePriority, MsgEnter, MsgExit, AlwaysActive). These distinct classes must not be conflated with scene entity CAMERA type2007. Native MOVIE_ACTION_CAMERA_SYSTEM 0xFCC and MOVIE_EVENT_CAMERA_SYSTEM 0xFF7 use TagExpression, CamSys Interpolation, Use zoning and Found Footage orientation helper0x1409bfad0; no exact typed CAMERA or NODE pair in qualified fields. The native TagExpression runtime resolver and explicit bank-zone-to-scene-camera identity remain unqualified.

CAMERA_SYSTEM_BANK callbacks0x140b1aec0 (CSB_CHK_ v9) and0x140b1bad0 (v11) read raw object word +0x290 (u64), v11-only raw +0x2a0 (u32), then counted first object collection. Object reader0x140579e80 handles each nested object followed by bank insertion0x140b19610. Native type0x106b/4203 CAMERA_ZONE registered0x1408bf3c6. The nested object collection is not length-framed at each object; no arbitrary scan/resynchronization, no claimed complete count equality. Header metadata reader supports direct bounded COM_CONT v6, LOADCONT v2 (empty), CSB_CHK_ v9/v11; raw fields, exact stored common pair and trailer, first object type/class count, unknown nested and trailing extents retained. Other versions or broken required prefix reject. Scope is metadata only, no bank loading/execution or guessed links.

All68 actual type4254 archive resources have exact top-level headers, 67 v11 and one v9, all68 nonempty declared first collections and native type4203 as first object with class count9. Declared first-collection entries total1,862; no claim these individual records are decoded. Common reference rows: 67 type19000, one type2173, one type3. Physical bytes10,534,681 including IDX, 1KiB per bank; no whole-bank extraction or geometry. Headless Deviant.CameraBankCensus <BigFile_PC.idx> [--details] exposes exact per-resource identity, version/count, common pairs, source extents and unqualified nested body without raw assets. 22 checks passed including both versions, malformed/truncated required prefix, unsupported/foreign, additive trailing bytes, optional unmaterialized body, cancellation and actual full bank inventory. Budgeted metadata lease released. This is evidence toward camera-system behavior inspection, not cinematic playback or static camera linkage.
Camera bank first-zone metadata follow-up: exact native nested prefix 4203/class count9 -> COM_CONT v6 / LOADCONT v2 / SFE_LOAD v2 / SCPT_DAT v2 / MPA_CHK_ v2 / SENT_CHK v16 header. Native SFE_LOAD v2 registration0x140744602 calls reader0x140744890; SCPT_DAT v2 reader0x1407449f0 reads counted name and raw word; MPA_CHK_ v2 reader0x140828910 calls native typed pair helper0x14052c410. First-zone names qualified in all68 banks (50 distinct), every stored MPA pair is 4203/0xffffffff sentinel, not a scene CAMERA/NODE target. Remaining unqualified data starts immediately after SENT_CHK v16 header; the later native variable layers include MK_INFO v3, SZ_CHK v12 geometry and CZ_CHK v15/v18 behavior lists. Neither complete zone traversal nor action-link semantics are inferred. Unsupported optional first-zone prefixes retain bank metadata and diagnostic.

Scenes now has an opt-in Camera banks tab beside Schema, with explicit first-zone-only search/list, declared collection count, exact source ordinal and byte extents, common pairs, raw sentinel and unknown remaining data. Revision check and cancellation share existing Schema activity lifecycle; no eager load or persistent cache. The bounded service still accounts 10,534,681 input bytes, releases retained memory, all26 headless gates pass; Desktop and existing schema UI checks compile Release 0 warnings/errors. UI not launched in this milestone.

## Authored cinematic character catalog bridge

Native GC_CHARACTER registration0x14079a6ca uses property registrar0x140788bc0, which explicitly describes "Catalog for this character" at0x140788e89, Catalog at0x140788ec1, Base type at0x140788f08 and supplies base native type3 at0x140788f19. Native hash GC_CHARACTER=0x02DCBF62; exact GCA_COM_INSTANCE=0x000106C5/Catalog=0x098A8317, type=3 and nonzero Catalog Id. Read from the unique component/attribute in exact QD Objects hierarchy, preserving source Type/Id byte extents; unrelated/duplicate/unsupported fields stay unresolved. GC_MESH remains the separate scene root catalog relation; GC_CHARACTER is a stored authored model catalog, not actual performer selection.

Opt-in CinematicRegistryRoleIndex joins already qualified named script action+clip+alias rows on exact script identity, action role key, script/trailer hashes and full alias-target GUID+explicit Context using GameObject registry's unique group/collection and conservative negative-marker coverage. No label/path proximity. It resolves the separate exact authored character catalog type3 index identity, COM_CONT v6 table/LOADCONT v2, unique type29 companion pair and exact model archive identity. Read only decoded DC_INFO v3 directory (bounded selected SEGS prefix), native SKELETON/NODEAR IDs and node/mesh counts; no model geometry, rig decoding or clip-to-rig application. Same native directory ID pair is metadata context only. Registry rows with unknown/missing scope or child paths do not invent catalog/model identity.

Actual pinned corpus: all4,721 cinematic candidate scripts,149,553 complete action frames and149,487 named-role rows. Distinct16,761 exact script-role keys with qualified clip frames:12,557 unique registry targets/129,702 actions;2,665 incomplete scope/13,785 actions;1,522 context unavailable/5,959 actions;17 missing/35 actions. 10,144 exact role keys/118,014 actions have authored GC_CHARACTER catalogs, 563 distinct catalogs, all563 exact unique model containers and exact DC_INFO directories with one same-ID SKELETON and one NODEAR entry, no scene environment, zero directory diagnostics. 1,195 role targets have dynamic child paths; native NODE path binding remains unresolved. All563 model directory inputs accounted10,431,832 physical bytes (no geometry read); registry108,500,153 bytes; existing cinematic script inputs352,448,045 bytes. Memory reservations disposed.

Independent examples from stored script232195:
- Kara role exact registry Guid0x2A128FE325C9F41A, authored Catalog3:819, catalog archive229093, exact model container229094 and SKELETON/NODEAR IDs688, 16 actions.
- Luther Guid0x12827C3E22C4A7B3, Catalog3:1750, archive229453 ->229454, IDs502, 8 actions.
- Alice Guid0x1AE19613DF98F100, Catalog3:1250, archive177407 ->177508, IDs356, 28 actions; exact variant previously qualified by separate Alice model tests.
- Car role Catalog3:1613, archive229301 ->229402, IDs779, 14 actions. GC_CHARACTER may represent nonhuman animated objects; not assumed human by class or label.

Animations cinematic action browser now has opt-in "Resolve stored character catalogs", searchable registry label/full GUID/catalog/model container, new authored character catalogs and unique registry declarations filters, separate provenance column with exact variant identity and source fields. Existing direct/fallback stored item links and rigid preview unchanged. No runtime performer or clip compatibility assertion, no actual playback enabled solely by authored association. 26 registry synthetic gates (including exact component, optional additions, unrelated/duplicate/unsupported), 17 full-corpus gates including known authored model variants, same-ID directory candidates, foreign revision/hash, unresolved child paths and released memory. Desktop and MovieActorRoleUiChecks compile Release 0 warnings/errors; no GUI launch.

## Authored cinematic clip/model primary rig-key correspondence

The opt-in compatibility index deduplicates only existing exact authored clip/catalog/model/rig directory associations, not all clips against all models. Exact clip framing COM_CONT v6 / LOADCONT v2 / ANIMDATA v14 variant2; walk counted gate, optional 0x4000, primary 0x40, optional secondary and 0x100 tables using the established native reader widths; read only the primary key rows and optional post-table per-track flags when the known flag profile permits. No encoded curve/stream sampling. Unsupported version or frame extent remains unknown. Nonzero primary keys must be present, unique and in native sorted order; root zero is not a bone claim and its relative flag is retained separately when available.

Model rig metadata is read from exact authored type29 source and pinned DC_INFO digest. Walk exact DC_DATA member header/extent sequence only as far as selected SKELETON type2013 and NODEAR type2138; materialize only the bounded selected metadata members. Reuse existing native SKELETON v15, NODEAR v4 body v14 and typed EntityNode binding readers including validated matrix/descriptor/parent counts and hierarchy. Compact descriptor keys, both native member identities and exact source extents retained for the compatibility receipt. For each deduplicated pair, every nonroot primary key must match exactly one rig descriptor. Missing or ambiguous descriptor keys, unsupported track layout, foreign source/member identities and missing required metadata never become successful matches. Flags/secondary tracks, roots, translation policy, actual pose/skin deformation and runtime performer selection remain independently unverified. A key match cannot authorize playback.

Actual all15,774 deduplicated authored variant pairs across118,014 action uses: 13,547 primary nonroot-key matches (92,162 actions);1,647 missing/ambiguous (21,884 actions);262 unsupported key layout (2,587 actions);266 unsupported clip metadata (1,279 actions);52 rig metadata unavailable (102 actions, including NODEAR extra objects). 563 distinct rigs attempted/559 exact structural bindings qualified;12,454 distinct clips attempted/12,287 key-table profiles qualified. Track flags qualified15,218 pairs, root-relative flag present in92 pairs. Independent caps192MiB each: actual rig input166,678,212 bytes and clip metadata20,243,248 bytes; complete scope, no limit reached, no geometry/FBX or persistent cache, all reservations released. Known actual script232195 authored variants: Kara 9 primary matches/7 missing or ambiguous; Luther 0/8; Alice 15/13; Car 11/3. These are exact authored variant-specific outcomes, not generalized by label or all variants of any character.

Cinematic action browser exposes opt-in "Check associated rig keys", distinct primary-key compatibility column and match/mismatch/unknown evidence filters, per-pair selected provenance and complete/partial scope summary. No playback enabled solely by metadata. 19 headless checks cover optional tables, same result as existing complete table reader on exact fixture, gated/unknown flags, root-relative status, duplicate/missing/ambiguous keys, foreign rig, declared truncation, full actual deduplicated corpus and actual variants/provenance, budget release. Desktop and existing movie role UI checks compile Release 0 warnings/errors; no GUI launch.

## Exact authored cinematic isolated preview and animated export handoff

The authored action browser offers Preview authored variant and Export animated FBX only on exact stored GC_CHARACTER catalog + exact primary key-match + qualified flags/root policy + native SKELETON/NODEAR identity. This is a candidate gate, not playback proof. Immutable AuthoredCinematicClipRequest revalidates source revision and all pinned volume/index/dependency stamps, exact stored script/action SHA-256 and typed clip/alias keys, exact registry declaration GUID and authored catalog plus collection membership, exact catalog-to-container pair before handoff. The selected model is navigated by exact catalog and skeleton member identity, never label. Full direct clip decoding is attempted before geometry navigation; unsupported decoder profile fails with its real reason. Explicit Cancel and navigation/selection checks prevent stale publication.

Existing native CompatibleArchiveClipSession now has explicit top-level inline selector distinct from container-member selectors. Verify unique type2033 index identity, complete direct ANIMDATA frame, native stream descriptor, exact aligned source sizing and EOF; pin exact source extent and SHA-256. Then use the existing fully validated native skeletal binding, reference pose, root policy, full sample decoder and skinned preview geometry. Reopened animated FBX sampling uses the same exact selector/digest and revalidated authored source; no tolerance relaxation or implicit runtime performer/scene-relative claim. Original gameplay assignment, manually selected container clip and rigid item paths retained.

Headless actual automatically selected up to five shortest distinct qualified clip pairs per exact authored catalog in script232195 (numeric identity only; no name join), no persistent cache or GUI. All three variant preview gates produced finite changing joint matrices and actual deformed geometry:
- Kara Catalog3:819, model229094, SKELETON688: clip232209 duration11.733s,433/435 moving joints,51,149/51,149 changed vertices. Strict FBX input sampling rejects AnimationFbxInterpolationTolerance. Alternative exact clip146112 duration30.333s,192/435 moving joints,7,057/51,149 changed vertices; exact named in-memory FBX inputs435 joints qualified.
- Alice Catalog3:1250, model177508, SKELETON356, clip232207 duration9.200s,492/492 moving joints,48,179/48,179 changed vertices; exact named in-memory FBX inputs492 joints qualified.
- Nonhuman Car Catalog3:1613, model229402, SKELETON779, clip232213 duration10.000s,4/16 moving joints,5,908/31,374 changed vertices; strict FBX input sampling rejects AnimationFbxInterpolationTolerance. Preview remains valid; export failure is surfaced and no invalid output is published.

No FBX file generated in tests; two exact in-memory animated export-input paths qualified, others explicitly refused. All four attempted actual direct clip SHA mismatch negatives reject. Separate headless --gates tests unsupported/missing/ambiguous key/registry profile, root-relative flag, missing rig identity, pre-cancelled request, wrong native ID and foreign source identity. Memory released to zero after bounded actual test; peak610,425,583 bytes. Desktop and existing MovieActorRoleUiChecks compile Release 0 warnings/errors; actual GUI not launched.
