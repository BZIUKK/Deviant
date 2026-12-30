import test from 'node:test'; import assert from 'node:assert/strict';
import {parseHostMessage,outbound} from '../src/contract.mjs';
const graph={version:1,type:'graph',session:'fixture',nodes:[{id:'A',x:2,y:4,label:'Event',localized:true},{id:'B',x:10,y:20,imageExpected:true,image:'https://external.invalid/image'}],edges:[{id:'edge',source:'A',target:'B',sourceSide:'right',targetSide:'left'}]};
test('accept authored positions and exact anchor, omit untrusted image and unknown fields',()=>{
 const parsed=parseHostMessage({...graph,sourceXml:'MUST NOT PASS'});
 assert.equal(parsed.nodes[0].position.x,2); assert.equal(parsed.nodes[1].data.image,null);
 assert.equal(parsed.edges[0].sourceHandle,'out-right');assert.equal(parsed.sourceXml,undefined);
});
test('reject duplicate ids, broken endpoints, nonfinite required position',()=>{
 assert.equal(parseHostMessage({...graph,nodes:[graph.nodes[0],graph.nodes[0]]}),null);
 assert.equal(parseHostMessage({...graph,edges:[{...graph.edges[0],target:'C'}]}),null);
 assert.equal(parseHostMessage({...graph,nodes:[{...graph.nodes[0],x:Infinity},graph.nodes[1]]}),null);
});
test('unsupported optional anchor receives unresolved state, local exact thumb accepted',()=>{
 const m=parseHostMessage({...graph,nodes:[{...graph.nodes[0],image:'https://deviant-flowchart.invalid/thumb/'+'a'.repeat(64)},graph.nodes[1]],edges:[{...graph.edges[0],targetSide:'unexpected'}]});
 assert.ok(m.nodes[0].data.image);assert.equal(m.edges[0].data.anchorResolved,false);
});
test('appearance and outbound bridge are allowlisted and read-only',()=>{
 assert.deepEqual(parseHostMessage({version:1,type:'appearance',theme:'light',reducedMotion:true,palette:{accent:'#ff0000',surface:'url(https://evil.invalid)'}}).palette,{accent:'#ff0000'});
 assert.equal(outbound('write','fixture','A'),null);
 assert.equal(outbound('hover','fixture','A',{x:0,y:0,width:-1,height:0}),null);
 assert.deepEqual(outbound('selection','fixture','A'),{version:1,type:'selection',session:'fixture',id:'A'});
});
