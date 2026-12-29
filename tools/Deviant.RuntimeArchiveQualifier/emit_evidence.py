"""Emit reviewable source-only pinned table from a trusted local harvest and its archive qualification.
Does not publish, modify the repository or claim the archive alone proves runtime usage.
"""
import argparse, hashlib, json, re, sys
from pathlib import Path

EXE='ecf52321921387e683904e089082d76b973326fc093af14e524056715519c1cf'
INDEX='e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4'
MAX_BYTES=16*1024*1024
MAX_TOTAL_BYTES=128*1024*1024
MAX_TUPLES=4096

def require(ok, message):
    if not ok: raise ValueError(message)
def read(path):
    require(path.is_file() and path.stat().st_size<=MAX_BYTES,'input missing or too large')
    raw=path.read_bytes();require(len(raw)<=MAX_BYTES,'input too large');return json.loads(raw),hashlib.sha256(raw).hexdigest()
def string(value): return json.dumps(value,ensure_ascii=True)
def sha(value):
    require(isinstance(value,str) and re.fullmatch(r'[0-9A-Fa-f]{64}',value),'invalid hash');return value.upper()
def number(value,lo=0,hi=0xffffffff):
    require(type(value) is int and lo<=value<=hi,'invalid bounded numeric identity');return value
def identity(obj,member=None):
    require(obj['IndexContentId']==INDEX and obj.get('MemberPath')==member,'foreign archive identity/member')
    return number(obj['Ordinal'],0,2**63-1)
def tuple_key(row):
    return tuple(row[k] for k in ('CatalogId','DatabaseId','GraphId','SourceSkeletonId','ContainerId','CatalogEntry','ContainerChild'))
def write_map(target,key,value):
    require(key not in target or target[key]==value,f'conflicting qualified source {key}')
    target[key]=value

def qualify_pair(manifest, manifest_hash, qualified, qualification_hash):
    require(manifest['executableSha256']==qualified['executableSha256']==EXE and manifest['indexSha256']==INDEX and
            qualified['sourceRevision']['IndexContentId']==INDEX and sha(qualified['manifestSha256'])==sha(manifest_hash), 'foreign or mismatched runtime/qualification provenance')
    require(qualified['schema']=='deviant.runtime-archive-qualification/v1' and qualified['archiveOnly'] is True and
            qualified['actualClipPlaybackVerified'] is False and manifest['archiveLineageVerified'] is False and manifest['playbackVerified'] is False,'invalid proof claims')
    require(manifest['qualification']=='same-owner runtime source lineages only; independently verify exact archived records and optional names','invalid manifest qualification')
    require(len(manifest["qualifiedRuntimeLineages"])<=MAX_TUPLES and len(qualified["results"])<=MAX_TUPLES,"scene tuple count outside bound")
    candidates={tuple_key({k[0].upper()+k[1:]:v for k,v in row.items()}) for row in manifest['qualifiedRuntimeLineages']}
    models,dbs,heads,links={},{},{},set()
    name_conflicts=set()
    for entry in qualified['results']:
        t=entry['Runtime'];key=tuple_key(t);require(key in candidates,'archive result missing exact independently observed runtime tuple')
        m,d=entry['Model'],entry['Database']
        if not m or not d or entry['Diagnostic'] is not None: continue
        require(tuple_key(m['Runtime'])==key,'archive model tuple mismatch')
        cat,db,g,rig,container,catalog_entry,child=key
        for value in (cat,db,g,rig,container):number(value)
        number(catalog_entry,0,1023);number(child,0,4095)
        co=identity(m['Catalog']);cto=identity(m['Container']);ro=identity(m['Rig'],f'dc-object/{child}/2013/{rig}');require(ro==cto,'foreign rig container')
        write_map(models,cat,(cat,co,container,cto,rig,child,sha(m['CatalogSha256']),sha(m['RigSha256'])))
        dbo=identity(d['Database']);go=identity(d['Graph']);write_map(dbs,db,(db,dbo,g,go,sha(d['DatabaseSha256']),sha(d['GraphSha256'])))
        links.add((cat,db))
        name=m.get('HeadContext')
        if name and cat not in name_conflicts:
            try:
                prefix=name['StoredPrefix'];require(re.fullmatch(r'_CHA_:[A-Za-z0-9_]+_HEAD_BS',prefix),'invalid stored head prefix')
                label=prefix[len('_CHA_:'):-len('_HEAD_BS')].split('_');display=' '.join([label[0].title()]+label[1:])
                mesh=name['Mesh'];path=mesh['MemberPath'];require(re.fullmatch(r'dc-object/\d+/2130/\d+',path),'invalid stored-name mesh member')
                require(identity(mesh,path)==cto and name['LeftLabel']==prefix+'.L_EyeLid_BS' and name['RightLabel']==prefix+'.R_EyeLid_BS','invalid stored name proof')
                le,rext=name['LeftExtent'],name['RightExtent'];require(identity(le['Container'])==cto and identity(rext['Container'])==cto,'foreign name extent')
                length=number(le['Length'],1,4096);require(length==rext['Length']==len(name['LeftLabel'].encode('utf-8'))==len(name['RightLabel'].encode('utf-8')),'invalid name extent length')
                write_map(heads,cat,(cat,prefix,display,path,sha(name['MeshSha256']),number(name['Group']),number(le['Offset'],0,2**63-1),number(rext['Offset'],0,2**63-1),length))
            except (ValueError,KeyError,TypeError) as error:
                heads.pop(cat,None);name_conflicts.add(cat);print(f'Catalog {cat}: optional name omitted: {error}',file=sys.stderr)
    return (models,dbs,heads,links,name_conflicts,sha(manifest_hash),sha(qualification_hash),sha(qualified['sourceRevision']['PhysicalSourceStamp']))


