# Puts the CHANGELOG.md section of the version being released into the built plugin, so players
# can read it in Dalamud's plugin installer. Fails if CHANGELOG.md has no notes for the version.
# Run it from the repository root after the Release build. It writes:
# - Changelog and LastUpdate in the manifest next to latest.zip (repo.json is made from it).
#   The installer shows this with an available update and on the installed plugin.
# - The same in the manifest inside latest.zip. The installer's Changelog tab reads that one.
# - release-notes.md, the text for the GitHub release.
param(
    [Parameter(Mandatory)] [string] $Plugin,
    [Parameter(Mandatory)] [string] $Version
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$utf8 = New-Object System.Text.UTF8Encoding $false
$root = (Get-Location).Path

# 1.4.2 and 1.4.2.0 are the same version.
function Get-FullVersion([string] $text) {
    $parts = @($text.Split('.'))
    while ($parts.Count -lt 4) { $parts += '0' }
    $parts -join '.'
}

$wanted = Get-FullVersion $Version
$inside = $false
$lines = foreach ($line in [IO.File]::ReadAllLines("$root/CHANGELOG.md", $utf8)) {
    if ($line -match '^##\s') {
        $inside = $line -match '^##\s+v?(\d+(\.\d+){1,3})\b' -and (Get-FullVersion $Matches[1]) -eq $wanted
    }
    elseif ($inside) { $line.TrimEnd() }
}
$notes = ($lines -join "`n").Trim()
if (-not $notes) { throw "CHANGELOG.md has no notes for $Version. Add a '## $Version' section, then tag again." }
[IO.File]::WriteAllText("$root/release-notes.md", "$notes`n", $utf8)

# The installer shows plain text, so drop the Markdown.
$plain = $notes -replace '(?m)^#+\s+(.+?):?$', '$1:' -replace '\[([^\]]+)\]\([^)]+\)', '$1' -replace '\*\*|`', ''

function Add-Notes([string] $json) {
    $manifest = $json | ConvertFrom-Json
    $manifest | Add-Member Changelog $plain -Force
    $manifest | Add-Member LastUpdate ([DateTimeOffset]::UtcNow.ToUnixTimeSeconds()) -Force
    ConvertTo-Json $manifest -Depth 5
}

$output = "$root/$Plugin/bin/Release/$Plugin"
$path = "$output/$Plugin.json"
[IO.File]::WriteAllText($path, (Add-Notes ([IO.File]::ReadAllText($path, $utf8))), $utf8)

$zip = [IO.Compression.ZipFile]::Open("$output/latest.zip", 'Update')
try {
    $entry = $zip.GetEntry("$Plugin.json")
    if (-not $entry) { throw "latest.zip has no $Plugin.json" }
    $reader = New-Object IO.StreamReader $entry.Open(), $utf8
    $json = $reader.ReadToEnd()
    $reader.Dispose()
    $entry.Delete()
    $writer = New-Object IO.StreamWriter $zip.CreateEntry("$Plugin.json").Open(), $utf8
    $writer.Write((Add-Notes $json))
    $writer.Dispose()
}
finally { $zip.Dispose() }

Write-Output $plain
