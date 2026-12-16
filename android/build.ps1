param(
 [string]$Sdk = "$PSScriptRoot\..\android-sdk",
 [string]$OutDir = "$PSScriptRoot\..\apk-build",
 [string]$KeyDir = "$PSScriptRoot\..\keys"
)
# Build offline with a preinstalled SDK. Keep compiler output and signing material outside src/.
$ErrorActionPreference='Stop'
$Sdk=[IO.Path]::GetFullPath($Sdk)
# Accept either the standard SDK manager layout or extracted Google archives.
$bt=Join-Path $Sdk 'build-tools\36.0.0'
if(-not(Test-Path -LiteralPath "$bt\aapt2.exe")){$bt=Join-Path $Sdk 'android-16'}
$platform=Join-Path $Sdk 'platforms\android-36\android.jar'
if(-not(Test-Path -LiteralPath $platform)){$platform=Join-Path $Sdk 'android-36\android.jar'}
if(-not (Test-Path -LiteralPath "$bt\aapt2.exe") -or -not (Test-Path -LiteralPath $platform)){throw 'Android SDK Platform 36 and Windows Build Tools 36.0.0 are required.'}
New-Item -ItemType Directory -Path $OutDir,$KeyDir -Force | Out-Null
$OutDir=(Resolve-Path -LiteralPath $OutDir).Path
$KeyDir=(Resolve-Path -LiteralPath $KeyDir).Path
$run=Join-Path $OutDir ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path "$run\classes","$run\dex" -Force | Out-Null
function Invoke-AndroidTool([string]$File,[string[]]$Params){ & $File @Params; if ($LASTEXITCODE -ne 0){throw "Build failed ($File) $LASTEXITCODE"} }
Invoke-AndroidTool "$bt\aapt2.exe" @('compile','--dir',"$PSScriptRoot\res",'-o',"$run\resources.zip")
Invoke-AndroidTool "$bt\aapt2.exe" @('link','-o',"$run\raw.apk",'-I',$platform,'--manifest',"$PSScriptRoot\AndroidManifest.xml",'-A',"$PSScriptRoot\assets",'--min-sdk-version','29','--target-sdk-version','36',"$run\resources.zip")
$src=(Get-ChildItem -LiteralPath "$PSScriptRoot\src" -Filter '*.java').FullName
Invoke-AndroidTool 'javac.exe' (@('-J-Dfile.encoding=UTF-8','-encoding','UTF-8','-source','8','-target','8','-Xlint:-options','-bootclasspath',"$bt\core-lambda-stubs.jar;$platform",'-d',"$run\classes")+$src)
Invoke-AndroidTool 'jar.exe' @('cf',"$run\app.jar",'-C',"$run\classes",'.')
Invoke-AndroidTool 'java.exe' @('-Xmx768m','-cp',"$bt\lib\d8.jar",'com.android.tools.r8.D8','--release','--min-api','29','--lib',$platform,'--output',"$run\dex","$run\app.jar")
# aapt2 links resources and assets. Add the compiled DEX before alignment and signing.
$arc=[IO.Compression.ZipFile]::Open("$run\raw.apk",[IO.Compression.ZipArchiveMode]::Update)
try{[IO.Compression.ZipFileExtensions]::CreateEntryFromFile($arc,"$run\dex\classes.dex",'classes.dex',[IO.Compression.CompressionLevel]::NoCompression) | Out-Null}finally{$arc.Dispose()}
Invoke-AndroidTool "$bt\zipalign.exe" @('-f','-p','4',"$run\raw.apk","$run\aligned.apk")
# Reuse a private local certificate for upgrades. DPAPI protects its passphrase under
# the current Windows account. Never commit the key directory or put it in an APK.
$ks=Join-Path $KeyDir 'compass.p12';$pass=Join-Path $KeyDir 'local.dpapi'
if(-not (Test-Path -LiteralPath $ks)){
 $secret=ConvertTo-SecureString -String ([Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))) -AsPlainText -Force
 ConvertFrom-SecureString -SecureString $secret | Set-Content -LiteralPath $pass -Encoding ascii
}else{$secret=Get-Content -LiteralPath $pass -Raw | ForEach-Object {ConvertTo-SecureString -String $_.Trim()}}
# Pass the secret via the child environment to keep it out of command-line arguments.
$env:COMPASS_APP_SIGN_PASS=[Net.NetworkCredential]::new('',$secret).Password
try{
 if(-not (Test-Path -LiteralPath $ks)){Invoke-AndroidTool 'keytool.exe' @('-genkeypair','-keystore',$ks,'-storetype','PKCS12','-storepass:env','COMPASS_APP_SIGN_PASS','-alias','compass','-keyalg','RSA','-keysize','3072','-validity','10000','-dname','CN=WiFi Compass Local, O=Local Build')}
 $apk=Join-Path $OutDir 'WiFi-Compass-Android.apk'
 Invoke-AndroidTool 'java.exe' @('-jar',"$bt\lib\apksigner.jar",'sign','--ks',$ks,'--ks-key-alias','compass','--ks-pass','env:COMPASS_APP_SIGN_PASS','--v4-signing-enabled','false','--out',$apk,"$run\aligned.apk")
}finally{Remove-Item -LiteralPath Env:COMPASS_APP_SIGN_PASS -ErrorAction SilentlyContinue}
Invoke-AndroidTool 'java.exe' @('-jar',"$bt\lib\apksigner.jar",'verify','--verbose','--print-certs',$apk)
Invoke-AndroidTool "$bt\zipalign.exe" @('-c','-p','4',$apk)
Invoke-AndroidTool "$bt\aapt2.exe" @('dump','badging',$apk)
Get-FileHash -LiteralPath $apk -Algorithm SHA256