def emit_many(pairs):
    """Merge independently verified scene receipts, never joining dynamic process IDs across scenes."""
    require(1<=len(pairs)<=64,'scene receipt count outside bound')
    unique={}
    for pair in pairs:
        data=qualify_pair(*pair); key=data[5:7]
        require(key not in unique or unique[key]==data,'same receipt digest has conflicting qualified evidence')
        unique[key]=data
    models,dbs,heads,links={},{},{},set()
    bad_models,bad_dbs,bad_heads=set(),set(),set();sources={}
    def merge(target,bad,rows,kind):
        for key,value in rows.items():
            if key in bad:continue
            if key in target and target[key]!=value:
                target.pop(key);bad.add(key);print(f'{kind} {key}: conflicting independent source proofs, omitted',file=sys.stderr)
            else: target[key]=value
    for key,data in sorted(unique.items()):
        m,d,n,l,unresolved_names,mh,qh,stamp=data
        merge(models,bad_models,m,'Catalog');merge(dbs,bad_dbs,d,'Database')
        for cat in unresolved_names:heads.pop(cat,None);bad_heads.add(cat)
        merge(heads,bad_heads,n,'Optional name')
        links.update(l)
        for link in l:sources.setdefault(link,set()).add((mh,qh))
    links={l for l in links if l[0] in models and l[1] in dbs}
    require(links,'no jointly qualified source tuples remain after conflict isolation')
    used_models={c for c,d in links};used_dbs={d for c,d in links}
    models={k:v for k,v in models.items() if k in used_models};dbs={k:v for k,v in dbs.items() if k in used_dbs};heads={k:v for k,v in heads.items() if k in used_models}
    def values(row):return ','.join(string(v) if isinstance(v,str) else str(v) for v in row)
    if len(unique)==1:
        # Keep single-scene output byte-identical for prior source receipts.
        data=next(iter(unique.values()));mh,qh,stamp=data[5:8]
        lines=['// Generated from a bounded same-process runtime manifest and independently qualified archive source receipt.',
               f'// Runtime manifest SHA-256: {mh}',f'// Archive qualification SHA-256: {qh}',f'// Physical source stamp: {stamp}']
    else:
        lines=['// Generated from independently qualified same-process scene receipt pairs; no cross-process dynamic ID joins.']
        for data in sorted(unique.values(),key=lambda d:d[5:7]):
            mh,qh,stamp=data[5:8];lines.extend([f'// Runtime manifest SHA-256: {mh}',f'// Archive qualification SHA-256: {qh}',f'// Physical source stamp: {stamp}'])
    lines.extend(['// Reviewed source data only; never auto-import user-supplied runtime claims.', 'namespace Deviant.Browser;', 'public static partial class GameplayAssignmentEvidence','{'])
    for typ,method,rows in [('Model','BulkModels',models.values()),('Database','BulkDatabases',dbs.values()),('HeadContext','BulkHeadContexts',heads.values())]:
        lines.append(f'    private static {typ}[] {method}()=>[')
        lines.extend('        new('+values(row)+'),' for row in sorted(rows));lines.append('    ];')
    lines.append('    private static (uint CatalogId,uint DatabaseId)[] BulkObserved()=>[')
    for link in sorted(links):
        if len(unique)>1:
            for mh,qh in sorted(sources[link]):lines.append(f'        // Runtime {mh}, archive {qh}')
        lines.append('        ('+values(link)+'),')
    lines.extend(['    ];','}'])
    return '\n'.join(lines)+'\n'


def emit(manifest,manifest_hash,qualified,qualification_hash):
    return emit_many([(manifest,manifest_hash,qualified,qualification_hash)])

if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('manifest',type=Path);p.add_argument('qualification',type=Path);p.add_argument('output',type=Path);p.add_argument('--pair',nargs=2,action='append',type=Path,default=[],metavar=('MANIFEST','QUALIFICATION'));a=p.parse_args()
    try:
        require(len(a.pair)<64,"scene receipt count outside bound")
        pairs=[]
        for mp,qp in [(a.manifest,a.qualification),*a.pair]:
            m,mh=read(mp);q,qh=read(qp);pairs.append((m,mh,q,qh))
        data=emit_many(pairs)
        with a.output.open('x',encoding='utf-8') as stream:stream.write(data)
    except (ValueError,KeyError,TypeError,OSError) as error:p.exit(1,f'Unqualified: {error}\n')
