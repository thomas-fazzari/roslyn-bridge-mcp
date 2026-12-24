#!/usr/bin/env -S pwsh -NoProfile
#Requires -Version 7.4

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

function Get-CurrentTag([string] $Repository) {
    # The command fails when the checkout is not on a tag
    $PSNativeCommandUseErrorActionPreference = $false
    git -C $Repository describe --tags --exact-match 2>$null
}

$repos = 'bench/repos'
New-Item $repos -ItemType Directory -Force | Out-Null

$fixtures = Get-Content bench/fixtures.tsv |
    Where-Object { $_ -and -not $_.StartsWith('#') } |
    ConvertFrom-Csv -Delimiter "`t" -Header Name, Url, Tag, Solution

foreach ($fixture in $fixtures) {
    $target = "$repos/$($fixture.Name)"
    $tag = $fixture.Tag
    if (-not (Test-Path "$target/.git")) {
        git -c advice.detachedHead=false clone --quiet --depth 1 --branch $tag $fixture.Url $target
    }
    elseif ((Get-CurrentTag $target) -cne $tag) {
        git -C $target fetch --quiet --depth 1 origin tag $tag
        git -C $target checkout --quiet --force --detach "tags/$tag"
    }

    dotnet restore "$target/$($fixture.Solution)" --verbosity quiet
}
