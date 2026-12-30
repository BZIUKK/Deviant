param()
$ErrorActionPreference='Stop'
$project=Join-Path (Split-Path $PSScriptRoot) 'src/Deviant.Desktop/FlowchartWeb'
Push-Location $project
try {
    $node=(Get-Command node -ErrorAction Stop).Source
    if((& $node --version).Trim() -ne 'v24.24.0'){throw 'Flowchart build requires pinned Node v24.24.0.'}
    $pnpm=Get-Command pnpm -ErrorAction SilentlyContinue
    if($pnpm){$program=$pnpm.Source;$prefix=@()}
    else {
        $candidate=Join-Path (Split-Path (Split-Path $node)) 'node_modules/pnpm/bin/pnpm.cjs'
        if(!(Test-Path -LiteralPath $candidate -PathType Leaf)){throw 'Install pnpm 11.25.0 for source builds.'}
        $program=$node;$prefix=@($candidate)
    }
    if((& $program @prefix --version).Trim() -ne '11.25.0'){throw 'Flowchart build requires pinned pnpm 11.25.0.'}
    & $program @prefix install --frozen-lockfile --ignore-scripts --node-linker=hoisted --registry=https://registry.npmjs.org --store-dir obj/pnpm-store --prefer-offline
    if($LASTEXITCODE){throw 'Flowchart dependency restore failed.'}
    & $node --test test/contract.test.mjs
    if($LASTEXITCODE){throw 'Flowchart contract checks failed.'}
    & $node build.mjs
    if($LASTEXITCODE){throw 'Flowchart production bundle build failed.'}
}
finally {Pop-Location}
