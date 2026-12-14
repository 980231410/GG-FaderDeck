# Produces clean, separate input directories. Does not compile or run Setup.
[CmdletBinding()]
param(
    [ValidateSet('Both','Setup','Portable')][string]$Target = 'Both',
    [switch]$Offline,
    [ValidatePattern('^8\.0\.\d+$')][string]$PortableRuntime,
    [ref]$PublishedStage,
    [string]$OutputRoot = (Split-Path -Parent $PSScriptRoot)
)
$ErrorActionPreference = 'Stop'
$src = Split-Path -Parent $PSScriptRoot
$root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputRoot)
$project = 'src/FaderDeck.App/FaderDeck.App.csproj'
$stamp = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 6)
$stage = Join-Path $root "out/staging/$stamp"
Push-Location -LiteralPath $src
try {
    if (-not (Test-Path -LiteralPath $project -PathType Leaf)) { throw 'Missing application project.' }
    $sdk = & dotnet --version
    if ($LASTEXITCODE -ne 0) { throw 'Check source/global.json and install the matching .NET SDK.' }
    Write-Host "SDK $sdk"
    $common = @('publish', $project, '-c', 'Release', '-r', 'win-x64', '-m:1',
        '-p:UseAppHost=true', '-p:PublishTrimmed=false', '-p:EnableWindowsTargeting=true',
        '-p:DebugType=None', '-p:DebugSymbols=false', '-p:UseSharedCompilation=false',
        '-p:EnableCompressionInSingleFile=false', '-p:SatelliteResourceLanguages=en')
    if ($Offline) {
        # The source NuGet.Config has an empty feed list. SDK/runtime packs must be cached.
        $common += @('-p:EnableSingleFileAnalyzer=false','-p:NuGetAudit=false')
    } else {
        $common += '-p:RestoreSources=https://api.nuget.org/v3/index.json'
    }
    if ($Target -ne 'Portable') {
        $app = Join-Path $stage 'setup-app'
        & dotnet @common --self-contained false '-p:PublishSingleFile=false' -o $app
        if ($LASTEXITCODE -ne 0) { throw 'Framework-dependent publish failed.' }
        foreach ($name in @('FaderDeck.exe','FaderDeck.dll','FaderDeck.runtimeconfig.json','FaderDeck.deps.json')) {
            if (-not (Test-Path -LiteralPath (Join-Path $app $name) -PathType Leaf)) { throw "Missing $name" }
        }
        if (Test-Path -LiteralPath (Join-Path $app 'coreclr.dll')) { throw 'Unexpected bundled runtime.' }
        $cfg = Get-Content -Raw -LiteralPath (Join-Path $app 'FaderDeck.runtimeconfig.json') | ConvertFrom-Json
        $frameworks = @($cfg.runtimeOptions.frameworks) + @($cfg.runtimeOptions.framework)
        if (-not ($frameworks | Where-Object { $_.name -eq 'Microsoft.WindowsDesktop.App' -and $_.version -like '8.0.*' })) {
            throw 'Windows Desktop 8 framework dependency not found.'
        }
        Copy-Item -LiteralPath 'LICENSE','docs/notice.md' -Destination $app
        Write-Host "Inno Setup input: $app"
    }
    if ($Target -ne 'Setup') {
        $portable = Join-Path $stage 'portable'
        if ($PortableRuntime) { $common += "-p:RuntimeFrameworkVersion=$PortableRuntime" }
        & dotnet @common --self-contained true '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' -o $portable
        if ($LASTEXITCODE -ne 0) { throw 'Portable publish failed.' }
        $items = @(Get-ChildItem -LiteralPath $portable -Force)
        if ($items.Count -ne 1 -or $items[0].Name -ne 'FaderDeck.exe') { throw 'Unexpected portable output.' }
        Write-Host "Portable input: $portable"
    }
    # Return a path only after all requested outputs pass their checks.
    [pscustomobject]@{ Stage = $stage; Target = $Target; SDK = $sdk } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $stage 'publish.json') -Encoding UTF8
    Write-Host "Verified staging directory: $stage"
    if ($PublishedStage) { $PublishedStage.Value = $stage }
}
finally { Pop-Location }
