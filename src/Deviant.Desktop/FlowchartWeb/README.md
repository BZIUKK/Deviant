# Deviant Flowchart Web Prototype
This is a standalone read-only renderer for an embedded WebView2 host, not an app route yet.
It accepts a version-1 JSON projection (not raw archive XML) over a local host bridge.
Only positioned authored nodes belong on the canvas; unpositioned subchoices appear in the native
parent inspector, and multi-chart resources retain a native chart selector. Host must preserve
source properties; it may not invent coordinates, inferred links, lock state or image bindings.
A future edit protocol must be explicit and separate.

Build: Node 24, pnpm 11.25.0. Restore with pnpm install --frozen-lockfile (lifecycle
scripts disabled by project config), then node --test test/contract.test.mjs and node build.mjs.
The ignored obj/web directory contains embedded index.html, flowchart.js, flowchart.css and
dependency notices. All runtime resources are served from exact embedded local HTTPS origin routes.
No runtime network, CDN, local server, host objects, scripts or arbitrary file access are required.
The user-controlled archive is opened by the native host only; the browser receives a bounded
nonexecuting display projection. The native host owns selection, localization, image binding,
theme, battery/reduced-motion and shared native backdrop glow.

Synthetic independent UI check: build tools/Deviant.FlowchartUiChecks, then run its executable
with an absolute ignored project-owned WebView2 profile path. It opens an offscreen nonactivating
WPF window, links the native motion surface source, and reads no actual game data.
