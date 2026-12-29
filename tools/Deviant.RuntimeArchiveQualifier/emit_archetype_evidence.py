"""Source-only declared archetype evidence, deliberately separate from active-observed links."""
import argparse
from pathlib import Path
from emit_evidence import *

def emit_declared(manifest,mh,archive,qh):
    require(manifest.get('qualification')=='archetype-declared primary catalog/database lineages only; independently verify archived records'
            and archive.get('schema')=='deviant.archetype-archive-qualification/v1'
            and manifest.get('observedActiveCharacter') is False and archive.get('observedActiveCharacterVerified') is False
            and 'qualifiedRuntimeLineages' not in manifest,'foreign or active-observed archetype claim')
    declared=manifest['declaredCatalogGraphs'];discoveries=archive['declaredArchiveDiscoveries']
    require(len(declared)<=MAX_TUPLES and len(discoveries)<=MAX_TUPLES,'declaration cap exceeded')
    def declared_key(d):return tuple(number(d[k]) for k in ('catalogId','databaseId','graphId'))
    sources={}
    for d in declared:
        key=declared_key(d);ids=d['archetypeIds']
        require(isinstance(ids,list) and ids and len(ids)==len(set(ids)) and len(ids)<=MAX_TUPLES,'invalid archetype source IDs')
        for i in ids:number(i)
        write_map(sources,key,tuple(sorted(ids)))
    seen=set();candidates=[]
    for d in discoveries:
        row=d['Declaration'];key=tuple(number(row[k]) for k in ('CatalogId','DatabaseId','GraphId'))
        require(key in sources and key not in seen and tuple(sorted(row['ArchetypeIds']))==sources[key],'foreign or duplicate discovery declaration')
        seen.add(key)
        t=d['Candidate']
        if t is None:continue
        require(tuple_key(t)[:3]==key and d['Diagnostic'] is None,'candidate mismatches declared catalog/DB/graph')
        candidates.append({k[0].lower()+k[1:]:v for k,v in t.items()})
    require(seen==sources.keys(),'missing archive discovery receipt')
    # Reuse only the exact archived source validation, never the resulting observed classification.
    m=dict(manifest,qualification='same-owner runtime source lineages only; independently verify exact archived records and optional names',qualifiedRuntimeLineages=candidates)
    q=dict(archive,schema='deviant.runtime-archive-qualification/v1')
    models,dbs,heads,links,_,mh,qh,stamp=qualify_pair(m,mh,q,qh)
    require(links,'no independently qualified archetype tuples')
    def values(row):return ','.join(string(v) if isinstance(v,str) else str(v) for v in row)
    lines=['// Primary type4640 archetype declaration, not active CHARACTER or actual playback.',
           f'// Runtime declaration manifest SHA-256: {mh}',f'// Archive qualification SHA-256: {qh}',f'// Physical source stamp: {stamp}',
           'namespace Deviant.Browser;', 'public static partial class GameplayAssignmentEvidence','{']
    for typ,method,rows in [('Model','ArchetypeModels',models.values()),('Database','ArchetypeDatabases',dbs.values()),('HeadContext','ArchetypeHeadContexts',heads.values())]:
        lines.append(f'    private static {typ}[] {method}()=>[')
        lines.extend('        new('+values(row)+'),' for row in sorted(rows));lines.append('    ];')
    lines.append('    private static (uint CatalogId,uint DatabaseId)[] ArchetypeDeclared()=>[')
    for link in sorted(links):
        lines.append('        ('+values(link)+'),')
    lines.extend(['    ];','}'])
    return '\n'.join(lines)+'\n'

if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('manifest',type=Path);p.add_argument('qualification',type=Path);p.add_argument('output',type=Path)
    a=p.parse_args()
    try:
        m,mh=read(a.manifest);q,qh=read(a.qualification)
        with a.output.open('x',encoding='utf-8') as stream:stream.write(emit_declared(m,mh,q,qh))
    except (ValueError,KeyError,TypeError,OSError) as error:p.exit(1,f'Unqualified: {error}\n')
