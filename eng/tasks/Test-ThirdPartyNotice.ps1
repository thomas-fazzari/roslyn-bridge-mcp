#!/usr/bin/env -S pwsh -NoProfile
#Requires -Version 7.4

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$notices = 'THIRD_PARTY_NOTICES.md'

# Analyzers run at build time and are not part of the package
$analyzers = 'Meziantou.Analyzer', 'Roslynator.Analyzers', 'Microsoft.CodeAnalysis.BannedApiAnalyzers'
$report = dotnet list src/RoslynBridge package --include-transitive --format json | ConvertFrom-Json
$packages = $report.projects.frameworks | ForEach-Object { $_.topLevelPackages; $_.transitivePackages }
$shipped = @($packages.id | Where-Object { $_ -and $_ -cnotin $analyzers } | Sort-Object -Unique -CaseSensitive)

# Each package is a "- `Id`: ..." line under the "NuGet packages" heading
$inPackages = $false
$listed = @(
    foreach ($line in Get-Content $notices) {
        if ($line.StartsWith('## ')) { $inPackages = $line -cmatch '^## NuGet packages\s*$' }
        elseif ($inPackages -and $line -match '^- `([^`]+)`') { $Matches[1] }
    }
)

if (-not $shipped -or -not $listed) { throw 'Found no packages to compare.' }

$problems = @(
    $shipped | Where-Object { $_ -cnotin $listed } | ForEach-Object { "Missing from ${notices}: $_" }
    $listed | Where-Object { $_ -cnotin $shipped } | ForEach-Object { "Listed in $notices but not shipped: $_" }
)
if ($problems) {
    $problems | ForEach-Object { [Console]::Error.WriteLine($_) }
    exit 1
}

"$notices lists all $($shipped.Count) shipped packages."
