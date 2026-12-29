"""Emit reviewable source-only pinned table from a trusted local harvest and its archive qualification.
Does not publish, modify the repository or claim the archive alone proves runtime usage.
"""
import argparse, hashlib, json, re, sys
from pathlib import Path

EXE='ecf52321921387e683904e089082d76b973326fc093af14e524056715519c1cf'
INDEX='e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4'
MAX_BYTES=16*1024*1024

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

def emit(manifest, manifest_hash, qualified, qualification_hash):
    require(manifest['executableSha256']==qualified['executableSha256']==EXE and manifest['indexSha256']==INDEX and
            qualified['sourceRevision']['IndexContentId']==INDEX and sha(qualified['manifestSha256'])==sha(manifest_hash), 'foreign or mismatched runtime/qualification provenance')
    require(qualified['schema']=='deviant.runtime-archive-qualification/v1' and qualified['archiveOnly'] is True and
            qualified['actualClipPlaybackVerified'] is False and manifest['archiveLineageVerified'] is False and manifest['playbackVerified'] is False,'invalid proof claims')
    require(manifest['qualification']=='same-owner runtime source lineages only; independently verify exact archived records and optional names','invalid manifest qualification')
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
    require(links,'no jointly qualified source tuples')
    def values(row): return ','.join(string(v) if isinstance(v,str) else str(v) for v in row)
    lines=['// Generated from a bounded same-process runtime manifest and independently qualified archive source receipt.',
           f'// Runtime manifest SHA-256: {sha(manifest_hash)}',f'// Archive qualification SHA-256: {sha(qualification_hash)}',
           f'// Physical source stamp: {sha(qualified["sourceRevision"]["PhysicalSourceStamp"])}',
           '// Reviewed source data only; never auto-import user-supplied runtime claims.', 'namespace Deviant.Browser;', 'public static partial class GameplayAssignmentEvidence','{']
    for typ,method,rows in [('Model','BulkModels',models.values()),('Database','BulkDatabases',dbs.values()),('HeadContext','BulkHeadContexts',heads.values())]:
        lines.append(f'    private static {typ}[] {method}()=>[')
        lines.extend('        new('+values(row)+'),' for row in sorted(rows));lines.append('    ];')
    lines.append('    private static (uint CatalogId,uint DatabaseId)[] BulkObserved()=>[');lines.extend('        ('+values(row)+'),' for row in sorted(links));lines.extend(['    ];','}'])
    return '\n'.join(lines)+'\n'

if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('manifest',type=Path);p.add_argument('qualification',type=Path);p.add_argument('output',type=Path);a=p.parse_args()
    try:
        m,mh=read(a.manifest);q,qh=read(a.qualification);data=emit(m,mh,q,qh)
        with a.output.open('x',encoding='utf-8') as stream:stream.write(data)
    except (ValueError,KeyError,TypeError,OSError) as error:p.exit(1,f'Unqualified: {error}\n')
