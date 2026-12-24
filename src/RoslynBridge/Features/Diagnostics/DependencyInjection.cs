// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.DependencyInjection;
using RoslynBridge.Contracts;
using RoslynBridge.Pipeline;

namespace RoslynBridge.Features.Diagnostics;

internal static class DiagnosticsServices
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddDiagnostics() =>
            services.AddSingleton<
                IToolHandler<DiagnosticsRequest, DiagnosticReport>,
                DiagnosticsHandler
            >();
    }
}
