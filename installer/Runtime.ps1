# Embedded as a temporary helper. Only the verified Microsoft installer is elevated.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^8\.0\.[0-9]+$')][string]$Version,
    [Parameter(Mandatory)][ValidatePattern('^[A-Fa-f0-9]{128}$')][string]$Sha512,
    [switch]$Install
)
$ErrorActionPreference = 'Stop'
$uri = "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/$Version/windowsdesktop-runtime-$Version-win-x64.exe"
$file = Join-Path $PSScriptRoot ("windowsdesktop-{0}.exe" -f [guid]::NewGuid())
$code = 10
try {
    Add-Type -AssemblyName System.Net.Http
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $handler = New-Object Net.Http.HttpClientHandler
    $handler.AllowAutoRedirect = $false
    $client = New-Object Net.Http.HttpClient($handler)
    $client.Timeout = [TimeSpan]::FromMinutes(3)
    $client.MaxResponseContentBufferSize = 160MB
    $bytes = $client.GetByteArrayAsync($uri).GetAwaiter().GetResult()
    [IO.File]::WriteAllBytes($file, $bytes)
    $code = 11
    $lock = [IO.File]::Open($file, 'Open', 'Read', 'Read')
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA512).Hash -ne $Sha512) { exit 11 }
    $code = 12
    $signature = Get-AuthenticodeSignature -LiteralPath $file
    if ($signature.Status -ne 'Valid' -or
        $signature.SignerCertificate.Subject -notmatch '(?:^|,\s*)O=Microsoft Corporation(?:,|$)') { exit 12 }
    if (!$Install) { exit 0 }
    $code = 13
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $file
    $start.WorkingDirectory = $PSScriptRoot
    $start.Arguments = '/install /passive /norestart'
    $start.UseShellExecute = $true
    $start.Verb = 'runas'
    $process = [Diagnostics.Process]::Start($start)
    if (!$process.WaitForExit(900000)) { exit 14 }
    switch ($process.ExitCode) {
        0 { exit 0 }
        1641 { exit 3010 }
        3010 { exit 3010 }
        1602 { exit 1223 }
        1223 { exit 1223 }
        default { Write-Output "Microsoft installer exit code $($process.ExitCode)"; exit 13 }
    }
}
catch {
    for ($errorDetail = $_.Exception; $errorDetail; $errorDetail = $errorDetail.InnerException) {
        if ($errorDetail -is [ComponentModel.Win32Exception] -and $errorDetail.NativeErrorCode -eq 1223) { exit 1223 }
        if ($errorDetail -is [OperationCanceledException]) { exit 15 }
    }
    Write-Output $_.Exception.Message
    exit $code
}
finally {
    if ($lock) { $lock.Dispose() }
    if ($client) { $client.Dispose() }
    if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -ErrorAction SilentlyContinue }
}
