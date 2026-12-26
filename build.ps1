param(
    [string]$OutDir = '',
    [switch]$MakeZip,
    [string]$Version = '2.0.0'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $root 'dist'
}
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    throw "未找到 .NET Framework 4.x 编译器：$csc"
}

$src = Join-Path $root 'src\GpuGuardian.cs'
$ico = Join-Path $root 'icon.ico'
$exe = Join-Path $OutDir 'GpuGuardian.exe'

$cscArgs = @(
    '/nologo',
    '/target:winexe',
    '/platform:x64',
    '/codepage:65001',
    '/utf8output',
    ('/win32icon:' + $ico),
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll',
    '/r:System.Management.dll',
    '/r:System.Web.Extensions.dll',
    ('/out:' + $exe),
    $src
)

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "编译失败，csc 退出码：$LASTEXITCODE"
}

Write-Host "Build OK: $exe ($((Get-Item -LiteralPath $exe).Length) bytes)"

if ($MakeZip) {
    $stage = Join-Path $OutDir "GpuGuardian-v$Version-win-x64"
    if (Test-Path -LiteralPath $stage) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
    New-Item -ItemType Directory -Path $stage -Force | Out-Null
    Copy-Item -LiteralPath $exe -Destination $stage
    Copy-Item -LiteralPath (Join-Path $root 'config.example.json') -Destination $stage
    Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $stage
    Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $stage

    $zip = Join-Path $OutDir "GpuGuardian-v$Version-win-x64.zip"
    if (Test-Path -LiteralPath $zip) {
        Remove-Item -LiteralPath $zip -Force
    }
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -Force
    Remove-Item -LiteralPath $stage -Recurse -Force
    Write-Host "Zip OK: $zip ($((Get-Item -LiteralPath $zip).Length) bytes)"
}
