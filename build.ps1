# Builds MicToggle.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
# No Visual Studio or .NET SDK needed. Run:  powershell -ExecutionPolicy Bypass -File build.ps1

$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw "csc.exe not found. .NET Framework 4.x is required (it is built into Windows 10 and 11)." }

$src  = Join-Path $PSScriptRoot 'MicToggle.cs'
$icon = Join-Path $PSScriptRoot 'app.ico'
$out  = Join-Path $PSScriptRoot 'MicToggle.exe'

$cscArgs = @('/nologo', '/target:winexe', '/optimize+', "/out:$out",
             '/reference:System.Windows.Forms.dll', '/reference:System.Drawing.dll')
if (Test-Path $icon) { $cscArgs += "/win32icon:$icon" }
# Sounds are embedded in the exe, so it stays a single file.
Get-ChildItem (Join-Path $PSScriptRoot 'sounds') -Filter *.wav -ErrorAction SilentlyContinue |
    ForEach-Object { $cscArgs += "/resource:$($_.FullName),$($_.Name)" }
$cscArgs += $src

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "Build failed." }
Write-Host "Built $out"
