#!/usr/bin/env -S pwsh -NoProfile
#Requires -Version 7.4

# Claude Code and Antigravity run this hook after an edit
# https://code.claude.com/docs/en/hooks
# https://antigravity.google/docs/hooks

$ErrorActionPreference = 'Stop'

$call = [Console]::In.ReadToEnd() | ConvertFrom-Json
$path = $call.tool_input.file_path ?? $call.toolCall.args.Path

$formatter = switch ([IO.Path]::GetExtension($path)) {
    '.cs' { 'csharpier', 'format' }
    '.md' { 'rumdl', 'fmt' }
}

$exitCode = 0
if ($formatter) {
    $command, $verb = $formatter
    # Antigravity accepts only JSON on stdout
    & $command $verb $path | ForEach-Object { [Console]::Error.WriteLine($_) }
    $exitCode = $LASTEXITCODE
}
'{}'
exit $exitCode
