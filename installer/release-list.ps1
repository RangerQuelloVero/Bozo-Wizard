# Writes artifacts/releases.json: the files of a release with their checksums, in the shape GitHub's API gives them.
param(
    [Parameter(Mandatory)][string]$Tag,
    [Parameter(Mandatory)][string]$Repository
)
$ErrorActionPreference = 'Stop'
$artifacts = Join-Path (Split-Path $PSScriptRoot) 'artifacts'

$assets = @('BozoWizard-Setup.exe', 'BozoWizard-Portable.zip' | ForEach-Object {
        $file = Get-Item (Join-Path $artifacts $_)
        [ordered]@{
            name                 = $file.Name
            size                 = $file.Length
            digest               = 'sha256:' + (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
            browser_download_url = "https://github.com/$Repository/releases/download/$Tag/$($file.Name)"
        }
    })
$release = [ordered]@{
    tag_name     = $Tag
    prerelease   = $false
    published_at = [DateTime]::UtcNow.ToString('o')
    assets       = $assets
}
# Not through the pipeline, which would turn the list of one into the release alone.
ConvertTo-Json -InputObject @($release) -Depth 5 | Set-Content (Join-Path $artifacts 'releases.json') -Encoding Ascii
