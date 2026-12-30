# Builds the mod and uploads it to the Steam Workshop through the Steam that's running on this PC (see upload.ps1), so you stay online and
# don't sign in anywhere. The first run creates the Workshop item and saves its id in workshop\id.txt (commit that file); every run after
# updates the same item.
#
#   .\publish.ps1 -Note "What changed"
#   .\publish.ps1 -Note "First release" -Public
#   .\publish.ps1 -Describe    (send the title and description text again)
#   .\publish.ps1 -PageOnly    (only the text and picture, so nobody downloads the mod again)
#   .\publish.ps1 -PageOnly -Pictures   (also add the pictures in workshop\pictures.txt at the top of the page, once)
#   .\publish.ps1 -Check       (only see if Steam and the item can be reached, nothing changes)
#
# New items are private until you pass -Public (or change it on the item's Steam page), so you can check the page first.
param(
    [string]$Note = "",
    [switch]$Public,
    [switch]$Describe,   # also send workshop\title.txt and workshop\description.txt to an existing item
    [switch]$PageOnly,   # send only the title, description and preview picture of an existing item
    [switch]$Pictures,   # add the pictures in workshop\pictures.txt (names from images\) at the top of the page
    [switch]$Check,      # change nothing
    [string]$Kenshi = "" # Kenshi's folder, if Steam's own list doesn't have it
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
$mod = (Get-ChildItem src\*.csproj | Select-Object -First 1).BaseName
$id = if (Test-Path workshop\id.txt) { (Get-Content workshop\id.txt -Raw).Trim() } else { "0" }
if (($PageOnly -or $Check) -and $id -eq "0") { Write-Host "This mod isn't on the Workshop yet." -ForegroundColor Red; exit 1 }

# Its own process, because Steam shows Kenshi as running until that process ends
function Send([string[]]$with) {
    if ($Kenshi) { $with += "-Kenshi", $Kenshi }
    & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot\upload.ps1" -Item $id @with
}
if ($Check) { Send @("-Check"); exit $LASTEXITCODE }

if (-not $PageOnly) {
    dotnet build src -c Release
    if ($LASTEXITCODE -ne 0) { Write-Host "Build failed" -ForegroundColor Red; exit $LASTEXITCODE }
}

# The folder that goes up: what Kenshi's mods\<mod> folder holds
$stage = Join-Path $PSScriptRoot "out\workshop\$mod"
Remove-Item -Recurse -Force (Join-Path $PSScriptRoot "out\workshop") -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $stage | Out-Null
if (-not $PageOnly) { Copy-Item "src\bin\Release\net11.0\$mod.dll", "mod\meitou.json", "mod\$mod.mod", "mod\banner.png", "LICENSE.md" $stage }

$send = @()
if (-not $PageOnly) { $send += "-Content", $stage }
if ($Note) {
    $noteFile = Join-Path $PSScriptRoot "out\workshop\note.txt"
    [IO.File]::WriteAllText($noteFile, $Note)
    $send += "-NoteFile", $noteFile
}
# Title and description go up when the item is made, or with -Describe
if ($id -eq "0" -or $Describe -or $PageOnly) {
    $send += "-TitleFile", (Join-Path $PSScriptRoot "workshop\title.txt"), "-DescriptionFile", (Join-Path $PSScriptRoot "workshop\description.txt")
}
if ($Public) { $send += "-Visibility", "0" } elseif ($id -eq "0") { $send += "-Visibility", "2" }
$preview = Join-Path $PSScriptRoot "workshop\preview.png"
if (Test-Path $preview) { $send += "-Preview", $preview }

if ($Pictures) {
    $files = Get-Content workshop\pictures.txt | Where-Object { $_ } | ForEach-Object { (Resolve-Path "images\$_").Path }
    $send += "-Pictures", ($files -join "|")
}

$made = ""
Send $send | ForEach-Object { if ($_ -match '^ITEM (\d+)$') { $made = $Matches[1] } else { Write-Host $_ } }
$failed = $LASTEXITCODE
# A new item's id is kept even if the upload after it failed, so the next run fills the same item
if ($made -and $id -eq "0") { Set-Content workshop\id.txt $made -NoNewline }
if ($failed) { Write-Host "Upload failed" -ForegroundColor Red; exit $failed }
Write-Host "Uploaded: https://steamcommunity.com/sharedfiles/filedetails/?id=$made" -ForegroundColor Green
