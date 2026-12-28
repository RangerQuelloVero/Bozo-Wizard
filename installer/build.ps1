# Makes the files of a release in artifacts: BozoWizard-Setup.exe and BozoWizard-Portable.zip.
param(
    [string]$Dotnet = 'dotnet',
    # ISCC.exe of Inno Setup 6. Without it, a pinned version is downloaded into artifacts.
    [string]$InnoSetup,
    # For a test build that has to look newer or older.
    [string]$Version
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$project = Join-Path $root 'WheelWizard\WheelWizard.csproj'
if (!$Version) { $Version = ([xml](Get-Content $project)).SelectSingleNode('//Version').InnerText }

$publish = Join-Path $artifacts 'publish'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
New-Item -ItemType Directory -Force $publish | Out-Null

# For a fast start the program is precompiled, and unpacked to disk once instead of into memory every time.
& $Dotnet publish $project --runtime win-x64 --configuration Release --output $publish --self-contained true -v quiet `
    /p:Version=$Version /p:UseAppHost=true /p:PublishSingleFile=true /p:PublishReadyToRun=true `
    /p:IncludeAllContentForSelfExtract=true /p:EnableCompressionInSingleFile=true /p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
Rename-Item (Join-Path $publish 'WheelWizard.exe') 'BozoWizard.exe'

if (!$InnoSetup) {
    $folder = Join-Path $artifacts 'innosetup'
    $InnoSetup = Join-Path $folder 'ISCC.exe'
    if (!(Test-Path $InnoSetup)) {
        $setup = Join-Path $artifacts 'innosetup-6.7.4.exe'
        $ProgressPreference = 'SilentlyContinue'
        Invoke-WebRequest 'https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe' -OutFile $setup -UseBasicParsing
        if ((Get-FileHash $setup).Hash -ne 'A549929319F9120716677C685535CA4671E4B937B5FDC87E2585F32D8EB30E8C') { throw 'Inno Setup has another checksum.' }
        Start-Process $setup "/PORTABLE=1 /CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /DIR=`"$folder`"" -Wait
    }
}
& $InnoSetup /Qp "/DVersion=$Version" "/DSource=$publish" "/DOutput=$artifacts" (Join-Path $PSScriptRoot 'BozoWizard.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed.' }

# The marker next to the program is what makes it portable.
$portable = Join-Path $artifacts 'portable'
if (Test-Path $portable) { Remove-Item $portable -Recurse -Force }
New-Item -ItemType Directory $portable | Out-Null
Copy-Item (Join-Path $publish 'BozoWizard.exe') $portable
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $portable 'BozoWizard-LICENSE.txt')
Set-Content (Join-Path $portable 'portable-ww.txt') 'This file keeps the data of Bozo Wizard in this folder.' -Encoding Ascii
$zip = Join-Path $artifacts 'BozoWizard-Portable.zip'
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive (Join-Path $portable '*') $zip
Get-Item (Join-Path $artifacts 'BozoWizard-*') | ForEach-Object { '{0}  {1:N1} MB' -f $_.Name, ($_.Length / 1MB) }
