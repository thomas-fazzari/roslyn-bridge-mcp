// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RoslynBridge.Edits;
using RoslynBridge.Features;
using RoslynBridge.Lsp;
using RoslynBridge.Pipeline;
using RoslynBridge.Settings;
using RoslynBridge.Symbols;
using RoslynBridge.Telemetry;
using RoslynBridge.Workspace;

namespace RoslynBridge;

internal static class BridgeServices
{
    // Claude Code keeps 4,096 characters of server instructions (see https://code.claude.com/docs/en/mcp#for-mcp-server-authors)
    // Codex asks for a self-contained first 512 characters (https://learn.chatgpt.com/docs/extend/mcp?surface=cli)
    internal const string SERVER_INSTRUCTIONS =
        INSTRUCTIONS_START + "the session's workspace" + INSTRUCTIONS_END;

    internal const string WORKSPACES_INSTRUCTIONS =
        INSTRUCTIONS_START + "the workspace you pass" + INSTRUCTIONS_END;

    private const string INSTRUCTIONS_START =
        "Roslyn MCP: C# diagnostics, navigation and semantic edits from the official Roslyn language server, on saved files in ";

    private const string INSTRUCTIONS_END =
        ". Prefer it to text search for questions about a symbol, such as its definition, uses, callers or type, and to renaming by hand. Text search still fits strings, comments and other file types. edit writes files only with apply: true. Set it only for a change the user asked for.\n\nNavigation: pass symbol instead of a position when you know the name. source reads one declaration, members lists a type and expression gives the type and overload at a use, so you rarely need a whole file. Before you change a symbol, check its impact. Results name symbols you can send back, as for callers of callers. On ambiguous_symbol or symbol_not_found, send one returned candidate back unchanged. Send independent lookups in one bulk_navigate call. context: true adds the source lines. file also accepts a name or path suffix that matches one file. Positions are one-based, except in raw lsp requests.\n\nEdits: a rename with apply: true needs no preview first. code_actions returns a listing with a proposalId. Send it back with an actionIndex to preview that action, or with apply: true as well to apply it. A preview has its own proposalId to apply. To fix a diagnostic, pass its code as diagnostic with file instead of a position. The apply result ends with the diagnostics of the changed files, then a totals line. Without it, run diagnostics on them. Fix its breaks lines too. On stale_edit, request a new preview.\n\nDiagnostics: check the files you changed and the users of a changed signature. Without file, or with a broad glob, the call analyzes every C# file, and limit does not shorten it. Do that only for an audit the user asked for, split by project. A failed, incomplete, truncated or ids-filtered report does not prove the files are clean, and a clean one does not replace a build or tests. On loading, retry the call. After a timeout, narrow the scope. If one file still times out, report it and stop.";

    extension(ILoggingBuilder logging)
    {
        /// <summary>
        /// Standard output is reserved for MCP messages.
        /// </summary>
        public ILoggingBuilder AddStandardErrorConsole() =>
            logging.AddConsole(static options =>
                options.LogToStandardErrorThreshold = LogLevel.Trace
            );
    }

    extension(IServiceCollection services)
    {
        public IServiceCollection AddRoslynBridge(SettingsMonitor settings)
        {
            var options = settings.CurrentValue;
            var paths = new WorkspacePaths(options.WorkspaceRoot);
            paths.Exclude(options.Exclude);
            return services
                .AddSingleton(settings)
                .AddSingleton(TimeProvider.System)
                .AddSingleton(paths)
                .AddSingleton<RoslynLauncher>(RoslynProcess.Start)
                .AddSingleton<RoslynSession>()
                .AddSingleton<WorkspaceEditService>()
                .AddSingleton<SymbolResolver>()
                .AddSingleton<SymbolLocator>()
                .AddSingleton<FileSelection>()
                .AddSingleton<DiagnosticScanner>()
                .AddFeatures()
                .AddSingleton<ProposalStore>()
                .AddSingleton<ChangeExecutor>()
                .AddSingleton<ToolPipeline>();
        }

        public IMcpServerBuilder AddRoslynMcpServer() =>
            services
                .AddMcpServer(static options => options.ServerInstructions = SERVER_INSTRUCTIONS)
                .WithRoslynTools();
    }

    extension(IMcpServerBuilder builder)
    {
        public IMcpServerBuilder WithRoslynTools() =>
            builder
                .WithRequestFilters(static filters =>
                    filters
                        .AddCallToolFilter(ToolTelemetry.Measure)
                        .AddCallToolFilter(ToolArguments.Validate)
                )
                .WithFeatureTools();
    }
}
