#!/usr/bin/env -S pwsh -NoProfile
#Requires -Version 7.4

# Checks a commit message file against the rules of CONTRIBUTING.md
param([Parameter(Mandatory)][string] $Path)

$ErrorActionPreference = 'Stop'

$types = 'fix|feat|test|style|docs|build|ops|chore|perf|refactor'
$maxLength = 50

function Deny-Commit([string] $Reason) {
    [Console]::Error.WriteLine($Reason)
    exit 1
}

# Git appends the diff below this line with `commit --verbose`
$lines = @(
    foreach ($line in Get-Content -LiteralPath $Path) {
        if ($line -match '^# -+ >8 -+$') { break }
        if (-not $line.StartsWith('#')) { $line }
    }
)

$subject = [string]($lines | Select-Object -First 1)

# Git writes these itself, and a squash merge takes its title from the pull request
if ($subject -cmatch '^(Merge|Revert|fixup!|squash!) ') { exit 0 }

if ($subject -cnotmatch "^($types)!?: [^A-Z\s]") {
    Deny-Commit "Start the commit message with a type ($types), then ': ', in lowercase. Add ! after the type for a breaking change."
}

if ($subject.Length -gt $maxLength) {
    Deny-Commit "Keep the first line within $maxLength characters. It has $($subject.Length)."
}

if ($lines | Select-Object -Skip 1 | Where-Object { $_ -match '\S' }) {
    Deny-Commit 'Write only a title. Put the description and any trailer in the pull request.'
}
