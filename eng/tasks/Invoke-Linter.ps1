#!/usr/bin/env -S pwsh -NoProfile
#Requires -Version 7.4

# Checks PowerShell files with PSScriptAnalyzer, or fixes them with -Fix
param([switch] $Fix, [Parameter(Mandatory, ValueFromRemainingArguments)][string[]] $Path)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

Import-Module "$(mise where github:PowerShell/PSScriptAnalyzer)/PSScriptAnalyzer.psd1"

$settings = "$PSScriptRoot/../PSScriptAnalyzerSettings.psd1"
$findings = @($Path | ForEach-Object { Invoke-ScriptAnalyzer -Path $_ -Settings $settings -Fix:$Fix })
if ($Fix) {
    # The analyzer writes a byte order mark, which breaks the shebang
    foreach ($file in $Path) { Set-Content -LiteralPath $file (Get-Content -LiteralPath $file -Raw) -NoNewline }
}
$findings | ForEach-Object { "$($_.ScriptPath):$($_.Line):$($_.Column) $($_.Severity) $($_.RuleName): $($_.Message)" }
exit [int]($findings.Count -gt 0)
