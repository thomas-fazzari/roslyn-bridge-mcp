// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Nerdbank.Streams;
using RoslynBridge.Lsp;
using RoslynBridge.Routing;
using RoslynBridge.Settings;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Unit;

internal sealed class ToolServer : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly CancellationTokenSource _stop;
    private readonly Task _running;

    private ToolServer(
        ServiceProvider services,
        CancellationTokenSource stop,
        Task running,
        McpClient client
    )
    {
        _services = services;
        _stop = stop;
        _running = running;
        Client = client;
    }

    public McpClient Client { get; }

    public WorkspacePool Pool => _services.GetRequiredService<WorkspacePool>();

    public static Task<ToolServer> StartAsync(
        string root,
        RoslynSession session,
        CancellationToken cancellationToken
    )
    {
        var collection = ToolClient.Services(
            root,
            session,
            Monitor(new BridgeOptions { WorkspaceRoot = root }),
            TimeProvider.System
        );
        var server = collection.AddMcpServer().WithRoslynTools();
        return StartAsync(server, cancellationToken);
    }

    /// <summary>
    /// A server whose calls name their workspace.
    /// </summary>
    public static Task<ToolServer> StartAsync(
        LaunchArguments arguments,
        RoslynLauncher launcher,
        TimeProvider time,
        CancellationToken cancellationToken
    )
    {
        var collection = new ServiceCollection().AddLogging();
        var server = collection.AddRoslynMcpServer().WithWorkspaces(arguments);
        collection
            .Replace(ServiceDescriptor.Singleton(launcher))
            .Replace(ServiceDescriptor.Singleton(time));
        return StartAsync(server, cancellationToken);
    }

    private static async Task<ToolServer> StartAsync(
        IMcpServerBuilder server,
        CancellationToken cancellationToken
    )
    {
        var (clientSide, serverSide) = FullDuplexStream.CreatePair();
        server.WithStreamServerTransport(serverSide, serverSide);

        var services = server.Services.BuildServiceProvider();
        var stop = new CancellationTokenSource();
        var running = services.GetRequiredService<McpServer>().RunAsync(stop.Token);
        var client = await McpClient.CreateAsync(
            new StreamClientTransport(clientSide, clientSide),
            cancellationToken: cancellationToken
        );
        return new ToolServer(services, stop, running, client);
    }

    // The client leaves the server input open, so the server runs until it is stopped
    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await _stop.CancelAsync();
        await _running;
        _stop.Dispose();
        await _services.DisposeAsync();
    }
}
