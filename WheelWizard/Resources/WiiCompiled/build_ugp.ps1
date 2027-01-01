# Makes the WiiCompiled version of Unhinged GP with the build package of HNS Plus. The package's own Install.ps1 is for
# its mod, so this puts Unhinged GP where that one would be, with the online code of Unhinged GP's server.
param(
    [Parameter(Mandatory)][string]$Package, # the unpacked HNS-Plus folder of the package
    [Parameter(Mandatory)][string]$Mod, # the folder Unhinged GP is installed in
    [Parameter(Mandatory)][string]$Disc
)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $Package
[Environment]::CurrentDirectory = $Package

function Get-Sha256([string]$path) {
    $algorithm = [System.Security.Cryptography.SHA256]::Create()
    try {
        $stream = [System.IO.File]::OpenRead($path)
        try { return [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-', '') }
        finally { $stream.Dispose() }
    } finally { $algorithm.Dispose() }
}

if (!(Test-Path Assets/DATA/sys/main.dol) -and !(Test-Path Assets/DATA/DATA/sys/main.dol)) {
    Write-Host 'Extracting the game locally...'
    & "$Package\wit\wit.exe" extract "$Disc" "$Package\Assets\DATA" --psel DATA
    if ($LASTEXITCODE) { throw 'WIT could not extract the game.' }
}
$data = 'Assets/DATA'
if (Test-Path Assets/DATA/DATA/sys/main.dol) { $data = 'Assets/DATA/DATA' }
foreach ($file in 'sys/main.dol', 'files/rel/StaticR.rel') {
    if (!(Select-String -Quiet -SimpleMatch (Get-Sha256 "$Package/$data/$file") projects/mkwii/hns.yml)) {
        throw 'This disc does not match the clean PAL RMCP01 build.'
    }
    Copy-Item "$data/$file" Assets -Force
}

# The package calls its mod "hns", so Unhinged GP goes under that name.
$root = Join-Path $Package 'build\hns\hns'
if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
foreach ($folder in 'Binaries', 'Assets', 'Tracks', 'My Stuff') { New-Item -ItemType Directory -Force (Join-Path $root $folder) | Out-Null }
$pack = Join-Path $Mod 'UnhingedGP'
foreach ($folder in 'Binaries', 'Assets', 'Tracks') {
    $source = Join-Path $pack $folder
    if (Test-Path -LiteralPath $source) {
        Get-ChildItem -LiteralPath $source -File | Copy-Item -Destination (Join-Path $root $folder) -Force
    }
}
# Its code for a PC takes the place of the one for Dolphin.
foreach ($destination in (Join-Path $root 'Binaries\Code.pul'), (Join-Path $Package 'build\hns\Code.pul')) {
    Copy-Item -LiteralPath (Join-Path $pack 'Binaries-PC\Code.pul') -Destination $destination -Force
}
# The online code of its server is translated into the program, so it takes the place of the package's one. A version of
# the mod without its own gets the package's back, which this folder may no longer have after an earlier build.
$payload = Join-Path $Package 'build\hns-wfc\payload\binary\payload.RMCPD00.bin'
if (!(Test-Path -LiteralPath "$payload.package")) { Copy-Item -LiteralPath $payload -Destination "$payload.package" }
$own = Join-Path $pack 'Binaries-PC\payload.RMCPD00.bin'
if (!(Test-Path -LiteralPath $own)) { $own = "$payload.package" }
Copy-Item -LiteralPath $own -Destination $payload -Force
# Extra entry points of HNS Plus's code, which mean nothing here.
[IO.File]::WriteAllText((Join-Path $Package 'build\hns\callbacks.txt'), '')
[IO.File]::WriteAllText((Join-Path $root 'hns.xml'), @'
<wiidisc version="1">
  <id game="RMCP" />
  <options>
    <section name="HNS Plus">
      <option name="HNS Plus">
        <choice name="Enabled">
          <patch id="hns" />
        </choice>
      </option>
      <option name="My Stuff" default="2">
        <choice name="Disabled" />
        <choice name="Enabled">
          <patch id="mystuff" />
        </choice>
      </option>
    </section>
  </options>
  <patch id="hns">
    <folder external="/hns/Binaries" disc="/Binaries" create="true" />
    <folder external="/hns/Tracks" disc="/Race/Course" create="true" />
    <folder external="/hns/Assets" disc="/" create="true" />
  </patch>
  <patch id="mystuff">
    <folder external="/hns/My Stuff" recursive="false" />
    <folder external="/hns/My Stuff" disc="/" />
  </patch>
</wiidisc>
'@)

# What an earlier version of the mod left next to the program.
if (Test-Path -LiteralPath "$Package\build-win\hns") { Remove-Item -LiteralPath "$Package\build-win\hns" -Recurse -Force }
# The program carries the name of the mod it runs, not of the one the package was made for. Only what differs is
# written, so that building again compiles no more than it has to.
function Set-Text([string]$path, [string]$old, [string]$new) {
    $text = [IO.File]::ReadAllText($path)
    if ($text.Contains($old)) { [IO.File]::WriteAllText($path, $text.Replace($old, $new)) }
    elseif (!$text.Contains($new)) { throw "The package is not the expected one: $path" }
}
Set-Text "$Package\runtime\src\product\retro_rewind_product.cpp" '"HNS Plus"' '"Unhinged GP"'
Set-Text "$Package\runtime\include\hns_taskbar.h" 'L"HNS Plus"' 'L"Unhinged GP"'
Set-Text "$Package\runtime\include\hns_taskbar.h" 'HNSPlus.WiiCompiled.Game' 'UnhingedGP.WiiCompiled.Game'
# Unhinged GP has no icon of its own yet, so it gets the one of WiiCompiled.
$resources = "$Package\runtime\resources"
foreach ($icon in 'HNS.ico', 'RetroRewind.ico') {
    if ((Get-Sha256 "$resources\$icon") -ne (Get-Sha256 "$resources\WiiCompiled.ico")) {
        Copy-Item -LiteralPath "$resources\WiiCompiled.ico" -Destination "$resources\$icon" -Force
        # The compiler of resources looks at the date of this file, not of the icon.
        (Get-Item -LiteralPath "$resources\RetroRewind.rc").LastWriteTime = Get-Date
    }
}
# The package loads the code of a mod at 0x817D0000, with 192 KB before the memory of the console ends, and Unhinged GP
# is bigger than that: it stopped at start. It goes right after that memory instead, where the program keeps 2 MB free
# for the code of mods.
foreach ($base in 'module_guest_base', 'module_link_base') {
    Set-Text "$Package\projects\mkwii\hns.yml" "$($base): 0x817D0000" "$($base): 0x81800000"
}
# The package starts one job for each 640 MB of free memory, which is often a single one. Windows gives up memory
# from other programs when asked, so there are always at least four, as for the other mods the launcher compiles.
$parallelism = "$Package\BuildParallelism.ps1"
$plan = [IO.File]::ReadAllText($parallelism).Replace('[math]::Max(0L,($AvailableMiB - 2048))', '[math]::Max(2560L,($AvailableMiB - 2048))')
# A translated file peaked at 145 MB when measured, far below what the package assumes. With 14 GB or more, at least
# eight compile jobs, and up to 12 for the translated code. The translator was not measured and keeps its number.
if ((Get-CimInstance Win32_OperatingSystem).TotalVisibleMemorySize / 1MB -ge 14 -and !$plan.Contains('$translators')) {
    $plan = $plan.Replace('[pscustomobject]@{', '$translators = [math]::Min(16,$jobs)
    $jobs = [math]::Max($jobs,[math]::Min($maxJobs,8))
    $heavy = [math]::Min($jobs,12)
    [pscustomobject]@{').Replace('Translation = [math]::Min(16,$jobs)', 'Translation = $translators')
}
[IO.File]::WriteAllText($parallelism, $plan)
$env:Path = "$env:SystemRoot\System32;$env:SystemRoot;$env:SystemRoot\System32\WindowsPowerShell\v1.0"
& ./resume-hns.ps1
if ($LASTEXITCODE -or !(Test-Path "$Package\build-win\HNS-Plus.exe")) { throw 'Build failed. Check the most recent log.' }
# A name of its own, so it is not taken for HNS Plus while it runs.
Move-Item -LiteralPath "$Package\build-win\HNS-Plus.exe" -Destination "$Package\build-win\UnhingedGP.exe" -Force
Copy-Item -LiteralPath "$resources\HNS.ico" -Destination "$Package\build-win\HNSPlusGame.ico" -Force

New-Item -ItemType File -Path "$Package\build-win\portable.txt" -Force | Out-Null
New-Item -ItemType Directory -Path "$Package\build-win\UserData" -Force | Out-Null
if (!(Test-Path "$Package\build-win\UserData\Config.toml")) {
    "[paths]`ndvd_root = `"../../$data`"`nretro_rewind_root = `"../hns`"`n`n[video]`nwindow_width = 854`nwindow_height = 480" |
        Set-Content "$Package\build-win\UserData\Config.toml" -Encoding ASCII
}
