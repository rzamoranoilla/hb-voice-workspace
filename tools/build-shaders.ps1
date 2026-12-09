# Rebuilds Assets\slides-template\paper-shaders.js: the vanilla @paper-design/shaders library
# (https://github.com/paper-design/shaders) bundled into one browser file that defines window.PaperShaders.
# Needs Node.js. Run from anywhere:  powershell -File tools\build-shaders.ps1 [-Version 0.0.84]
param([string]$Version = 'latest')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$work = Join-Path $env:TEMP ('hb-shaders-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
Push-Location $work
try {
    npm init -y | Out-Null
    npm install --silent "@paper-design/shaders@$Version" esbuild
    'export * from "@paper-design/shaders";' | Set-Content entry.js -Encoding ascii
    npx esbuild entry.js --bundle --minify --format=iife --global-name=PaperShaders --target=es2019 `
        --legal-comments=inline --outfile=paper-shaders.js
    $package = Get-Content node_modules/@paper-design/shaders/package.json | ConvertFrom-Json
    $target = Join-Path $root 'Assets\slides-template'
    Copy-Item paper-shaders.js (Join-Path $target 'paper-shaders.js') -Force
    $notice = @(
        "paper-shaders.js is @paper-design/shaders $($package.version) (https://github.com/paper-design/shaders), bundled as one browser file.",
        "Rebuild it with tools/build-shaders.ps1. License and notice of the library follow.",
        "",
        (Get-Content node_modules/@paper-design/shaders/NOTICE -Raw),
        "",
        (Get-Content node_modules/@paper-design/shaders/LICENSE -Raw)
    ) -join "`n"
    Set-Content (Join-Path $target 'paper-shaders.LICENSE.txt') $notice -Encoding utf8
    Write-Host "paper-shaders.js updated to @paper-design/shaders $($package.version)"
}
finally {
    Pop-Location
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
