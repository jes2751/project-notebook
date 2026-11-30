[CmdletBinding()]
param([switch]$Smoke)

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$version = (Get-Content -LiteralPath VERSION -Raw).Trim()
if ($version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
    throw 'VERSION must contain a numeric major.minor.patch version.'
}

$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $framework)) {
    $framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $framework)) { throw '.NET Framework C# compiler not found.' }

$sources = @(Get-ChildItem -LiteralPath src -Recurse -File -Filter '*.cs' |
    Sort-Object FullName | ForEach-Object FullName)
if (!$sources.Count) { throw 'No C# sources found under src.' }
$refs = @('System.dll','System.Core.dll','System.Data.dll','System.Drawing.dll',
    'System.Windows.Forms.dll','System.IO.Compression.dll') | ForEach-Object { '/reference:' + $_ }
$temp = Join-Path ([IO.Path]::GetTempPath()) ('notebook-build-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null

try {
    $versionSource = Join-Path $temp 'AppVersion.cs'
    @"
[assembly: System.Reflection.AssemblyVersion("$version.0")]
[assembly: System.Reflection.AssemblyFileVersion("$version.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("$version")]
partial class Book { const string AppVersion = "$version"; }
"@ | Set-Content -LiteralPath $versionSource -Encoding ASCII

    $program = Join-Path $temp 'Notebook.exe'
    & $framework /nologo /target:winexe /platform:anycpu /optimize+ ('/out:' + $program) @refs @sources $versionSource
    if ($LASTEXITCODE -ne 0) { throw 'Notebook.exe build failed.' }
    Copy-Item -LiteralPath $program -Destination (Join-Path $PSScriptRoot 'Notebook.exe') -Force

    if ($Smoke) {
        $testProgram = Join-Path $temp 'Smoke.exe'
        & $framework /nologo /target:exe /platform:anycpu /main:Smoke ('/out:' + $testProgram) @refs @sources $versionSource 'tests\Smoke.cs'
        if ($LASTEXITCODE -ne 0) { throw 'Smoke test build failed.' }
        & $testProgram
        if ($LASTEXITCODE -ne 0) { throw 'Windows smoke test failed.' }
    }
} finally {
    Remove-Item -LiteralPath $temp -Recurse -Force
}
