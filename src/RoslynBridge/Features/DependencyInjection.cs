// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.DependencyInjection;
using RoslynBridge.Contracts;
using RoslynBridge.Features.BulkNavigate;
using RoslynBridge.Features.Diagnostics;
using RoslynBridge.Features.Edit;
using RoslynBridge.Features.Edit.CodeActions;
using RoslynBridge.Features.Edit.Proposals;
using RoslynBridge.Features.Edit.Rename;
using RoslynBridge.Features.Edit.RenameFile;
using RoslynBridge.Features.Navigate;
using RoslynBridge.Features.Server;
using RoslynBridge.Features.Server.Capabilities;
using RoslynBridge.Features.Server.Raw;
using RoslynBridge.Features.Server.Reload;
using RoslynBridge.Features.Server.Status;
using RoslynBridge.Features.Symbols;
using RoslynBridge.Pipeline;

namespace RoslynBridge.Features;

internal static class FeatureServices
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddFeatures() =>
            services
                .AddSingleton<IToolHandler<NavigateRequest, ToolResult>, NavigateHandler>()
                .AddSingleton<IToolHandler<BulkNavigateRequest, ToolResult>, BulkNavigateHandler>()
                .AddSingleton<IToolHandler<SymbolsRequest, SymbolList>, SymbolsHandler>()
                .AddSingleton<IToolHandler<UnusedRequest, UnusedSymbols>, UnusedHandler>()
                .AddSingleton<
                    IToolHandler<DiagnosticsRequest, DiagnosticReport>,
                    DiagnosticsHandler
                >()
                .AddSingleton<IToolHandler<RenameRequest, ToolResult>, RenameHandler>()
                .AddSingleton<IToolHandler<RenameFileRequest, ToolResult>, RenameFileHandler>()
                .AddSingleton<IToolHandler<CodeActionsRequest, ToolResult>, CodeActionsHandler>()
                .AddSingleton<IToolHandler<ProposalRequest, ToolResult>, ProposalHandler>()
                .AddSingleton<IToolHandler<StatusRequest, SessionStatus>, StatusHandler>()
                .AddSingleton<IToolHandler<ReloadRequest, SessionStatus>, ReloadHandler>()
                .AddSingleton<IToolHandler<CapabilitiesRequest, JsonResult>, CapabilitiesHandler>()
                .AddSingleton<IToolHandler<RawRequest, ToolResult>, RawRequestHandler>();
    }

    extension(IMcpServerBuilder builder)
    {
        public IMcpServerBuilder WithFeatureTools() =>
            builder.WithTools([
                ToolFactory.Create<NavigateTool>(),
                ToolFactory.Create<BulkNavigateTool>(),
                ToolFactory.Create<SymbolsTool>(),
                ToolFactory.Create<DiagnosticsTool>(),
                ToolFactory.Create<EditTool>(),
                ToolFactory.Create<ServerTool>(),
            ]);
    }
}
