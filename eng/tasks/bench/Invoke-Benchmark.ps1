#!/usr/bin/env -S pwsh -NoProfile
#Requires -Version 7.4

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$output = "$PWD/artifacts/bench"
$baseline = $env:BENCH_BASELINE ?? 'master'
$benchmarkArguments = $args.Count -gt 0 ? $args : @('--filter', '*')

# Outside the repository, where BenchmarkDotNet would find a second copy of its project
$sources = [IO.Directory]::CreateTempSubdirectory('roslyn-bridge-bench-').FullName

# Builds a git ref in a temporary worktree, or this checkout when the ref is empty
function Publish-Bridge([string] $Ref, [string] $Name) {
    $source = '.'
    if ($Ref) {
        git worktree add --quiet --detach "$sources/$Name" $Ref
        # Git resolves symlinks. MSBuild names embedded resources wrongly under one such as macOS /var.
        $source = git -C "$sources/$Name" rev-parse --show-toplevel
    }

    $destination = "$output/$Name"
    if (Test-Path $destination) { Remove-Item $destination -Recurse -Force }
    dotnet publish "$source/src/RoslynBridge/RoslynBridge.csproj" --configuration Release --output $destination --verbosity quiet
}

try {
    Publish-Bridge $env:BENCH_HEAD head
    $env:ROSLYN_BRIDGE_BENCH_EXECUTABLE = "$output/head/RoslynBridge"
    $env:ROSLYN_BRIDGE_BENCH_REPOS = "$PWD/bench/repos"
    $env:ROSLYN_BRIDGE_BENCH_LOGS = "$output/logs"

    if ($baseline) {
        Publish-Bridge $baseline baseline
        $env:ROSLYN_BRIDGE_BENCH_BASELINE = "$output/baseline/RoslynBridge"
    }

    "$output/logs", "$output/results" | Where-Object { Test-Path $_ } | Remove-Item -Recurse -Force

    # PowerShell expands wildcards in an array it passes to a native command (--filter *)
    $arguments = 'run', '--project', 'bench/RoslynBridge.Benchmarks', '--configuration', 'Release', '--', '--artifacts', "$output/results"
    $process = [Diagnostics.Process]::Start('dotnet', [string[]]($arguments + $benchmarkArguments))
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw "The benchmarks failed with exit code $($process.ExitCode)." }
}
finally {
    Get-ChildItem $sources -Directory | ForEach-Object { git worktree remove --force $_.FullName }
    Remove-Item $sources -Recurse -Force
}
