#!/usr/bin/env -S pwsh -NoProfile
#Requires -Version 7.4

$ErrorActionPreference = 'Stop'

$version = '0.0.0-ci'
if ($env:GITHUB_REF_TYPE -eq 'tag') {
    if ($env:GITHUB_REF_NAME -cnotmatch '^v((0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*))$') {
        throw 'Expected a version tag such as v1.2.3.'
    }
    $version = $Matches[1]
}
Add-Content $env:GITHUB_ENV "APP_VERSION=$version"
