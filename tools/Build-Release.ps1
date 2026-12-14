#Requires -Version 7.2
[CmdletBinding()]
param(
    [switch]$FetchTools,
    [string]$Iscc,
    [string]$OutputRoot = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'Run this build in PowerShell 7 x64 on Windows.'
}
$src = Split-Path $PSScriptRoot
$root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputRoot)
$cache = Join-Path $root 'out/tools'
$dist = Join-Path $root 'dist'
$feed = 'https://builds.dotnet.microsoft.com/dotnet'
$variables = 'PATH','DOTNET_ROOT','DOTNET_CLI_HOME','NUGET_PACKAGES','DOTNET_CLI_TELEMETRY_OPTOUT',
    'DOTNET_GENERATE_ASPNET_CERTIFICATE','DOTNET_NOLOGO'
$before = @{}
foreach ($name in $variables) { $before[$name] = [Environment]::GetEnvironmentVariable($name) }

function Expand-VerifiedTool($Uri, $Zip, $Folder, $Hash, $Algorithm) {
    if (!(Test-Path -LiteralPath $Zip) -or (Get-FileHash -LiteralPath $Zip -Algorithm $Algorithm).Hash -ne $Hash) {
        Invoke-WebRequest -Uri $Uri -OutFile $Zip -TimeoutSec 600 -MaximumRetryCount 2
    }
    if ((Get-FileHash -LiteralPath $Zip -Algorithm $Algorithm).Hash -ne $Hash) { throw "Hash mismatch: $Zip" }
    [IO.Directory]::CreateDirectory($Folder) | Out-Null
    [IO.Compression.ZipFile]::ExtractToDirectory($Zip, $Folder, $true)
}

function Test-FaderDeckPackage([string]$Path, [switch]$Portable) {
    $info = [Diagnostics.ProcessStartInfo]::new($Path)
    $info.UseShellExecute = $false
    $info.WorkingDirectory = Split-Path $Path
    $info.ArgumentList.Add('--verify-package')
    if ($Portable) {
        $info.Environment['DOTNET_ROOT'] = Join-Path $stage 'no-shared-runtime'
        $info.Environment['DOTNET_ROOT_X64'] = $info.Environment['DOTNET_ROOT']
        $info.Environment['DOTNET_BUNDLE_EXTRACT_BASE_DIR'] = Join-Path $stage 'bundle-test'
        $info.Environment['COREHOST_TRACE'] = '1'
        $info.Environment['COREHOST_TRACEFILE'] = Join-Path $stage 'portable-host.log'
    }
    $proc = [Diagnostics.Process]::Start($info)
    try {
        if (!$proc.WaitForExit(45000)) { $proc.Kill(); throw "Smoke test timed out: $Path" }
        if ($proc.ExitCode -ne 0) { throw "Smoke test failed: $Path ($($proc.ExitCode))" }
    } finally { $proc.Dispose() }
    Write-Host "PASS --verify-package $Path"
}

