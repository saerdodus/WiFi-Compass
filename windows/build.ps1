param([string]$OutDir=(Join-Path $PSScriptRoot 'bin'),[switch]$Checks)
$ErrorActionPreference='Stop'
# Compile both entry points against the same framework references and localization table.
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if(-not (Test-Path -LiteralPath $vswhere)){throw 'Install Visual Studio Build Tools 2022 with Roslyn and .NET Framework Developer Pack 4.8.1'}
$csc=(& $vswhere -latest -products '*' -find 'MSBuild\**\Bin\Roslyn\csc.exe' | Select-Object -First 1)
$ref=Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8.1'
if(-not (Test-Path -LiteralPath $ref)){throw '.NET Framework 4.8.1 Developer Pack needed'}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir=(Resolve-Path -LiteralPath $OutDir).Path
Push-Location $PSScriptRoot
try {
$common=@('/nologo','/utf8output','/codepage:65001','/optimize+','/langversion:latest','/platform:x64','/deterministic','/noconfig','/nostdlib+',"/lib:$ref",'/r:mscorlib.dll,System.dll,System.Core.dll,System.Web.Extensions.dll,System.Xml.dll,System.Runtime.Serialization.dll','Wireless.cs','Engine.cs','Preferences.cs','/resource:i18n.tsv,i18n.tsv')
if(Test-Path 'app.ico'){$common+='/win32icon:app.ico'}
& $csc @common /target:exe "/out:$OutDir\WiFi-CLI.exe" Cli.cs
if($LASTEXITCODE){throw 'CLI build failed'}
# Embed the XAML and icon so the desktop executable can run on its own.
$ui=@('/r:PresentationCore.dll,PresentationFramework.dll,WindowsBase.dll,System.Xaml.dll,System.Drawing.dll','/resource:Main.xaml,Main.xaml','/resource:app.ico,app.ico','/win32manifest:app.manifest','App.cs','Settings.cs')
& $csc @common @ui /target:winexe /main:Compass.Desktop "/out:$OutDir\WiFi-Compass.exe"
if($LASTEXITCODE){throw 'Desktop build failed'}
# Never bundle the simulated radio or test entry point in the user-facing binaries.
if($Checks){& $csc @common @ui /target:exe /main:Compass.Checks "/out:$OutDir\Checks.exe" Checks.cs
if($LASTEXITCODE){throw 'Checks build failed'} }
}finally{Pop-Location}
