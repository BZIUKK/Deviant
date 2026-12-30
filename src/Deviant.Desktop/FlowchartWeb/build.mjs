import { build } from 'esbuild';
import { readFile,writeFile,mkdir,readdir } from 'node:fs/promises';
import { resolve,dirname,join,relative } from 'node:path';
const here=process.cwd();
const output=resolve(here,'obj/web');
await mkdir(output,{recursive:true});
const result=await build({
  absWorkingDir:here, entryPoints:{flowchart:'src/main.jsx'}, bundle:true, minify:true,
  legalComments:'external', target:'chrome120', format:'esm', define:{'process.env.NODE_ENV':'"production"'},
  outdir:output, metafile:true, sourcemap:false, charset:'utf8'
});
await writeFile(join(output,'index.html'),await readFile(join(here,'src/index.html')));
const packages=new Map();
for(const input of Object.keys(result.metafile.inputs)) {
  const normalized=input.replaceAll('\\','/'); const segments=normalized.split('/'); const index=segments.lastIndexOf('node_modules');
  if(index<0)continue;
  const count=segments[index+1].startsWith('@')?2:1;
  const location=resolve(here,...segments.slice(0,index+1+count));
  if(packages.has(location))continue;
  const manifest=JSON.parse(await readFile(join(location,'package.json'),'utf8'));
  const licenses=(await readdir(location)).filter(x=>/^(license|licence|copying)(\.|$)/i.test(x));
    // This exact compiler runtime tarball explicitly names Meta's React root MIT license
  // but omits the text. Use the license shipped by its same-repository React dependency.
  if(!licenses.length && manifest.name==='react-compiler-runtime' && manifest.version==='1.0.0' &&
    manifest.license==='MIT' && manifest.repository?.url==='git+https://github.com/facebook/react.git') {
    const reactLicense=await readFile(resolve(here,'node_modules/react/LICENSE'),'utf8');
    if(!reactLicense.includes('Copyright (c) Meta Platforms, Inc. and affiliates.'))throw new Error('Unexpected upstream React license');
    packages.set(location,{manifest,licenses:[],upstreamLicense:reactLicense});continue;
  }
  if(!licenses.length)throw new Error('Missing license text: '+manifest.name);
  packages.set(location,{manifest,licenses});
}
const notice=['Deviant Flowchart web renderer – bundled dependency notices','Source: pinned production dependencies in pnpm-lock.yaml.',''];
for(const [location,{manifest,licenses,upstreamLicense}] of [...packages].sort((a,b)=>a[1].manifest.name.localeCompare(b[1].manifest.name))){
  notice.push(manifest.name+' '+manifest.version+' ('+manifest.license+')');
  for(const item of licenses)notice.push(await readFile(join(location,item),'utf8'));
  if(upstreamLicense)notice.push('React upstream root MIT license (same repository, supplied by installed React package):',upstreamLicense);
  notice.push('---');
}
await writeFile(join(output,'THIRD-PARTY-NOTICES.txt'),notice.join('\n'));
console.log('Embedded production web payload built, '+packages.size+' dependency licenses recorded.');
