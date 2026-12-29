"""Pinned DBH CHARACTER holder census. Read-only; no launch, calls or model claims."""
import argparse
import hashlib
import json
import struct
import time
from pathlib import Path

EXE_SHA = "ecf52321921387e683904e089082d76b973326fc093af14e524056715519c1cf"
INDEX_SHA = "e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4"
BASE = 0x140000000
REGISTRY = 0x142A149C0
CHAR_DESC_VT = 0x141DF2A08
CHAR_VT = 0x141E153F8
STATE_VT = 0x141E5FF80
CHAR_NAME = 0x141E0DBC8
ARCHETYPE_DESC_VT = 0x141DEF618
ARCHETYPE_VT = 0x141E9B738
ARCHETYPE_NAME = 0x141E99120
ARCHETYPE_TYPE = 4640
MAX_HANDLES = 4096
MAX_READS = 16384
MAX_BUCKETS = 4096

class Unqualified(ValueError):
    pass

def require(condition, reason):
    if not condition:
        raise Unqualified(reason)

class Census:
    def __init__(self, reader, base, deadline, database_only=False, owner_limit=None, bucket_start=0, database_registry=False, active_state=False, owner_id=None, catalog_lineage=False, bucket_count=None, archetype_registry=False):
        self.reader, self.base, self.deadline = reader, base, deadline
        self.database_only = database_only
        self.owner_limit = owner_limit
        self.bucket_start = bucket_start
        self.bucket_count = bucket_count
        self.database_registry = database_registry
        self.archetype_registry = archetype_registry
        self.active_state = active_state
        self.owner_id = owner_id
        self.catalog_lineage = catalog_lineage
        self.trace = []
        self.descriptors = {}
        self.member_buckets = {}
        self.bucket_heads = {}
        self.handles = 0

    def va(self, preferred):
        return self.base + preferred - BASE

    def read(self, p, n):
        require(0x10000 <= p <= 0x7fffffffffff - n and 0 < n <= 0x8000,
                "invalid bounded address/extent")
        require(len(self.trace) < MAX_READS and time.monotonic() < self.deadline,
                f"read count/deadline exhausted (reads={len(self.trace)}, handles={self.handles})")
        data = self.reader(p, n)
        require(len(data) == n, "partial memory read")
        self.trace.append((p, data))
        return data

    def ptr(self, p):
        q, = struct.unpack("<Q", self.read(p, 8))
        return q

    def uint(self, p):
        return struct.unpack("<I", self.read(p, 4))[0]

    def aligned(self, p):
        require(p >= 0x10000 and p % 8 == 0 and p < 0x800000000000,
                "missing or invalid aligned pointer")
        return p

    def descriptor(self, native_type):
        if native_type in self.descriptors:
            return self.descriptors[native_type]
        registry = self.aligned(self.ptr(self.va(REGISTRY)))
        group = registry + 16 * (native_type // 1000)
        count = self.uint(group)
        slot = native_type % 1000
        require(slot < count <= 1000, "unqualified descriptor group count")
        desc = self.aligned(self.ptr(self.aligned(self.ptr(group + 8)) + 8 * slot))
        if native_type == 4006:
            require(self.ptr(desc) == self.va(CHAR_DESC_VT), "foreign CHARACTER descriptor")
            name = self.ptr(desc + 0x228)
            require(name == self.va(CHAR_NAME) and self.read(name, 10) == b"CHARACTER\0",
                    "foreign CHARACTER descriptor name")
        if native_type == ARCHETYPE_TYPE:
            require(self.ptr(desc) == self.va(ARCHETYPE_DESC_VT), "foreign PEDESTRIAN_ARCHETYPE descriptor")
            name = self.ptr(desc + 0x10)
            require(name == self.va(ARCHETYPE_NAME) and self.read(name, len(b"PEDESTRIAN_ARCHETYPE\0")) == b"PEDESTRIAN_ARCHETYPE\0"
                    and self.uint(desc + 0x48) == ARCHETYPE_TYPE and self.uint(desc + 0x40) == 0x1c8,
                    "foreign PEDESTRIAN_ARCHETYPE descriptor identity")
        count = self.uint(desc + 0x208)
        require(0 < count <= MAX_BUCKETS, "unqualified bucket count")
        buckets = self.aligned(self.ptr(desc + 0x200))
        result = (buckets, count)
        self.descriptors[native_type] = result
        return result

    def header(self, p, native_type, bucket, count):
        self.handles += 1
        require(self.handles <= MAX_HANDLES, "handle limit exhausted")
        p = self.aligned(p)
        raw = self.read(p, 0x40)
        # Native header contains volatile flags/refcounts unrelated to identity.
        # Compare only qualified fields (+4 type, +8 ID, +18 chain, +30 runtime,+38 group).
        self.trace[-1] = (p, raw[4:12] + raw[0x18:0x20] + raw[0x30:0x40])
        typ, ident = struct.unpack_from("<II", raw, 4)
        nxt, = struct.unpack_from("<Q", raw, 0x18)
        runtime, group = struct.unpack_from("<QQ", raw, 0x30)
        require(typ == native_type, "foreign handle type")
        require((ident & 0x7fffffff) % count == bucket, "foreign handle bucket")
        return {"handle": p, "type": typ, "id": ident, "next": nxt,
                "runtime": runtime, "sourceGroup": group}

    def chain(self, native_type, bucket, seen, ids):
        buckets, count = self.descriptor(native_type)
        if native_type not in self.bucket_heads:
            heads = []
            for start in range(0, count, 256):
                size = min(256, count - start)
                heads.extend(struct.unpack("<" + "Q" * size, self.read(buckets + start * 8, size * 8)))
            self.bucket_heads[native_type] = heads
        p = self.bucket_heads[native_type][bucket]
        while p:
            require(p not in seen, "cyclic or duplicate handle pointer")
            seen.add(p)
            h = self.header(p, native_type, bucket, count)
            require(h["id"] not in ids, "ambiguous duplicate native ID")
            ids.add(h["id"])
            yield h
            p = h["next"]

    def loaded(self, h):
        if not h["runtime"]:
            return False
        runtime = self.aligned(h["runtime"])
        require(self.ptr(runtime + 0x10) == h["handle"], "foreign runtime backref")
        return True

    def member(self, p, typ):
        # Verify the exact handle also belongs to its registered typed bucket.
        if not p:
            return None
        self.aligned(p)
        require(self.uint(p + 4) == typ, "foreign holder type")
        ident = self.uint(p + 8)
        _, count = self.descriptor(typ)
        bucket = (ident & 0x7fffffff) % count
        key = (typ, bucket)
        if key not in self.member_buckets:
            self.member_buckets[key] = list(self.chain(typ, bucket, set(), set()))
        matches = [h for h in self.member_buckets[key] if h["id"] == ident]
        require(len(matches) == 1 and matches[0]["handle"] == p, "foreign holder membership")
        h = matches[0]
        if not self.loaded(h):
            return None
        if not h["sourceGroup"]:
            return None
        self.aligned(h["sourceGroup"])
        return h

    def catalog_skeleton_lineage(self, catalog, skeleton):
        runtime = catalog["runtime"]
        count = self.uint(runtime + 0x40) >> 1
        require(0 < count <= 1024, "unqualified catalog runtime entry count")
        table = self.aligned(self.ptr(runtime + 0x38))
        entries = self.read(table, count * 24)
        # Only the first qword of each 24-byte native entry is qualified.
        self.trace[-1] = (table, b"".join(entries[n*24:n*24+8] for n in range(count)))
        candidates = []
        for i in range(count):
            p = self.aligned(struct.unpack_from("<Q", entries, i*24)[0])
            typ = self.uint(p+4)
            if typ == 2013:
                candidate = self.member(p, 2013)
                require(candidate, "unloaded catalog skeleton")
                candidates.append((candidate, None, i, None))
            elif typ == 29:
                container = self.member(p, 29)
                require(container, "unloaded catalog companion container")
                cr = container["runtime"]
                children = self.uint(cr+0x34)
                require(0 < children <= 4096, "unqualified container child count")
                arr = self.aligned(self.ptr(cr+0x38))
                data = self.read(arr, children * 8)
                for j in range(children):
                    child = self.aligned(struct.unpack_from("<Q", data,j*8)[0])
                    if self.uint(child+4) != 2013:
                        continue
                    candidate = self.member(child,2013)
                    require(candidate, "unloaded container skeleton")
                    candidates.append((candidate, container, i, j))
        require(len(candidates)==1, "catalog skeleton count is not exactly one")
        selected, container, entry, child = candidates[0]
        same = None if skeleton is None else selected["handle"] == skeleton["handle"]
        return {"container":container,"skeleton":selected,"catalogEntry":entry,"containerChild":child,"sameRuntimeSkeletonHandle":same}

    def active_state_row(self, owner, states):
        p = owner["runtime"]
        state = self.ptr(p + 0x648)
        row = {"owner": owner, "state": state, "status": "unresolved active state"}
        if not state:
            return row
        self.aligned(state)
        require(state not in states, "duplicate animation state among owners")
        states.add(state)
        require(self.ptr(state) == self.va(STATE_VT), "foreign animation state vtable")
        require(self.ptr(state + 0xbf0) == p, "foreign animation state actor backref")
        root = self.ptr(p + 0x5b0)
        require(root and self.ptr(state + 8) == root, "stale animation state actor root")
        database = self.member(self.ptr(state + 0xbd0), 4234)
        graph = self.member(self.ptr(state + 0xb0), 15000)
        if not database or not graph:
            return row
        db = database["runtime"]
        group_type, group_id, graph_type, graph_id = struct.unpack("<IIII", self.read(db + 0xa8, 16))
        require(group_type == 4241 and graph_type == 15000 and graph_id == graph["id"],
                "foreign database graph typed reference")
        require(self.ptr(db + 0xb8) == graph["handle"], "foreign database graph holder")
        direct = self.ptr(p + 0x8d0)
        require(not direct or direct == database["handle"], "conflicting direct database holder")
        catalog = self.member(self.ptr(p + 0x8a0), 3)
        skeleton = self.member(self.ptr(p + 0x5c8), 2013)
        row.update({"database": database, "graph": graph, "catalog": catalog,
                    "skeleton": skeleton, "groupReference": [group_type, group_id],
                    "graphReference": [graph_type, graph_id],
                    "status": "active animation state holders" if catalog and skeleton else "unresolved active state"})
        if self.catalog_lineage and catalog and skeleton:
            row["catalogSkeletonLineage"] = self.catalog_skeleton_lineage(catalog, skeleton)
        return row

    def archetype_row(self, owner):
        row = {"archetype": owner, "status": "unloaded archetype"}
        if not self.loaded(owner):
            return row
        p = owner["runtime"]
        require(self.ptr(p) == self.va(ARCHETYPE_VT), "foreign PEDESTRIAN_ARCHETYPE runtime")
        catalog = self.member(self.ptr(p + 0x128), 3)
        database = self.member(self.ptr(p + 0x138), 4234)
        # Alternative list is separate authored property and not equivalent to Catalog.
        alternate = self.ptr(p + 0x130)
        row.update({"status": "unresolved archetype declaration", "catalog": catalog,
                    "database": database, "alternateCatalogListPresent": bool(alternate)})
        if not catalog or not database:
            return row
        db = database["runtime"]
        group_type, group_id, graph_type, graph_id = struct.unpack("<IIII", self.read(db + 0xa8, 16))
        graph = self.member(self.ptr(db + 0xb8), 15000)
        if not graph:
            return row
        require(group_type == 4241 and group_id == database["id"] and graph_type == 15000 and graph_id == graph["id"],
                "foreign archetype database graph typed reference")
        row.update({"graph": graph, "graphReference": [graph_type, graph_id],
                    "groupReference": [group_type, group_id], "status": "archetype-declared primary catalog/database"})
        # This is catalog's unique source member, not a live CHARACTER skeleton.
        # Missing/ambiguous lineage remains unknown; no native getter calls.
        if self.catalog_lineage:
            try:
                row["catalogSkeletonLineage"] = self.catalog_skeleton_lineage(catalog, None)
            except Unqualified as e:
                if str(e) not in ("catalog skeleton count is not exactly one", "unloaded catalog skeleton",
                                 "unloaded catalog companion container", "unloaded container skeleton"):
                    raise
                row["catalogSkeletonLineageStatus"] = str(e)
        return row

    def run(self):
        if self.archetype_registry:
            _, count = self.descriptor(ARCHETYPE_TYPE)
            stop = count if self.bucket_count is None else self.bucket_start + self.bucket_count
            require(0 <= self.bucket_start < stop <= count, "archetype bucket partition outside descriptor")
            seen, ids, rows = set(), set(), []
            for bucket in range(self.bucket_start, stop):
                for owner in self.chain(ARCHETYPE_TYPE, bucket, seen, ids):
                    rows.append(self.archetype_row(owner))
            return rows
        if self.database_registry:
            _, count = self.descriptor(4234)
            seen, ids, rows = set(), set(), []
            for bucket in range(count):
                for h in self.chain(4234, bucket, seen, ids):
                    loaded = self.loaded(h)
                    row = {"database": h, "status": "loaded typed database" if loaded else "unloaded typed database"}
                    if loaded:
                        group_type, group_id, graph_type, graph_id = struct.unpack("<IIII", self.read(h["runtime"] + 0xa8, 16))
                        row.update({"groupReference": [group_type,group_id], "graphReference": [graph_type,graph_id]})
                    rows.append(row)
            return rows
        buckets, count = self.descriptor(4006)
        seen, ids, rows = set(), set(), []
        states = set()
        require(0 <= self.bucket_start < count, "bucket start outside descriptor")
        stop = count if self.bucket_count is None else self.bucket_start + self.bucket_count
        require(self.bucket_start < stop <= count, "bucket partition outside descriptor")
        buckets = range(self.bucket_start,stop) if self.owner_id is None else [(self.owner_id & 0x7fffffff) % count]
        for bucket in buckets:
            for h in self.chain(4006, bucket, seen, ids):
                if self.owner_id is not None and h["id"] != self.owner_id:
                    continue
                if not self.loaded(h):
                    rows.append({"owner": h, "status": "unloaded"})
                    if self.owner_limit and len(rows) >= self.owner_limit:
                        return rows
                    continue
                p = h["runtime"]
                require(self.ptr(p) == self.va(CHAR_VT), "foreign CHARACTER runtime vtable")
                if self.active_state:
                    rows.append(self.active_state_row(h, states))
                    if self.owner_limit and len(rows) >= self.owner_limit:
                        return rows
                    continue
                database_ptr = self.ptr(p + 0x8d0)
                if self.database_only and not database_ptr:
                    rows.append({"owner": h, "status": "null database holder; other holders not read"})
                    if self.owner_limit and len(rows) >= self.owner_limit:
                        return rows
                    continue
                catalog = self.member(self.ptr(p + 0x8a0), 3)
                database = self.member(database_ptr, 4234)
                skeleton = self.member(self.ptr(p + 0x5c8), 2013)
                group = h["sourceGroup"]
                if group:
                    self.aligned(group)
                rows.append({"owner": h, "catalog": catalog, "database": database,
                             "skeleton": skeleton,
                             "status": "same-owner holders" if group and catalog and database and skeleton else "unresolved"})
                if self.owner_limit and len(rows) >= self.owner_limit:
                    return rows
        require(self.owner_id is None or len(rows)==1, "missing or ambiguous exact owner ID")
        return rows

def qualify(reader, base, database_only=False, owner_limit=None, bucket_start=0, database_registry=False, active_state=False, owner_id=None, catalog_lineage=False, bucket_count=None, archetype_registry=False):
    require(sum((database_only, database_registry, active_state, archetype_registry)) <= 1, "capture modes are mutually exclusive")
    require(not catalog_lineage or archetype_registry or (active_state and owner_id is not None), "catalog lineage requires exact owner ID and active state or archetype registry")
    require(not archetype_registry or (owner_id is None and owner_limit is None), "archetype partition requires complete bucket coverage")
    require(bucket_count is None or (isinstance(bucket_count, int) and 1 <= bucket_count <= MAX_BUCKETS and owner_limit is None and owner_id is None and not database_registry),
            "complete bucket partition cannot be mixed with owner limit, exact owner or database registry")
    deadline = time.monotonic() + 5
    a, b = Census(reader, base, deadline, database_only, owner_limit, bucket_start, database_registry, active_state, owner_id, catalog_lineage, bucket_count, archetype_registry), Census(reader, base, deadline, database_only, owner_limit, bucket_start, database_registry, active_state, owner_id, catalog_lineage, bucket_count, archetype_registry)
    rows = a.run()
    other = b.run()
    if rows != other or a.trace != b.trace:
        first = next(((hex(x[0]),len(x[1]),hex(y[0]),len(y[1])) for x,y in zip(a.trace,b.trace) if x!=y),None)
        raise Unqualified(f"mutating or inconsistent snapshots (rowsMatch={rows==other}, traceLengths={len(a.trace)}/{len(b.trace)}, firstDiff={first})")
    typ = ARCHETYPE_TYPE if archetype_registry else (4234 if database_registry else 4006)
    buckets, count = a.descriptors[typ]
    # Fingerprint the exact descriptor bucket table address/count and every head, not a claim of scene-wide atomicity.
    topology = hashlib.sha256(struct.pack("<QI", buckets, count) + struct.pack("<" + "Q" * count, *a.bucket_heads[typ])).hexdigest()
    return {"qualification": "two matching bounded holder snapshots only",
            "characterModelVerified": False, "archiveLineageVerified": False,
            "playbackVerified": False, "rows": rows, "ownerLimit": owner_limit, "bucketStart": bucket_start, "bucketCount": bucket_count, "registryBucketCount": count, "registryTopologySha256": topology, "databaseRegistryOnly": database_registry, "activeStateOnly": active_state, "ownerId": owner_id, "catalogLineage": catalog_lineage, "readsPerSnapshot": len(a.trace), **({"archetypeRegistryOnly": True, "observedActiveCharacter": False} if archetype_registry else {})}

def file_sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()

def live(pid, root, database_only=False, owner_limit=None, bucket_start=0, database_registry=False, active_state=False, owner_id=None, catalog_lineage=False, bucket_count=None, archetype_registry=False):
    """Explicit existing PID only; no automatic target discovery or launch."""
    import ctypes as c
    from ctypes import wintypes as w
    require(c.sizeof(c.c_void_p) == 8, "64-bit Windows Python required")
    root = root.resolve(strict=True)
    exe = root / "DetroitBecomeHuman.exe"
    require(file_sha(exe) == EXE_SHA and file_sha(root / "BigFile_PC.idx") == INDEX_SHA,
            "foreign executable or index")
    k = c.WinDLL("kernel32", use_last_error=True)
    def bind(name, restype, *argtypes):
        f = getattr(k, name)
        f.restype, f.argtypes = restype, argtypes
        return f
    openp = bind("OpenProcess", w.HANDLE, w.DWORD, w.BOOL, w.DWORD)
    close = bind("CloseHandle", w.BOOL, w.HANDLE)
    image = bind("QueryFullProcessImageNameW", w.BOOL, w.HANDLE, w.DWORD, w.LPWSTR, c.POINTER(w.DWORD))
    snap = bind("CreateToolhelp32Snapshot", w.HANDLE, w.DWORD, w.DWORD)
    class Module(c.Structure):
        _fields_ = [("size", w.DWORD), ("moduleId", w.DWORD), ("pid", w.DWORD),
                    ("globalUsage", w.DWORD), ("processUsage", w.DWORD),
                    ("base", c.c_void_p), ("imageSize", w.DWORD), ("module", w.HMODULE),
                    ("name", w.WCHAR * 256), ("path", w.WCHAR * 260)]
    first = bind("Module32FirstW", w.BOOL, w.HANDLE, c.POINTER(Module))
    nextmod = bind("Module32NextW", w.BOOL, w.HANDLE, c.POINTER(Module))
    class Region(c.Structure):
        _fields_ = [("base", c.c_void_p), ("allocationBase", c.c_void_p),
                    ("allocationProtect", w.DWORD), ("partitionId", w.WORD),
                    ("size", c.c_size_t), ("state", w.DWORD),
                    ("protect", w.DWORD), ("type", w.DWORD)]
    query = bind("VirtualQueryEx", c.c_size_t, w.HANDLE, c.c_void_p, c.POINTER(Region), c.c_size_t)
    rpm = bind("ReadProcessMemory", w.BOOL, w.HANDLE, c.c_void_p, c.c_void_p, c.c_size_t, c.POINTER(c.c_size_t))
    # Do not request write, debug, suspension or elevated access.
    # VirtualQueryEx requires PROCESS_QUERY_INFORMATION; all access remains read/query only.
    handle = openp(0x1000 | 0x400 | 0x10, False, pid)
    require(handle, "process query/read access denied")
    try:
        creation, exit_time, kernel, user = w.FILETIME(), w.FILETIME(), w.FILETIME(), w.FILETIME()
        times = bind("GetProcessTimes", w.BOOL, w.HANDLE, *([c.POINTER(w.FILETIME)] * 4))
        require(times(handle, c.byref(creation), c.byref(exit_time), c.byref(kernel), c.byref(user)), "process creation time unavailable")
        start_time = (creation.dwHighDateTime << 32) | creation.dwLowDateTime
        require(start_time > 0, "invalid process creation time")
        buf, size = c.create_unicode_buffer(32768), w.DWORD(32768)
        require(image(handle, 0, buf, c.byref(size)), "process image path unavailable")
        require(Path(buf.value).resolve(strict=True) == exe.resolve(strict=True), "foreign process path")
        modules = snap(0x8 | 0x10, pid)
        require(modules and modules != c.c_void_p(-1).value, "module snapshot unavailable")
        try:
            m = Module()
            m.size = c.sizeof(m)
            ok, matches, count = first(modules, c.byref(m)), [], 0
            while ok:
                count += 1
                require(count <= 1024, "module cap exceeded")
                if Path(m.path) == exe:
                    matches.append((m.base, m.imageSize))
                ok = nextmod(modules, c.byref(m))
            require(c.get_last_error() == 18 and len(matches) == 1, "incomplete/ambiguous module enumeration")
            base, image_size = matches[0]
            require(base and image_size > REGISTRY - BASE + 8, "invalid module extent")
        finally:
            close(modules)
        def read(p, n):
            region = Region()
            require(query(handle, p, c.byref(region), c.sizeof(region)) == c.sizeof(region),
                    "VirtualQueryEx denied or incomplete")
            require(region.state == 0x1000 and not (region.protect & 0x100)
                    and (region.protect & 0xff) in (2, 4, 8, 0x20, 0x40, 0x80)
                    and region.base <= p and p + n <= region.base + region.size,
                    "unreadable/uncommitted or crossing region")
            out, actual = c.create_string_buffer(n), c.c_size_t()
            require(rpm(handle, p, out, n, c.byref(actual)) and actual.value == n,
                    "ReadProcessMemory failed or partial")
            return out.raw
        # Verify exact mapped native instructions too, not merely the disk executable.
        signatures = {
            0x1405665db: "488b05dee34a024863ca48c1e1044803c1443b007d52488b40084963c8488b04c8c3",
            0x140589590: "418bc60fbaf01f33d2488b4de7f731488b45d7488b1cd04885db74130f1f400044397308740c488b5b18",
            0x14074d401: "41b8a60f0000488d35ba076c01488bd6488bcbe897bbe3ff66c783180200000000488d05df556a0148890348c783200200",
            0x1408b11e4: "4883b9c8050000007475488b81c80500004885c074698b00c1e815a8017460488b89c8050000488b4130",
            0x14074d676: "488d8bd0080000488d942480000000e88647e0ff",
            0x140752246: "488d99a008000048833b00755248897c24408bb9b008000085ff7e35",
        }
        if archetype_registry:
            signatures.update({
                0x140cda7b0:"41b820120000488d1563e91b01488bc8e85be68aff",
                0x140588e78:"488d059967860148890389abf801000089",
                0x140557e93:"48895110488b84248000000048894118c7412001000000488b8424880000004889412833c948894b30488b442478488943388b442470894340894b44448943484c894b50",
                0x140cd90dd:"488bda488bf9488d05b6860e01488901488951084c89411033f648897118488971208971286689712c4088712e4088712f488d0523261c01",
                0x140cd97d2:"b903000000e8d4cd88ff488bf04885c0740d488b10488bc8ff525084c07503498bf64889742430488d15884d0e014489742428488bcfc744242028010000e8bbf987ff",
                0x140cd985b:"b98a100000e84bcd88ff488bf04885c0740d488b10488bc8ff525084c07503498bf64889742430488d15c75018014489742428488bcfc744242038010000e832f987ff",
                0x140cd1984:"488b4f084881c158020000488d542430e8272f61ff90488d8b28010000488bd0e8670488ff90488d4c2430e88c818aff488b4f084881c178020000488d542438e8f72e61ff90488d8b38010000488bd0e8370488ff9048",
                0x140a5dca5:"488d99b80000008bb1b0000000448bc7488bcb8bd6e871bfb1ff84c0751f488b0dce6cfb014533c9448bc78bd6e869eaadff488bd0488b",
            })
        if active_state:
            signatures.update({
                0x14089f09f: "4889bb48060000488b07488d542450488bcfff5048488b8b480600004881c1b0010000488d942448010000e8412dcbff4883bb40060000",
                0x140a605ee: "488d058bf93f01488903",
                0x140a60742: "498986f00b0000488b5608498d8ed00b0000e8b716afff488b16498d8ed80b0000e8a816afff",
                0x14041de65: "488db7b0000000498d5610488bcee8983f1300",
                0x140a5dca5: "488d99b80000008bb1b0000000448bc7488bcb8bd6e871bfb1ff84c0751f488b0dce6cfb014533c9448bc78bd6e869eaadff488bd0488bcbe8dec2b1ff",
                0x14089efd7: "488b80b8000000483986b00000007550488b4608483b83b0050000",
                0x140c764ef: "4c8d8f480100004c8d8738010000488d9740010000c644242001488bcbe81f8ac2ff",
            })
        if catalog_lineage:
            signatures.update({
                0x1407478f1:"418b4540d1e883e8014c63f00f88ff00000048895c24784889b424800000004889bc24880000004c896424404f8d247649c1e4",
                0x140747930:"498b7d384903fc488b07448b5804418bcbe86aece1ff488bd84181fbdd070000750e488bd7498bcfe8b3a4e0ffffc590",
                0x1407479a8:"8b463485c0742b33db8bf8488b56384803d3488b02817804dd070000750a498bcfe842a4e0ffffc54883c3084883ef0175d9",
                0x140747abb:"498bcfe8ddfdffff85c0740583f801761e818b7006000000020000488d8c2488000000e85d20e3ff32c0e9d3030000488d942488000000488bcbe86655150049",
                0x14089d102:"488bd5488d8ec8050000488b5c2430488b6c2438488b7424404883c4205fe9eb4ccbffcc",
            })
        def verify_mapped():
            for va, hexbytes in signatures.items():
                expected = bytes.fromhex(hexbytes)
                require(read(base + va - BASE, len(expected)) == expected, "foreign mapped native code")
        verify_mapped()
        result = qualify(read, base, database_only, owner_limit, bucket_start, database_registry, active_state, owner_id, catalog_lineage, bucket_count, archetype_registry)
        verify_mapped()
        result.update({"executableSha256": EXE_SHA, "indexSha256": INDEX_SHA, "moduleBase": base, "pid": pid, "processStartTimeFileTime": start_time})
        require(file_sha(exe) == EXE_SHA and file_sha(root / "BigFile_PC.idx") == INDEX_SHA,
                "disk sources changed during capture")
        return result
    finally:
        close(handle)

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--game-root", type=Path, required=True)
    parser.add_argument("--approved-quiet-session", action="store_true", required=True)
    parser.add_argument("--database-only", action="store_true")
    parser.add_argument("--owner-limit", type=int, choices=range(1,65))
    parser.add_argument("--bucket-start", type=int, default=0)
    parser.add_argument("--bucket-count", type=int, choices=range(1,MAX_BUCKETS+1), help="Complete disjoint CHARACTER bucket range, without owner truncation.")
    parser.add_argument("--database-registry", action="store_true")
    parser.add_argument("--active-state", action="store_true")
    parser.add_argument("--archetype-registry", action="store_true", help="Read exact native4640 primary declared assignments, not active CHARACTER ownership.")
    parser.add_argument("--owner-id", type=int)
    parser.add_argument("--catalog-lineage", action="store_true")
    args = parser.parse_args()
    try:
        require(args.pid > 0, "invalid PID")
        print(json.dumps(live(args.pid, args.game_root, args.database_only, args.owner_limit, args.bucket_start, args.database_registry, args.active_state, args.owner_id, args.catalog_lineage, args.bucket_count, args.archetype_registry), indent=2))
    except (Unqualified, OSError) as e:
        parser.exit(1, f"Unqualified: {e}\n")
