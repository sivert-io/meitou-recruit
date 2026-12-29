# Builds the mod and uploads it to the Steam Workshop with SteamCMD. The first run creates the Workshop item and saves its id in workshop\id.txt
# (commit that file); every run after updates the same item. You sign in to Steam in this window when SteamCMD asks; nothing is stored here.
#
#   .\publish.ps1 -User yoursteamname -Note "What changed"
#   .\publish.ps1 -User yoursteamname -Note "First release" -Public
#   .\publish.ps1 -User yoursteamname -Describe    (send the title and description text again)
#   .\publish.ps1 -User yoursteamname -PageOnly    (only the text and picture, so nobody downloads the mod again)
#
# New items are private until you pass -Public (or change it on the item's Steam page), so you can check the page first.
param(
    [Parameter(Mandatory)][string]$User,
    [string]$Note = "",
    [switch]$Public,
    [switch]$Describe,   # also send workshop\title.txt and workshop\description.txt to an existing item
    [switch]$PageOnly,   # send only the title, description and preview picture of an existing item
    [string]$SteamCmd = $(if ($env:STEAMCMD) { $env:STEAMCMD } else { "C:\steamcmd\steamcmd.exe" })
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
$mod = (Get-ChildItem src\*.csproj | Select-Object -First 1).BaseName
$kenshi = 233860

if (-not (Test-Path $SteamCmd)) {
    Write-Host "SteamCMD not found at $SteamCmd." -ForegroundColor Red
    Write-Host "Get it from https://developer.valvesoftware.com/wiki/SteamCMD (unzip to C:\steamcmd), or pass -SteamCmd <path> or set STEAMCMD."
    exit 1
}

if (-not $PageOnly) {
    dotnet build src -c Release
    if ($LASTEXITCODE -ne 0) { Write-Host "Build failed" -ForegroundColor Red; exit $LASTEXITCODE }
}

# The folder that goes up: what Kenshi's mods\<mod> folder holds
$stage = Join-Path $PSScriptRoot "out\workshop\$mod"
Remove-Item -Recurse -Force (Join-Path $PSScriptRoot "out\workshop") -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $stage | Out-Null
if (-not $PageOnly) { Copy-Item "src\bin\Release\net11.0\$mod.dll", "mod\meitou.json", "mod\$mod.mod", "mod\banner.png", "LICENSE.md" $stage }

$id = if (Test-Path workshop\id.txt) { (Get-Content workshop\id.txt -Raw).Trim() } else { "0" }
if ($PageOnly -and $id -eq "0") { Write-Host "-PageOnly needs an item that is already on the Workshop." -ForegroundColor Red; exit 1 }
$preview = Join-Path $PSScriptRoot "workshop\preview.png"
$vdfPath = Join-Path $PSScriptRoot "out\workshop\item.vdf"
# .NET -replace takes the replacement literally: one backslash in becomes two, a quote becomes \"
function Quote([string]$s) { '"' + ($s -replace '\\', '\\' -replace '"', '\"') + '"' }

$lines = @(
    '"workshopitem"', '{',
    "  `"appid`" `"$kenshi`"",
    "  `"publishedfileid`" `"$id`""
)
if (-not $PageOnly) { $lines += "  `"contentfolder`" $(Quote $stage)" }
$lines += "  `"changenote`" $(Quote $Note)"
# Title and description go up when the item is made, or with -Describe. Square brackets outside BBCode tags confuse SteamCMD's parser
if ($id -eq "0" -or $Describe -or $PageOnly) {
    $lines += "  `"title`" $(Quote (Get-Content workshop\title.txt -Raw -Encoding UTF8).Trim())"
    $lines += "  `"description`" $(Quote (Get-Content workshop\description.txt -Raw -Encoding UTF8).Trim())"
}
if ($id -eq "0") { $lines += "  `"visibility`" `"$(if ($Public) { 0 } else { 2 })`"" }
elseif ($Public) { $lines += '  "visibility" "0"' }
if (Test-Path $preview) { $lines += "  `"previewfile`" $(Quote $preview)" }
$lines += '}'
[IO.File]::WriteAllLines($vdfPath, [string[]]$lines, (New-Object System.Text.UTF8Encoding $false))   # no BOM: SteamCMD reads plain UTF-8

& $SteamCmd +login $User +workshop_build_item $vdfPath +quit
if ($LASTEXITCODE -ne 0) { Write-Host "SteamCMD failed (exit $LASTEXITCODE)" -ForegroundColor Red; exit $LASTEXITCODE }

# SteamCMD writes the new item's id back into the vdf
$made = Select-String -Path $vdfPath -Pattern '"publishedfileid"\s+"(\d+)"' | ForEach-Object { $_.Matches[0].Groups[1].Value } | Select-Object -First 1
if ($made -and $made -ne "0") {
    Set-Content workshop\id.txt $made -NoNewline
    Write-Host "Uploaded: https://steamcommunity.com/sharedfiles/filedetails/?id=$made" -ForegroundColor Green
} else {
    Write-Host "SteamCMD finished, but no item id came back. Check its output above." -ForegroundColor Yellow
}
