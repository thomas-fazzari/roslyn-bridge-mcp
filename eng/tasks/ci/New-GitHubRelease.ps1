#!/usr/bin/env -S pwsh -NoProfile
#Requires -Version 7.4

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

gh release create $env:RELEASE_TAG artifacts/nupkg/*.nupkg --verify-tag --generate-notes
