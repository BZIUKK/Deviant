/* Compact arrangement is a derived browsing projection, never archive geometry.
   Directed story edges alone determine rank; authored centers break ordering ties.
   SCCs occupy one column so even cyclic input has a deterministic finite layout. */
const cmp=(a,b)=>a.position.x-b.position.x||a.position.y-b.position.y||(a.id<b.id?-1:a.id>b.id?1:0);
const median=values=>{const s=values.slice().sort((a,b)=>a-b);return s.length?s[Math.floor((s.length-1)/2)]:null};
export function compactGraph(graph){
 const ordered=graph.nodes.slice().sort(cmp), byId=new Map(ordered.map(n=>[n.id,n]));
 const order=new Map(ordered.map((n,i)=>[n.id,i]));
 const out=new Map(ordered.map(n=>[n.id,[]])), incoming=new Map(ordered.map(n=>[n.id,[]]));
 for(const e of graph.edges){out.get(e.source).push(e.target);incoming.get(e.target).push(e.source);}
 for(const links of [...out.values(),...incoming.values()])links.sort((a,b)=>order.get(a)-order.get(b));
 // Iterative finishing order + transpose traversal, bounded by input size.
 const seen=new Set(),finish=[];
 for(const n of ordered){
  if(seen.has(n.id))continue;
  seen.add(n.id);const stack=[[n.id,0]];
  while(stack.length){const top=stack[stack.length-1],links=out.get(top[0]);
   if(top[1]<links.length){const id=links[top[1]++];if(!seen.has(id)){seen.add(id);stack.push([id,0]);}}
   else{finish.push(top[0]);stack.pop();}
  }
 }
 const compOf=new Map(),components=[];
 for(const id of finish.reverse()){
  if(compOf.has(id))continue;
  const c=components.length,members=[],stack=[id];compOf.set(id,c);
  while(stack.length){const a=stack.pop();members.push(a);for(const b of incoming.get(a))if(!compOf.has(b)){compOf.set(b,c);stack.push(b);}}
  components.push(members.sort((a,b)=>order.get(a)-order.get(b)));
 }
 const arcs=components.map(()=>new Set()),degree=components.map(()=>0),ranks=components.map(()=>0);
 for(const e of graph.edges){const a=compOf.get(e.source),b=compOf.get(e.target);if(a!==b&&!arcs[a].has(b)){arcs[a].add(b);degree[b]++;}}
 const queue=[];degree.forEach((d,i)=>{if(!d)queue.push(i);});
 for(let i=0;i<queue.length;i++){const a=queue[i];for(const b of arcs[a]){ranks[b]=Math.max(ranks[b],ranks[a]+1);if(--degree[b]===0)queue.push(b);}}
 const rankOf=new Map(ordered.map(n=>[n.id,ranks[compOf.get(n.id)]]));
 // An isolated authored grouping object has no story edge. Place near its real
 // members instead of fabricating one; membership remains source metadata.
 const membersByGroup=new Map();
 for(const n of ordered){
  const p=n.data.parentId;
  if(p&&byId.get(p)?.data.variant==='group'){
   if(!membersByGroup.has(p))membersByGroup.set(p,[]);
   membersByGroup.get(p).push(n.id);
  }
 }
 for(const n of ordered)if(n.data.variant==='group'&&!out.get(n.id).length&&!incoming.get(n.id).length){
  const r=median((membersByGroup.get(n.id)??[]).map(i=>rankOf.get(i)));if(r!==null)rankOf.set(n.id,r);
 }
 const cols=new Map();for(const n of ordered){const rank=rankOf.get(n.id);if(!cols.has(rank))cols.set(rank,[]);cols.get(rank).push(n);}
 const laid=new Map(),columnWidth=220,gap=75,rowGap=38;
 // Stable authored vertical order within each rank. Center each column around
 // its visual midpoint; fixed display extents ensure zero card intersection.
 for(const [rank,list] of cols){
  list.sort((a,b)=>a.position.y-b.position.y||cmp(a,b));
  const sizes=list.map(n=>n.data.variant==='checkpoint'?{width:220,height:128}:n.data.variant==='group'?{width:192,height:62}:{width:192,height:62});
  const total=sizes.reduce((s,n)=>s+n.height,0)+rowGap*(sizes.length-1);
  let y=-total/2;
  for(let i=0;i<list.length;i++){
   const n=list[i],s=sizes[i],group=n.data.variant==='group';
   laid.set(n.id,{...n,...s,zIndex:1,position:{x:rank*(columnWidth+gap)+(columnWidth-s.width)/2,y},data:{...n.data,compact:true,compactGroup:group,memberCount:group?(membersByGroup.get(n.id)??[]).length:0}});
   y+=s.height+rowGap;
  }
 }
 const nodes=graph.nodes.map(n=>laid.get(n.id));
 const edges=graph.edges.map(e=>{
  const a=laid.get(e.source),b=laid.get(e.target),ar=rankOf.get(e.source),br=rankOf.get(e.target);
  let sourceSide='right',targetSide='left';
  if(ar===br){if(a.id===b.id){sourceSide='right';targetSide='bottom';}else if(a.position.y<b.position.y){sourceSide='bottom';targetSide='top';}else{sourceSide='top';targetSide='bottom';}}
  else if(ar>br){sourceSide='left';targetSide='right';}
  return {...e,sourceHandle:'out-'+sourceSide,targetHandle:'in-'+targetSide,data:{...e.data,compact:true,sourceSide,targetSide}};
 });
 return {...graph,nodes,edges};
}
