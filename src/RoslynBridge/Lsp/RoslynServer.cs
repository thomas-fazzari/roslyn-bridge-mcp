// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Settings;

namespace RoslynBridge.Lsp;

internal interface IRoslynServer : IDisposable
{
    /// <summary>
    /// The stream the bridge writes requests to.
    /// </summary>
    Stream Input { get; }

    /// <summary>
    /// The stream the bridge reads responses from.
    /// </summary>
    Stream Output { get; }

    StreamReader Error { get; }

    bool HasExited { get; }

    void Kill();

    Task WaitForExitAsync(CancellationToken cancellationToken);
}

internal delegate IRoslynServer RoslynLauncher(BridgeOptions options, WorkspacePaths paths);

internal sealed class RoslynProcess(Process process) : IRoslynServer
{
    private const string PROJECT_DATA_CACHE_VARIABLE = "DOTNET_PROJECTDATA_CACHE_DIR";

    // Most calls run code for the first time, so Roslyn skips profiling and optimizes without the 100 ms delay.
    // On Jellyfin, a rename takes 20% less time. A value the user set wins
    private static readonly (string Variable, string Value)[] _jitVariables =
    [
        ("DOTNET_TieredPGO", "0"),
        ("DOTNET_TC_CallCountingDelayMs", "0"),
    ];

    public static IRoslynServer Start(BridgeOptions options, WorkspacePaths paths)
    {
        var locator = RoslynLocator.Current;
        var startInfo = new ProcessStartInfo(locator.FindServer(options.ServerPath))
        {
            WorkingDirectory = paths.Root,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("--stdio");

        if (options.Solution is null && options.Projects.Count == 0)
            startInfo.ArgumentList.Add("--autoLoadProjects");

        startInfo.ArgumentList.Add("--logLevel");
        startInfo.ArgumentList.Add("Warning");

        RoslynLocator.ApplyDotnetRoot(
            startInfo.Environment,
            locator.FindDotnetRoot(options.DotnetRoot)
        );

        // TODO: remove once the pinned Roslyn server includes https://github.com/dotnet/roslyn/pull/86148
        //
        // Roslyn loads a cached project without its references, and a new path per process is never read back
        startInfo.Environment[PROJECT_DATA_CACHE_VARIABLE] = Path.Combine(
            Path.GetTempPath(),
            $"roslyn-bridge-projectdata-{Guid.NewGuid():N}"
        );

        foreach (var (variable, value) in _jitVariables)
        {
            startInfo.Environment.TryAdd(variable, value);
        }

        var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("The Roslyn process could not be started.");
        return new RoslynProcess(process);
    }

    public Stream Input => process.StandardInput.BaseStream;

    public Stream Output => process.StandardOutput.BaseStream;

    public StreamReader Error => process.StandardError;

    public bool HasExited => process.HasExited;

    // Roslyn leaves its MSBuild build hosts running after exit, so the whole tree is killed
    public void Kill() => process.Kill(entireProcessTree: true);

    public Task WaitForExitAsync(CancellationToken cancellationToken) =>
        process.WaitForExitAsync(cancellationToken);

    public void Dispose() => process.Dispose();
}
