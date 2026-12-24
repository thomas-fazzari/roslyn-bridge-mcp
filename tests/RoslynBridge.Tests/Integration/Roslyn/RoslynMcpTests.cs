// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Tests.Assertions;
using static RoslynBridge.Tests.Assertions.ResultLines;

namespace RoslynBridge.Tests.Integration.Roslyn;

public sealed partial class RoslynMcpTests
{
    private const int TEST_TIMEOUT_MILLISECONDS = 300_000;

    private const string IDLE_LINE = "loading: false";
    private const string PROGRESS_LINE = "progress:";

    private const string CONTRACT_TEST_FILE = "Contracts/IGreeter.cs";
    private const string IMPLEMENTATION_TEST_FILE = "Application/Greeter.cs";
    private const string CONSUMER_TEST_FILE = "Application/Consumer.cs";
    private const string OTHER_GREETER_TEST_FILE = "Application/OtherGreeter.cs";
    private const string PROBLEMS_TEST_FILE = "Application/Problems.cs";
    private const string APPLICATION_PROGRAM_TEST_FILE = "Application/Program.cs";
    private const string CONTRACTS_PROGRAM_TEST_FILE = "Contracts/Program.cs";
    private const string JSON_CONTEXT_TEST_FILE = "Application/JsonContext.cs";
    private const string JSON_CONTEXT_SOURCE = """
        using System.Text.Json;
        using System.Text.Json.Serialization;

        namespace Sample.Application;

        [JsonSerializable(typeof(int))]
        internal partial class Ctx : JsonSerializerContext { }

        public static class JsonUse
        {
            internal static object Use() => Ctx.Default;

            internal static object Create() => new Ctx(new JsonSerializerOptions());
        }

        public sealed class ObjectUse
        {
            public ObjectUse()
            {
                _ = new object();
            }
        }
        """;

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ReportsFreshDiagnosticsAndNavigatesAcrossProjectsAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        var capabilities = JsonNode.Parse(
            await workspace.CallAsync(new LspRequest { Action = LspAction.Capabilities })
        )!;
        capabilities["definitionProvider"]!.GetValue<bool>().Should().BeTrue();
        capabilities["typeDefinitionProvider"]!.GetValue<bool>().Should().BeTrue();

        var diagnostics = await DiagnosticsAsync(workspace);
        diagnostics.Should().Contain(new Diagnostic("error", "CS0246"));
        diagnostics.Should().Contain(new Diagnostic("warning", "CS8603"));

        var definitionRequest = await workspace.AtAsync(
            LspAction.Definition,
            CONSUMER_TEST_FILE,
            "Greet("
        );
        var definition = await workspace.CallAsync(definitionRequest);
        definition.Should().HaveSingleLocation(CONTRACT_TEST_FILE);
        var target = await workspace.AtAsync(LspAction.Definition, CONTRACT_TEST_FILE, "Greet(");
        definition
            .Should()
            .Be(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{CONTRACT_TEST_FILE} {target.Line}:{target.Character}"
                )
            );
        var raw = JsonNode.Parse(
            await workspace.CallAsync(
                new LspRequest
                {
                    Action = LspAction.Request,
                    Method = LspMethods.TEXT_DOCUMENT_DEFINITION,
                    Parameters = new JsonObject
                    {
                        ["textDocument"] = new JsonObject
                        {
                            ["uri"] = new Uri(workspace.FilePath(CONSUMER_TEST_FILE)).AbsoluteUri,
                        },
                        ["position"] = new JsonObject
                        {
                            ["line"] = definitionRequest.Line - 1,
                            ["character"] = definitionRequest.Character - 1,
                        },
                    },
                }
            )
        )!;
        var rawLocation = raw.AsArray().Should().ContainSingle().Which!;
        var rawUri = (rawLocation["uri"] ?? rawLocation["targetUri"])!.GetValue<string>();
        new WorkspacePaths(workspace.FilePath("."))
            .TryGetWorkspaceFile(rawUri)!
            .FullPath.Should()
            .Be(Path.GetFullPath(workspace.FilePath(CONTRACT_TEST_FILE)));
        var rawStart = (rawLocation["range"] ?? rawLocation["targetSelectionRange"])!["start"]!;
        rawStart["line"]!.GetValue<int>().Should().Be(target.Line - 1);
        rawStart["character"]!.GetValue<int>().Should().Be(target.Character - 1);

        var typeDefinition = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.TypeDefinition, CONSUMER_TEST_FILE, "greeter.Greet")
        );
        typeDefinition.Should().HaveSingleLocation(CONTRACT_TEST_FILE);

        var implementation = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Implementation, CONTRACT_TEST_FILE, "Greet(")
        );
        implementation.Should().HaveSingleLocation(IMPLEMENTATION_TEST_FILE);

        var references = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.References, CONTRACT_TEST_FILE, "Greet(")
        );
        Locations(references).Should().Contain(CONSUMER_TEST_FILE);
        Locations(references).Should().NotContain(OTHER_GREETER_TEST_FILE);

        var hover = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Hover, CONSUMER_TEST_FILE, "Greet(")
        );
        hover.Should().Contain("Greet").And.NotContain("```");

        var callers = Lines(
            await workspace.CallAsync(
                await workspace.AtAsync(LspAction.Callers, CONTRACT_TEST_FILE, "Greet(")
            )
        );
        callers.Should().HaveCount(2);
        callers[0].Should().StartWith(CONSUMER_TEST_FILE + ":");
        callers[1].Should().MatchRegex(@"^  calls \d+:\d+$");

        // A returned symbol name resolves back to its declaration
        var resolved = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Definition, Symbol = SymbolName(callers[0]) }
        );
        resolved.Should().HaveSingleLocation(CONSUMER_TEST_FILE);

        var withContext = Lines(
            await workspace.CallAsync(
                new LspRequest
                {
                    Action = LspAction.References,
                    Symbol = "IGreeter.Greet",
                    Context = true,
                }
            )
        );
        var consumer = Array.IndexOf(withContext, CONSUMER_TEST_FILE);
        consumer.Should().BeGreaterThanOrEqualTo(0);
        withContext[consumer + 1].Should().Contain("greeter.Greet(");

        var subtypes = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Subtypes, CONTRACT_TEST_FILE, "IGreeter")
        );
        Lines(subtypes).Select(FileOf).Should().Equal(IMPLEMENTATION_TEST_FILE);

        var symbols = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Symbols, Query = "IGreeter" }
        );
        Lines(symbols).Should().Contain(line => line.Contains(" interface IGreeter"));

        var documentSymbols = Lines(
                await workspace.CallAsync(
                    new LspRequest { Action = LspAction.Symbols, File = CONTRACT_TEST_FILE }
                )
            )
            .Select(SymbolName)
            .ToArray();
        documentSymbols.Should().Contain("IGreeter");
        documentSymbols
            .Should()
            .Contain(name => name.StartsWith("Greet(", StringComparison.Ordinal));

        var text = await workspace.ReadFileAsync(PROBLEMS_TEST_FILE);
        await workspace.WriteFileAsync(
            PROBLEMS_TEST_FILE,
            "using System.Collections.Generic;\n" + text
        );

        var refreshed = await DiagnosticsAsync(workspace);
        refreshed.Should().NotContain(item => item.Code == "CS0246");
        refreshed.Should().Contain(item => item.Code == "CS8603");

        (await workspace.StopAsync()).Should().Be(0);
    }
}
