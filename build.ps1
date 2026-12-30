# Builds dist\status-bar-setup-<Version>.exe
# Needs .NET Framework 4.8 (part of Windows 11) and Inno Setup 6. -AppOnly builds only build\status-bar.exe, without Inno Setup.
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '0.0.1',
    [string]$Iscc,
    [switch]$AppOnly
)
$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot 'src'
$build = Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Force $build | Out-Null
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'

$info = Join-Path $build 'AssemblyInfo.cs'
@"
using System.Reflection;
[assembly: AssemblyTitle("status-bar")]
[assembly: AssemblyProduct("status-bar")]
[assembly: AssemblyVersion("$Version.0")]
[assembly: AssemblyFileVersion("$Version.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
"@ | Out-File $info -Encoding utf8

$refs = 'WindowsBase', 'PresentationCore', 'PresentationFramework', 'UIAutomationClient', 'UIAutomationTypes' | ForEach-Object { "/r:$fw\WPF\$_.dll" }
$refs += 'System.Xaml', 'System.Drawing', 'System.Windows.Forms', 'System.Runtime.Serialization', 'System.Xml', 'System.Xml.Linq', 'System.Web.Extensions' | ForEach-Object { "/r:$fw\$_.dll" }
$res = Get-ChildItem "$src\ui\*.xaml" | ForEach-Object { "/resource:$($_.FullName),$($_.Name)" }
$code = Get-ChildItem "$src\*.cs" | ForEach-Object { $_.FullName }

& "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /warnaserror+ /nowarn:0649 /codepage:65001 "/win32manifest:$src\app.manifest" "/win32icon:$src\status-bar.ico" "/resource:$src\status-bar.ico,status-bar.ico" $refs $res "/out:$build\status-bar.exe" $code $info
if ($LASTEXITCODE -ne 0) { throw "csc failed: $LASTEXITCODE" }
if ($AppOnly) { return "$build\status-bar.exe" }

if (-not $Iscc) {
    $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    $candidates = @(
        $(if ($command) { $command.Source })
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    )
    $Iscc = $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
}
if (-not $Iscc) { throw 'ISCC.exe not found. Install Inno Setup 6: winget install JRSoftware.InnoSetup' }

$dist = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
& $Iscc /Qp "/DAppVersion=$Version" "$PSScriptRoot\installer\status-bar.iss"
if ($LASTEXITCODE -ne 0) { throw "ISCC failed: $LASTEXITCODE" }

Get-FileHash (Join-Path $dist "status-bar-setup-$Version.exe") -Algorithm SHA256 | Format-List Path, Hash
