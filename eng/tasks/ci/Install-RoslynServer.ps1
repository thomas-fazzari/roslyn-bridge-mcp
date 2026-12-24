#!/usr/bin/env -S pwsh -NoProfile
#Requires -Version 7.4

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$tools = "$env:RUNNER_TEMP/roslyn"
$version = dotnet msbuild src/RoslynBridge/RoslynBridge.csproj -getProperty:RoslynServerVersion
dotnet tool install roslyn-language-server --version $version --tool-path $tools --source https://api.nuget.org/v3/index.json

$server = "$tools/roslyn-language-server"
if ($IsWindows) {
    # The .NET tool launcher is a .cmd file
    # The bridge needs the packaged executable
    $executables = @(Get-ChildItem "$tools/.store" -Recurse -File -Filter roslyn-language-server.exe)
    if ($executables.Count -ne 1) { throw 'Expected one Roslyn executable in the installed tool package.' }
    $server = $executables[0].FullName
}
Add-Content $env:GITHUB_ENV "ROSLYN_BRIDGE_TEST_SERVER=$server"