Push-Location -LiteralPath $src
try {
    [IO.Directory]::CreateDirectory($cache) | Out-Null
    $env:DOTNET_CLI_HOME = Join-Path $root 'out/cli'
    $env:NUGET_PACKAGES = Join-Path $root 'out/packages'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_NOLOGO = '1'
    $meta = Invoke-RestMethod -Uri "$feed/release-metadata/8.0/releases.json" -TimeoutSec 60 -MaximumRetryCount 2
    $version = $meta.'latest-runtime'
    if ($version -notmatch '^8\.0\.\d+$') { throw 'Invalid Desktop release version' }
    $desktop = @($meta.releases.windowsdesktop | Where-Object version -eq $version |
        ForEach-Object files | Where-Object { $_.rid -eq 'win-x64' -and $_.name -eq 'windowsdesktop-runtime-win-x64.exe' })
    if ($desktop.Count -ne 1 -or $desktop[0].hash -notmatch '^[a-f0-9]{128}$' -or
        $desktop[0].url -cne "$feed/WindowsDesktop/$version/windowsdesktop-runtime-$version-win-x64.exe") {
        throw 'Unexpected Microsoft Desktop runtime metadata'
    }
    $localSdk = Join-Path $cache 'sdk'
    $localIscc = Join-Path $cache 'inno/tools/ISCC.exe'
    if ($FetchTools) {
        $requested = (Get-Content global.json -Raw | ConvertFrom-Json).sdk.version
        $sdk = $meta.releases.sdks | Where-Object version -eq $requested | Select-Object -First 1
        $zip = $sdk.files | Where-Object { $_.rid -eq 'win-x64' -and $_.url.EndsWith('.zip') }
        if ($zip.url -cne "$feed/Sdk/$requested/dotnet-sdk-$requested-win-x64.zip" -or $zip.hash -notmatch '^[a-f0-9]{128}$') {
            throw 'Unexpected Microsoft SDK metadata'
        }
        if (!(Test-Path -LiteralPath "$localSdk/sdk/$requested/dotnet.dll")) {
            Expand-VerifiedTool $zip.url "$cache/sdk.zip" $localSdk $zip.hash SHA512
        }
        if (!(Test-Path -LiteralPath $localIscc)) {
            $inno = 'https://api.nuget.org/v3-flatcontainer/tools.innosetup/6.7.3/tools.innosetup.6.7.3.nupkg'
            Expand-VerifiedTool $inno "$cache/inno.nupkg" "$cache/inno" 'F780898E402FF80612CC8D9FCB8C6E02932BD1CB4C900FFDAA31F9341CFB49F4' SHA256
        }
    }
    if (Test-Path -LiteralPath "$localSdk/dotnet.exe") {
        $env:DOTNET_ROOT = $localSdk
        $env:PATH = "$localSdk;$env:PATH"
    }
    if (!$Iscc) {
        $Iscc = @($localIscc, (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source,
            "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
            "$( [Environment]::GetFolderPath('ProgramFilesX86') )\Inno Setup 6\ISCC.exe") |
            Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
    }
    if (!$Iscc -or !(Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Use -FetchTools or supply .NET SDK 8 and Inno Setup 6.' }
    if ($Iscc -eq $localIscc) {
        foreach ($file in 'ISCC.exe','ISCmplr.dll','ISPP.dll') {
            $sig = Get-AuthenticodeSignature -LiteralPath (Join-Path (Split-Path $Iscc) $file)
            if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notlike 'CN=Pyrsys B.V.,*') {
                throw "Compiler signature check failed: $file"
            }
        }
    }
    & dotnet build FaderDeck.sln -c Release -m:1 -p:RestoreSources=https://api.nuget.org/v3/index.json
    if ($LASTEXITCODE) { throw 'Release build failed. Check global.json or use -FetchTools.' }
    foreach ($project in 'tests/FaderDeck.Tests','tests/FaderDeck.UiTests') {
        & dotnet run --project $project -c Release --no-build
        if ($LASTEXITCODE) { throw "$project failed" }
    }
    $stage = $null
    & "$PSScriptRoot/Publish-Inputs.ps1" -OutputRoot $root -PublishedStage ([ref]$stage) -PortableRuntime $version
    $published = Get-Content -Raw -LiteralPath "$stage/publish.json" | ConvertFrom-Json
    if ($published.Stage -ne $stage -or $published.Target -ne 'Both') { throw 'Invalid staging manifest' }
    $desktop[0] | ConvertTo-Json | Set-Content "$stage/runtime.json"
    $setup = 'FaderDeck-2.0-Setup.exe'
    $portable = 'FaderDeck-2.0-Portable.exe'
    & $Iscc /Q "/DOutputPath=$stage" tests/InstallerTests.iss
    if ($LASTEXITCODE) { throw 'Installer test compile failed' }
    $log = "$stage\installer-tests.log"
    $argsForTest = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG="' + $log + '"'
    $test = Start-Process -FilePath "$stage/InstallerTests.exe" -ArgumentList $argsForTest -WindowStyle Hidden -PassThru -Wait
    # The test executable deliberately returns False from InitializeSetup before any installation.
    if ($test.ExitCode -ne 1 -or !(Select-String -LiteralPath $log -SimpleMatch 'FD TESTS PASSED' -Quiet)) {
        throw "Installer tests failed. See $log"
    }
    Get-Content $log | Where-Object { $_ -like '* PASS *' }
    & $Iscc "/DInputPath=$stage\setup-app" "/DOutputPath=$stage" "/DRuntimeVersion=$version" "/DRuntimeHash=$($desktop[0].hash)" installer/FaderDeck.iss
    if ($LASTEXITCODE) { throw 'Inno Setup failed' }
    Copy-Item -LiteralPath "$stage/portable/FaderDeck.exe" -Destination "$stage/$portable"
    Test-FaderDeckPackage "$stage/setup-app/FaderDeck.exe"
    Test-FaderDeckPackage "$stage/$portable" -Portable
    $sums = foreach ($file in $setup,$portable) {
        $item = Get-Item -LiteralPath "$stage/$file"
        if ($item.VersionInfo.ProductVersion.Trim() -ne '2.0') { throw "Wrong version: $file" }
        "$((Get-FileHash -LiteralPath $item.FullName).Hash.ToLowerInvariant())  $file"
    }
    [IO.Directory]::CreateDirectory($dist) | Out-Null
    foreach ($file in $setup,$portable) {
        Copy-Item -LiteralPath "$stage/$file" -Destination "$dist/$file" -Force
        $item = Get-Item -LiteralPath "$dist/$file"
        if ("$((Get-FileHash -LiteralPath $item.FullName).Hash.ToLowerInvariant())  $file" -notin $sums) { throw "Copy mismatch: $file" }
        Write-Host "$($item.FullName) $($item.Length) bytes $((Get-AuthenticodeSignature -LiteralPath $item.FullName).Status)"
    }
    $sums | Set-Content -LiteralPath "$dist/SHA256SUMS.txt" -Encoding ascii
    $sums
} finally {
    Pop-Location
    foreach ($name in $variables) { [Environment]::SetEnvironmentVariable($name, $before[$name]) }
}
