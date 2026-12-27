// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RoslynBridge.Lsp;
using RoslynBridge.Routing;
using RoslynBridge.Settings;
using RoslynBridge.Telemetry;

namespace RoslynBridge.Hosting;

internal static class Program
{
    private const string USAGE =
        "roslyn-bridge-mcp [--workspace DIRECTORY] [--server EXECUTABLE] [--dotnet-root DIRECTORY] [--startup-timeout SECONDS] [--request-timeout SECONDS] [--exclude FOLDER]... [--allow-workspace DIRECTORY]...\nroslyn-bridge-mcp setup";

    public static async Task Main(string[] args)
    {
        if (args is ["--help"] or ["-h"])
        {
            await Console.Error.WriteLineAsync(USAGE, CancellationToken.None);
            return;
        }

        if (args is [Setup.COMMAND])
        {
            Environment.ExitCode = Setup.Run(Console.Out);
            return;
        }

        LaunchArguments arguments;
        try
        {
            arguments = LaunchArguments.Parse(args);
        }
        catch (InvalidLaunchArgumentsException exception)
        {
            await FailAsync($"{exception.Message}\n{USAGE}");
            return;
        }

        if (!Directory.Exists(arguments.WorkspaceRoot))
        {
            await FailAsync($"The workspace directory does not exist: {arguments.WorkspaceRoot}");
            return;
        }

        if (arguments.AllowedWorkspaces.Count > 0)
        {
            await RunWorkspacesAsync(arguments);
            return;
        }

        SettingsMonitor settings;
        try
        {
            settings = new SettingsMonitor(() =>
                BridgeOptions.From(arguments, ProjectSettingsReader.Read(arguments.WorkspaceRoot))
            );
        }
        catch (InvalidSettingsException exception)
        {
            await FailAsync(exception.Message);
            return;
        }

        var builder = CreateBuilder();
        builder.Services.AddRoslynBridge(settings).AddRoslynMcpServer().WithStdioServerTransport();

        var host = builder.Build().StartTelemetry();
        // stdio transport delivers no tool call before RunAsync, so this cannot race one
        if (host.Services.GetRequiredService<WorkspacePaths>().ContainsProject())
            await host.Services.GetRequiredService<RoslynSession>().StartLoadingAsync();

        await host.RunAsync(CancellationToken.None);
    }

    private static async Task RunWorkspacesAsync(LaunchArguments arguments)
    {
        var builder = CreateBuilder();
        builder.Services.AddRoslynMcpServer().WithWorkspaces(arguments).WithStdioServerTransport();

        var host = builder.Build().StartTelemetry();
        await host.Services.GetRequiredService<WorkspacePool>().PreloadAsync();
        await host.RunAsync(CancellationToken.None);
    }

    private static HostApplicationBuilder CreateBuilder()
    {
        var builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Logging.AddStandardErrorConsole();
        return builder.AddTelemetry();
    }

    private static async Task FailAsync(string message)
    {
        await Console.Error.WriteLineAsync(message, CancellationToken.None);
        Environment.ExitCode = 1;
    }
}
