import React, { memo, useCallback, useEffect, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { ReactFlow, Controls, Handle, Position, MarkerType } from '@xyflow/react';
import '@xyflow/react/dist/style.css';
import './flowchart.css';
import { emptyGraph, outbound, parseHostMessage, sides } from './contract.mjs';

const position = { top:Position.Top,right:Position.Right,bottom:Position.Bottom,left:Position.Left };
const palette = {light:{},dark:{},contrast:{}};
const post = m => { if (m) window.chrome?.webview?.postMessage(m); };

function Thumb({data}) {
  const [failed, setFailed] = useState(false);
  useEffect(()=>setFailed(false),[data.image]);
  if (data.image && !failed) return <img className="node-image" alt="" src={data.image} draggable={false} onError={()=>setFailed(true)}/>;
  if (!data.imageExpected && !data.image) return null;
  return <div className="node-image missing" aria-label="Image unavailable"><span>◇</span> Image unavailable</div>;
}
const StoryNode = memo(function StoryNode({id,data,selected}) {
  return <article className={'story-card '+data.variant+(data.authoredWidth?' authored-width':'')+(data.authoredHeight?' authored-height':'')+(selected?' selected':'')} data-story-id={id} role="button" tabIndex={0} aria-label={data.kind+': '+data.label} aria-pressed={selected} onClick={()=>data.select(id)} onMouseEnter={()=>data.hover(id)} onMouseLeave={()=>data.hover(null)} onFocus={()=>data.hover(id)} onBlur={()=>data.hover(null)} onKeyDown={e=>{if(e.key==='Enter'||e.key===' '){e.preventDefault();e.stopPropagation();data.select(id)}else if(e.key==='Escape'){e.stopPropagation();data.select(null)}}}>
    {sides.flatMap(side=>[
      <Handle key={'in-'+side} id={'in-'+side} type="target" position={position[side]} isConnectable={false}/>,
      <Handle key={'out-'+side} id={'out-'+side} type="source" position={position[side]} isConnectable={false}/>
    ])}
    <Thumb data={data}/>
    <div className="card-label"><span className="node-kind"><i aria-hidden="true">◇</i>{data.kind}</span><strong>{data.label}</strong>
      {!data.localized && <span className="unresolved">Translation unavailable</span>}</div>
  </article>;
});
const nodeTypes = {story:StoryNode};

function App() {
  const [graph,setGraph] = useState(emptyGraph), [selection,select] = useState(null);
  const [appearance,setAppearance] = useState({theme:'dark',reducedMotion:false,palette:{}});
  const hovered = useRef(null), selected = useRef(null), frame = useRef(0), root = useRef(null), current = useRef(graph);
  useEffect(()=>{current.current=graph;},[graph]);
  const bounds = useCallback(id=>{
    if (!id || !root.current) return null;
    // Do not make a selector from an authored ID.
    const element=Array.from(root.current.querySelectorAll('[data-story-id]')).find(e=>e.dataset.storyId===id);
    if (!element) return null;
    const r=element.getBoundingClientRect();
    return {x:r.x,y:r.y,width:r.width,height:r.height};
  },[]);
  const scheduleBounds = useCallback(()=>{
    if(frame.current)return;
    frame.current=requestAnimationFrame(()=>{
      frame.current=0;
      const session=current.current.session;
      for(const [type,id] of [['hover',hovered.current],['selectedBounds',selected.current]]) {
        const r=bounds(id);
        post(outbound(type,session,r?id:null,r));
      }
    });
  },[bounds]);
  const choose=useCallback(id=>{
    if(selected.current===id)return;
    selected.current=id;select(id);post(outbound('selection',current.current.session,id));scheduleBounds();
  },[scheduleBounds]);
  useEffect(()=>{
    const receive=event=>{
      const m=parseHostMessage(event.data);
      if(!m)return;
      if(m.type==='graph'){
        // Retire old selection independently of any asynchronous browser event.
        current.current=m; hovered.current=null; selected.current=m.selectedId; select(m.selectedId); setGraph(m);
      }else if(m.type==='appearance')setAppearance(m);
    };
    window.chrome?.webview?.addEventListener('message',receive);
    post(outbound('ready'));
    const resize=new ResizeObserver(scheduleBounds);
    resize.observe(root.current);
    return ()=>{window.chrome?.webview?.removeEventListener('message',receive); resize.disconnect();cancelAnimationFrame(frame.current);};
  },[scheduleBounds]);
  const hover=useCallback(id=>{hovered.current=id;scheduleBounds();},[scheduleBounds]);
  const style={};
  for(const [key,value] of Object.entries({...palette[appearance.theme],...appearance.palette}))style['--host-'+key]=value;
  return <section ref={root} className={'flowchart '+appearance.theme} data-reduced={appearance.reducedMotion} style={style}>
    {graph.session===null ? <div className="empty">Select a chapter to browse its flowchart.</div> : <ReactFlow
      key={graph.session} colorMode={appearance.theme==='light'?'light':'dark'} nodes={graph.nodes.map(n=>({...n,data:{...n.data,select:choose,hover},selected:n.id===selection}))}
      edges={graph.edges.map(e=>({...e,markerEnd:{type:MarkerType.ArrowClosed},className:e.data.anchorResolved?'authored-edge':'unresolved-edge'}))}
      nodeTypes={nodeTypes} nodesDraggable={false} nodesConnectable={false} nodesFocusable={false}
      edgesFocusable={false} edgesReconnectable={false} elementsSelectable selectionOnDrag={false}
      deleteKeyCode={null} multiSelectionKeyCode={null} fitView fitViewOptions={{padding:0.14,maxZoom:1}}
      minZoom={0.12} maxZoom={2} onMove={scheduleBounds} onMoveEnd={scheduleBounds}
      onNodeClick={(_,n)=>choose(n.id)} onNodeMouseEnter={(_,n)=>{hovered.current=n.id;scheduleBounds();}}
      onNodeMouseLeave={()=>{hovered.current=null;scheduleBounds();}} onPaneClick={()=>choose(null)}
      onNodesChange={changes=>{const next=changes.find(c=>c.type==='select'&&c.selected);if(next)choose(next.id);}}
      onInit={scheduleBounds} proOptions={{hideAttribution:false}}>
      <Controls showInteractive={false} position="bottom-left"/>
    </ReactFlow>}
  </section>;
}
createRoot(document.getElementById('root')).render(<App/>);
