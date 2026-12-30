// Native guide record projection to 2D; card endpoints have illustrative dimensions.
const limit=1e7;
const number=x=>typeof x==='string'&&x.trim()!==''&&Number.isFinite(Number(x))&&Math.abs(Number(x))<=limit?Number(x):null;
export function normalizeSide(side){return side==='up'?'top':side==='down'?'bottom':['top','right','bottom','left'].includes(side)?side:null}
export function parseGuide(value) {
 if(value==null||value==='')return [];
 if(typeof value!=='string'||value.length>4096)return null;
 const pieces=value.split('|'); while(pieces.length&&pieces[0]==='')pieces.shift();while(pieces.length&&pieces[pieces.length-1]==='')pieces.pop();if(pieces.length>128||pieces.some(x=>x===''))return null;
 const guides=[];
 for(const piece of pieces){
  const m=/^([-+]?(?:\d+(?:\.\d*)?|\.\d+))([xyz])(p|%)$/.exec(piece.trim());
  if(!m)return null;const amount=number(m[1]);if(amount===null)return null;
  guides.push({amount,axis:m[2],percent:m[3]==='%'});
 }
 return guides;
}
export function parseOffset(value){return value==null||value===''?0:number(value)}
const vertical=s=>s==='top'||s==='bottom';
export function projectedGuidePath(input) {
 const {sourceX,sourceY,targetX,targetY,sourceSide,targetSide,guides,originOffset,targetOffset}=input;
 if(!sourceSide||!targetSide||guides===null||originOffset===null||targetOffset===null)return null;
 const offset=(x,y,side,amount,w,h)=>{
  // Native direction; clamp to illustrative card extent when native glyph size is unknown.
  const max=Math.max(0,(vertical(side)?w:h)/2-2);
  const n=Math.max(-max,Math.min(max,amount));
  return vertical(side)?{x:x+n,y}:{x,y:y+n};
 };
 const start=offset(sourceX,sourceY,sourceSide,originOffset,input.sourceWidth,input.sourceHeight);
 const end=offset(targetX,targetY,targetSide,targetOffset,input.targetWidth,input.targetHeight);
 if(![start.x,start.y,end.x,end.y].every(Number.isFinite))return null;
 const points=[start];let cursor={...start};
 const add=(x,y)=>{
  if(![x,y].every(v=>Number.isFinite(v)&&Math.abs(v)<=limit))throw new Error('Guide out of bounds');
  if(Math.abs(x-cursor.x)>.01||Math.abs(y-cursor.y)>.01){cursor={x,y};points.push(cursor);}
 };
 try{
  for(const g of guides){
   if(g.axis==='z')continue; // Native depth is retained in source metadata, not projected to XY.
   const span=g.axis==='x'?end.x-start.x:end.y-start.y;
   const d=g.percent?span*g.amount/100:g.amount;
   add(cursor.x+(g.axis==='x'?d:0),cursor.y+(g.axis==='y'?d:0));
  }
  if(Math.abs(cursor.x-end.x)>.01||Math.abs(cursor.y-end.y)>.01){
   // Only the tail after the last native guide is derived. A vertical port
   // facing away from that guide needs an approach from outside the card.
   const outward=targetSide==='bottom'?1:-1;
   if(vertical(targetSide)&&(cursor.y-end.y)*outward<0){
    const clearance=40,half=input.targetWidth/2;
    if(Math.abs(cursor.x-targetX)<half+clearance){
     // Step off the last horizontal guide before turning, so we don't
     // retrace it. Prefer the source side when aligned with the target.
     const side=Math.sign(cursor.x-targetX)||Math.sign(start.x-targetX)||1;
     const gap=(end.y-cursor.y)*outward-input.targetHeight;
     if(gap>0)add(cursor.x,cursor.y+outward*Math.min(clearance,gap/2));
     add(targetX+side*(half+clearance),cursor.y);
    }
    add(cursor.x,end.y+outward*clearance);
    add(end.x,cursor.y);
   }else if(guides.length||vertical(sourceSide)){
    if(!vertical(targetSide)) add(cursor.x,end.y);
    else {const y=cursor.y+(end.y-cursor.y)*.4;add(cursor.x,y);add(end.x,y);}
   }else{
    if(vertical(targetSide)) add(end.x,cursor.y);
    else {const x=cursor.x+(end.x-cursor.x)*.4;add(x,cursor.y);add(x,end.y);}
   }
   add(end.x,end.y);
  }
  return points.map((p,i)=>(i?'L':'M')+p.x.toFixed(2)+','+p.y.toFixed(2)).join(' ');
 }catch{return null}
}
export function initialViewport(nodes,edges,width,height,zoom=.9) {
 const cards=nodes.filter(n=>n.data.variant!=='group').sort((a,b)=>a.position.x-b.position.x||a.position.y-b.position.y);
 if(!cards.length)return {x:0,y:0,zoom};
 const w=Math.max(320,width||740)/zoom,h=Math.max(240,height||600)/zoom;
 const center=n=>({x:n.position.x+n.width/2,y:n.position.y+n.height/2});
 const score=(n,bias)=>{
  const c=center(n);
  // Story flow has long native horizontal gaps. Try both a centered event and
  // an event at the left margin, retaining native coordinates in either case.
  if(bias)c.x=n.position.x+w/2-45/zoom;
  const visible=cards.filter(o=>o.position.x>=c.x-w/2+8/zoom&&o.position.x+o.width<=c.x+w/2-8/zoom&&o.position.y>=c.y-h/2+8/zoom&&o.position.y+o.height<=c.y+h/2-8/zoom);
  const ids=new Set(visible.map(o=>o.id));
  return {c,count:visible.length,connected:edges.some(e=>ids.has(e.source)&&ids.has(e.target))};
 };
 let first=null,fallback=null;
 for(const card of cards.slice(0,128)){
   const candidates=[score(card,false),score(card,true)].sort((a,b)=>b.count-a.count);
   for(const candidate of candidates){if(candidate.connected&&candidate.count>=3){first=candidate;break;}if(!fallback&&candidate.connected&&candidate.count>=2)fallback=candidate;}
   if(first)break;
 }
 const c=(first??fallback)?.c??center(cards[0]);
 return {x:(width||740)/2-c.x*zoom,y:(height||600)/2-c.y*zoom,zoom};
}
