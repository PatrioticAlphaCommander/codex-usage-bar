param([switch]$Check)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$source = Join-Path $PSScriptRoot 'src'
$parts = @('Shared.cs','HudPosition.cs','Data.cs','Panel.cs','Window.cs','Logs.cs','Statistics.cs','Pricing.cs','TierLog.cs') | ForEach-Object { Join-Path $source $_ }
$target = Join-Path $PSScriptRoot 'bin\Codex额度简版.exe'
$mode = @('/target:winexe','/main:CodexUsageBar.Program')
if ($Check) {
    $target = Join-Path $PSScriptRoot 'test-results\PlainCheck.exe'
    $mode = @('/target:exe','/main:CodexUsageBar.Checks')
    $parts += (Join-Path $PSScriptRoot 'tests\Checks.cs')
    $parts += (Join-Path $PSScriptRoot 'tests\UsageTests.cs')
}
[IO.Directory]::CreateDirectory((Split-Path -Parent $target)) | Out-Null
& $compiler /nologo /codepage:65001 /optimize+ /platform:x64 @mode "/out:$target" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.Management.dll @parts
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
if ($Check) {
    & $target
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
}
Write-Output $target
