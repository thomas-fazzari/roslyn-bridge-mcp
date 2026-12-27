// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using RoslynBridge.Lsp;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Unit.Lsp;

public sealed class RoslynLocatorTests : TempWorkspaceTests
{
    private readonly Dictionary<string, string> _environment = [with(StringComparer.Ordinal)];

    private static string ArchitectureVariable =>
        $"DOTNET_ROOT_{RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant()}";

    [Fact]
    public void ExplicitRootWinsOverTheBridgeRoot()
    {
        var explicitRoot = CreateDotnetRoot("explicit");

        Locator(CreateDotnetRoot("bridge")).FindDotnetRoot(explicitRoot).Should().Be(explicitRoot);
    }

    [Fact]
    public void BridgeRootIsUsedWithoutAnExplicitRoot()
    {
        var root = CreateDotnetRoot("bridge");

        Locator(root).FindDotnetRoot(explicitRoot: null).Should().Be(root);
    }

    [Theory]
    [InlineData("11.0.0")]
    [InlineData("11.0.0-rc.2.26504.105")]
    public void RootWithALaterRuntimeIsAccepted(string runtime)
    {
        var root = CreateDotnetRoot("later", runtime);

        Locator().FindDotnetRoot(root).Should().Be(root);
    }

    [Fact]
    public void RootWithAnOlderRuntimeIsRejected()
    {
        var root = CreateDotnetRoot("older", "9.0.10");

        FluentActions.Invoking(Find).Should().Throw<DirectoryNotFoundException>();

        string Find() => Locator().FindDotnetRoot(root);
    }

    [Fact]
    public void InvalidExplicitRootIsRejected()
    {
        var root = CreateDotnetRoot("runtime-only");
        Directory.Delete(Path.Combine(root, "sdk"), recursive: true);

        FluentActions.Invoking(Find).Should().Throw<DirectoryNotFoundException>();

        string Find() => Locator(CreateDotnetRoot("bridge")).FindDotnetRoot(root);
    }

    [Fact]
    public void BridgeRootWithoutAnSdkIsReported()
    {
        var root = CreateDotnetRoot("runtime-only");
        Directory.Delete(Path.Combine(root, "sdk"), recursive: true);

        FluentActions.Invoking(Find).Should().Throw<DirectoryNotFoundException>();

        string Find() => Locator(root).FindDotnetRoot(explicitRoot: null);
    }

    [Fact]
    public void ServerOnPathWinsOverDotnetTools()
    {
        var bin = Directory.CreateDirectory(Path.Combine(Root, "bin")).FullName;
        var server = CreateEmptyFile(Path.Combine(bin, ServerExecutable));
        CreateEmptyFile(Path.Combine(Root, ".dotnet", "tools", ServerExecutable));
        _environment["PATH"] = bin;

        Locator().FindServer(explicitPath: null).Should().Be(server);
    }

    [Fact]
    public void ServerFallsBackToDotnetTools()
    {
        var server = CreateEmptyFile(Path.Combine(Root, ".dotnet", "tools", ServerExecutable));

        Locator().FindServer(explicitPath: null).Should().Be(server);
    }

    [Fact]
    public void SymlinkedToolLaunchesTheServerBinaryBesideIt()
    {
        var tool = CreateEmptyFile(Path.Combine(Root, "store", ServerExecutable));
        var server = CreateEmptyFile(
            Path.Combine(Root, "store", Executable(RoslynLocator.SERVER_BINARY_NAME))
        );
        var bin = Directory.CreateDirectory(Path.Combine(Root, "bin")).FullName;
        CreateFileLink(Path.Combine(bin, ServerExecutable), tool);

        _environment["PATH"] = bin;

        Locator().FindServer(explicitPath: null).Should().Be(server);
    }

    [Fact]
    public void MissingServerIsReported()
    {
        FluentActions.Invoking(Find).Should().Throw<FileNotFoundException>();

        string Find() => Locator().FindServer(explicitPath: null);
    }

    [Fact]
    public void ChildEnvironmentUsesOnlyTheResolvedRoot()
    {
        var root = CreateDotnetRoot("resolved");
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["PATH"] = "/usr/bin",
            ["DOTNET_ROOT"] = "/stale",
            [ArchitectureVariable] = "/stale",
        };

        RoslynLocator.ApplyDotnetRoot(environment, root);
        RoslynLocator.ApplyDotnetRoot(environment, root);

        environment.Should().NotContainKey(ArchitectureVariable);
        environment["DOTNET_ROOT"].Should().Be(root);
        environment["PATH"].Should().Be($"{root}{Path.PathSeparator}/usr/bin");
    }

    private RoslynLocator Locator(string? bridgeRoot = null) =>
        new(
            name => _environment.GetValueOrDefault(name),
            Root,
            bridgeRoot ?? Path.Combine(Root, "missing")
        );

    private string CreateDotnetRoot(string name, string runtime = "10.0.0")
    {
        var root = Path.Combine(Root, name);
        Directory.CreateDirectory(Path.Combine(root, "host", "fxr", runtime));
        Directory.CreateDirectory(Path.Combine(root, "shared", "Microsoft.NETCore.App", runtime));
        Directory.CreateDirectory(Path.Combine(root, "sdk", "10.0.100"));
        CreateEmptyFile(Path.Combine(root, Executable("dotnet")));
        return root;
    }
}
