#!/usr/bin/env -S pwsh -NoProfile
#Requires -Version 7.4

param([string] $Tag = $(throw 'Usage: mise run bench:release <tag>'))

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

function ConvertTo-Version([string] $Name) { [semver]$Name.TrimStart('v') }

function Get-PreviousTag([string] $Name) {
    $version = ConvertTo-Version $Name
    Get-ChildItem bench/results -Directory -Name |
        Where-Object { (ConvertTo-Version $_) -lt $version } |
        Sort-Object { ConvertTo-Version $_ } |
        Select-Object -Last 1
}

$baseline = $env:BENCH_BASELINE ? $env:BENCH_BASELINE : [string](Get-PreviousTag $Tag)
$results = 'artifacts/bench/results/results'
$target = "bench/results/$Tag"

$env:BENCH_HEAD = $Tag
$env:BENCH_BASELINE = $baseline
& "$PSScriptRoot/Invoke-Benchmark.ps1" --filter '*' --join

$reports = @(Get-ChildItem "$results/*-report-github.md")
$measurements = @(Get-ChildItem "$results/*-report-full-compressed.json")
if ($reports.Count -ne 1 -or $measurements.Count -ne 1) {
    throw "Expected one joined report in $results."
}

# The bridge runs the server on PATH, whose tool store path names its version
$command = (Get-Command roslyn-language-server).Source
$server = [IO.File]::ResolveLinkTarget($command, $true)?.FullName ?? $command
if ($server -match '[\\/]roslyn-language-server[\\/]([^\\/]+)[\\/]') { $server = $Matches[1] }

$repositories = Get-Content bench/fixtures.tsv |
    Where-Object { $_ -and -not $_.StartsWith('#') } |
    ConvertFrom-Csv -Delimiter "`t" -Header Name, Url, Tag, Solution |
    ForEach-Object { "- Repository: $($_.Name) $($_.Tag)" }

New-Item $target -ItemType Directory -Force | Out-Null
Copy-Item $measurements[0] "$target/results.json"
@(
    "# $Tag benchmarks"
    ''
    "- Baseline: $baseline, measured in the same run"
    "- Roslyn server: $server"
    $repositories
    "- Date: $(Get-Date -AsUTC -Format yyyy-MM-dd)"
    '- Raw measurements: [results.json](results.json)'
    ''
    Get-Content $reports[0]
) | Set-Content "$target/README.md"
rumdl fmt --quiet "$target/README.md"
"Wrote $target"
