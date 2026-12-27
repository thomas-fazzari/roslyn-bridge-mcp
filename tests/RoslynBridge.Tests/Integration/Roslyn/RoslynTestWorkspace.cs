// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using RoslynBridge.Contracts;
using RoslynBridge.Pipeline;
using RoslynBridge.Settings;
using RoslynBridge.Tests.Assertions;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Integration.Roslyn;

internal sealed class RoslynTestWorkspace : IAsyncDisposable
{
    private readonly DirectoryInfo _directory;
    private readonly CancellationToken _cancellationToken;
    private Process? _process;
    private Task<string>? _standardError;
    private McpClient? _client;

    private RoslynTestWorkspace(DirectoryInfo directory, CancellationToken cancellationToken)
    {
        _directory = directory;
        _cancellationToken = cancellationToken;
    }

    public McpClient Client =>
        _client ?? throw new InvalidOperationException("The MCP client is not connected.");

    /// <param name="overlay">A fixture directory whose files replace or add to the workspace fixture.</param>
    /// <param name="generator">A source generator project, which Roslyn runs only once it is built.</param>
    public static async Task<RoslynTestWorkspace> CreateAsync(
        CancellationToken cancellationToken,
        int requestTimeoutSeconds = 30,
        string? settings = null,
        string? overlay = null,
        string? generator = null
    )
    {
        var workspace = new RoslynTestWorkspace(
            Directory.CreateTempSubdirectory("roslyn-bridge-mcp-tests-"),
            cancellationToken
        );
        try
        {
            workspace.CopyFixture("Workspace");
            if (overlay is not null)
                workspace.CopyFixture(overlay);

            if (settings is not null)
                await workspace.WriteFileAsync(ProjectSettings.FILE_NAME, settings);

            await workspace.RunDotnetAsync("restore", "Workspace.slnx");
            if (generator is not null)
                await workspace.RunDotnetAsync("build", generator);

            await workspace.ConnectAsync(requestTimeoutSeconds);
            return workspace;
        }
        catch
        {
            await workspace.DisposeAsync();
            throw;
        }
    }

    public string FilePath(string relativePath) =>
        Path.GetFullPath(relativePath, _directory.FullName);

    public Task<string> ReadFileAsync(string relativePath) =>
        File.ReadAllTextAsync(FilePath(relativePath), _cancellationToken);

    public Task WriteFileAsync(string relativePath, string text) =>
        File.WriteAllTextAsync(FilePath(relativePath), text, _cancellationToken);

    public async Task<string> CallAsync(LspRequest request)
    {
        var response = await CallRawAsync(request);
        response.Should().BeSuccessful();
        return ResponseText(response);
    }

    public async Task<CallToolResult> CallRawAsync(LspRequest request)
    {
        var (tool, arguments) = request.ToolCall();
        return await Client.CallToolAsync(tool, arguments, cancellationToken: _cancellationToken);
    }

    public async Task<LspRequest> AtAsync(LspAction action, string file, string symbol)
    {
        var text = await File.ReadAllTextAsync(FilePath(file), _cancellationToken);
        var offset = text.IndexOf(symbol, StringComparison.Ordinal);
        offset.Should().BeGreaterThanOrEqualTo(0);
        var prefix = text[..offset];
        return new LspRequest
        {
            Action = action,
            File = file,
            Line = prefix.Count(character => character == '\n') + 1,
            Character = offset - prefix.LastIndexOf('\n', StringComparison.Ordinal),
        };
    }

    public async Task<int> StopAsync()
    {
        if (_client is not null)
        {
            await _client.DisposeAsync();
            _client = null;
        }

        var process = _process
            ?? throw new InvalidOperationException("The MCP host is not started.");
        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException exception)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            throw new TimeoutException(
                "The MCP host did not stop after its input was closed.",
                exception
            );
        }

        await LogStandardErrorAsync(TestContext.Current.TestOutputHelper);
        return process.ExitCode;
    }

    // Disposal only logs cleanup errors, so they cannot replace the failure of the test
    public async ValueTask DisposeAsync()
    {
        var output = TestContext.Current.TestOutputHelper;
        await RunCleanupAsync(
            async () =>
            {
                if (_process is { HasExited: false })
                {
                    var exitCode = await StopAsync();
                    output?.WriteLine(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"The MCP host exited with code {exitCode}."
                        )
                    );
                }
                else if (_client is not null)
                {
                    await _client.DisposeAsync();
                    _client = null;
                }
            },
            output
        );
        await RunCleanupAsync(
            async () =>
            {
                if (_process is not { HasExited: false })
                    return;

                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync(CancellationToken.None);
            },
            output
        );
        await RunCleanupAsync(() => LogStandardErrorAsync(output), output);
        RunCleanup(
            () =>
            {
                _process?.Dispose();
                _process = null;
            },
            output
        );
        RunCleanup(
            () =>
            {
                if (Directory.Exists(_directory.FullName))
                    _directory.Delete(recursive: true);
            },
            output
        );
    }

    private async Task LogStandardErrorAsync(ITestOutputHelper? output)
    {
        var standardError = _standardError;
        _standardError = null;
        if (standardError is null)
            return;

        var text = await standardError;
        output?.WriteLine(text);
    }

    private static async Task RunCleanupAsync(Func<Task> action, ITestOutputHelper? output)
    {
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            output?.WriteLine(exception.Message);
        }
    }

    private static void RunCleanup(Action action, ITestOutputHelper? output)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            output?.WriteLine(exception.Message);
        }
    }

    private void CopyFixture(string fixture)
    {
        var source = Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture);
        foreach (var file in Directory.EnumerateFiles(source, "*.txt", SearchOption.AllDirectories))
        {
            var destination = FilePath(Path.GetRelativePath(source, file)[..^4]);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    private async Task RunDotnetAsync(string command, string project)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = _directory.FullName,
            ArgumentList = { command, project, "--nologo", "--verbosity", "quiet" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        process.Start().Should().BeTrue();
        var output = process.StandardOutput.ReadToEndAsync(_cancellationToken);
        var error = process.StandardError.ReadToEndAsync(_cancellationToken);
        try
        {
            await process.WaitForExitAsync(_cancellationToken);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
        process.ExitCode.Should().Be(0, await output + await error);
    }

    private async Task ConnectAsync(int requestTimeoutSeconds)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = _directory.FullName,
            ArgumentList =
            {
                typeof(ToolPipeline).Assembly.Location,
                LaunchArguments.WORKSPACE_ARGUMENT,
                _directory.FullName,
                LaunchArguments.STARTUP_TIMEOUT_ARGUMENT,
                "60",
                LaunchArguments.REQUEST_TIMEOUT_ARGUMENT,
                requestTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
            },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        var server = Environment.GetEnvironmentVariable("ROSLYN_BRIDGE_TEST_SERVER");
        if (!string.IsNullOrWhiteSpace(server))
        {
            startInfo.ArgumentList.Add(LaunchArguments.SERVER_ARGUMENT);
            startInfo.ArgumentList.Add(server);
        }

        var process = new Process();
        try
        {
            process.StartInfo = startInfo;
            process.Start().Should().BeTrue();
        }
        catch
        {
            process.Dispose();
            throw;
        }

        _process = process;
        _standardError = _process.StandardError.ReadToEndAsync(CancellationToken.None);
        _client = await McpClient.CreateAsync(
            new StreamClientTransport(
                _process.StandardInput.BaseStream,
                _process.StandardOutput.BaseStream
            ),
            cancellationToken: _cancellationToken
        );
    }
}
