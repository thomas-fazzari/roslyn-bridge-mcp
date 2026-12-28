@{
    IncludeDefaultRules = $true
    Rules = @{
        PSAvoidUsingCmdletAliases = @{ Enable = $true }
        PSPlaceOpenBrace = @{ Enable = $true; OnSameLine = $true; NewLineAfter = $true; IgnoreOneLineBlock = $true }
        PSPlaceCloseBrace = @{ Enable = $true; NewLineAfter = $true; IgnoreOneLineBlock = $true }
        PSUseConsistentIndentation = @{ Enable = $true; IndentationSize = 4; PipelineIndentation = 'IncreaseIndentationForFirstPipeline'; Kind = 'space' }
        PSUseConsistentWhitespace = @{ Enable = $true }
        # PSUseCorrectCasing stays off: it sometimes throws or hangs (https://github.com/PowerShell/PSScriptAnalyzer/issues/1708)
    }
}
