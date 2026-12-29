"""Emit exact scoped native action-start source evidence, never raw addresses or an actor model claim."""
import hashlib,json,re,sys
from pathlib import Path
PIN="c50d1a256bf471923841505a0be4978cbf97f824fa44eb7e0f759bf962d8b866"
INDEX="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4"
DEP="c47f0fde7bd550ac88fca73ce67c97500460b788af5add98d18e756892ffee9e"
EXE="ecf52321921387e683904e089082d76b973326fc093af14e524056715519c1cf"

def require(ok,why):
    if not ok:raise ValueError(why)

def uint(v,hi=0xffffffff):
    require(type(v) is int and 0<=v<=hi,"invalid numeric source identity");return v

def ident(o):
    require(o["IndexContentId"]==INDEX and o["MemberPath"] is None,"foreign archive identity")
    return uint(o["Ordinal"],2**63-1)

def emit(raw):
    require(len(raw)<1024*1024 and hashlib.sha256(raw).hexdigest()==PIN,"unrecognized pinned observation receipt")
    j=json.loads(raw)
    require(j["schema"]=="deviant.cinematic-bulk-observation.v1" and j["sourceRevision"]==dict(exeSha256=EXE,indexSha256=INDEX,dependencySha256=DEP),"foreign source revision")
    require(len(j["rows"])==18 and j["counts"]["verifiedLiveSourceRigLineages"]==0,"foreign observation count or source rig claim")
    rows=[];observations=set()
    for r in j["rows"]:
        o=uint(r["observationOrdinal"]);require(o not in observations,"duplicate observation");observations.add(o)
        require(r["liveSourceRigLineage"]=="unknown" and r["observedPhase"]=="native action initialization; per-frame and rendered deformation unproven","invalid observation proof claim")
        live=r["observedActionStart"];clip=live["clip"];require(clip["type"]==2033,"wrong clip type")
        keys=live["keys"];require(len(keys)==3 and all(re.fullmatch(r"[0-9a-fA-F]{16}",k) for k in keys),"invalid full alias triple")
        cs=r["sourceActions"];require(0<len(cs)<=64,"invalid candidate count")
        unique=r["sourceActionStatus"]=="one exact action in dependency candidate scope"
        require(unique==(len(cs)==1) and (unique or r["sourceActionStatus"]=="ambiguous repeated action extents"),"inconsistent extent status")
        require(r["sourceScriptStatus"]=="one source script in dependency candidate scope","source script ambiguity")
        for a in cs:
            require(a["sourceClipQualified"] is True and a["scriptNativeType"]==4288,"unqualified action source")
            start,end=uint(a["actionStart"],8*1024*1024),uint(a["actionEnd"],8*1024*1024)
            require(end>start and re.fullmatch(r"[0-9a-f]{64}",a["actionSha256"]),"invalid source action extent/hash")
            rows.append((o,len(cs),ident(a["script"]),start,end,a["actionSha256"],ident(r["sourceClip"]),uint(clip["id"]),*keys))
    lines=["// Source-only exact scoped native action-start receipt, no runtime addresses or actor model identity.",
           "// Receipt SHA-256: "+PIN,"namespace Deviant.Browser;","public static partial class MovieCinematicObservedEvidence","{",
           "    private static PinnedStart[] Pinned()=>["]
    for o,n,s,a,b,h,c,ci,k1,k2,k3 in sorted(rows):
        lines.append(f'        new({o},{n},{s},{a},{b},"{h}",{c},{ci},0x{k1}UL,0x{k2}UL,0x{k3}UL),')
    lines.extend(["    ];","}"])
    return "\n".join(lines)+"\n"

if __name__=="__main__":
    if len(sys.argv)!=3:raise SystemExit("usage: emit_observed_cinematic.py <pinned receipt> <source output>")
    result=emit(Path(sys.argv[1]).read_bytes())
    with Path(sys.argv[2]).open("x",encoding="utf-8") as f:f.write(result)
