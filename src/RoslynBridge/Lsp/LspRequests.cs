// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Lsp.Protocol;

namespace RoslynBridge.Lsp;

/// <summary>
/// The LSP requests of the tools, with typed answers.
/// </summary>
internal static class LspRequests
{
    extension(RoslynConnection connection)
    {
        public bool SupportsFileRename =>
            connection
                .Capabilities?.Member("workspace")
                ?.Member("fileOperations")
                ?.Member("willRename")
                is not null;

        public Task<Result<LspLocation[]>> DefinitionAsync(
            DocumentPosition position,
            CancellationToken cancellationToken
        ) =>
            connection.LocationsAsync(
                LspMethods.TEXT_DOCUMENT_DEFINITION,
                LspParameters.At(position),
                cancellationToken
            );

        public Task<Result<LspLocation[]>> TypeDefinitionAsync(
            DocumentPosition position,
            CancellationToken cancellationToken
        ) =>
            connection.LocationsAsync(
                LspMethods.TEXT_DOCUMENT_TYPE_DEFINITION,
                LspParameters.At(position),
                cancellationToken
            );

        public Task<Result<LspLocation[]>> ImplementationAsync(
            DocumentPosition position,
            CancellationToken cancellationToken
        ) =>
            connection.LocationsAsync(
                LspMethods.TEXT_DOCUMENT_IMPLEMENTATION,
                LspParameters.At(position),
                cancellationToken
            );

        public Task<Result<LspLocation[]>> ReferencesAsync(
            DocumentPosition position,
            bool includeDeclaration,
            CancellationToken cancellationToken
        )
        {
            var parameters = LspParameters.At(position);
            parameters["context"] = new JsonObject { ["includeDeclaration"] = includeDeclaration };
            return connection.ArrayAsync<LspLocation>(
                LspMethods.TEXT_DOCUMENT_REFERENCES,
                parameters,
                cancellationToken
            );
        }

        public Task<Result<LspHighlight[]>> DocumentHighlightsAsync(
            DocumentPosition position,
            CancellationToken cancellationToken
        ) =>
            connection.ArrayAsync<LspHighlight>(
                LspMethods.TEXT_DOCUMENT_DOCUMENT_HIGHLIGHT,
                LspParameters.At(position),
                cancellationToken
            );

        /// <summary>
        /// Accepts markup, a marked string or an array. Empty when Roslyn has nothing to show.
        /// </summary>
        public async Task<Result<string>> HoverAsync(
            DocumentPosition position,
            CancellationToken cancellationToken
        ) =>
            (
                await connection.RequestAsync<JsonElement?>(
                    LspMethods.TEXT_DOCUMENT_HOVER,
                    LspParameters.At(position),
                    cancellationToken
                )
            ).Map(LspAnswers.ReadHover);

        public Task<Result<LspSymbol[]>> DocumentSymbolsAsync(
            string uri,
            CancellationToken cancellationToken
        ) =>
            connection.ArrayAsync<LspSymbol>(
                LspMethods.TEXT_DOCUMENT_DOCUMENT_SYMBOL,
                LspParameters.Document(uri),
                cancellationToken
            );

        public Task<Result<LspSymbol[]>> WorkspaceSymbolsAsync(
            string query,
            CancellationToken cancellationToken
        ) =>
            connection.ArrayAsync<LspSymbol>(
                LspMethods.WORKSPACE_SYMBOL,
                new JsonObject { ["query"] = query },
                cancellationToken
            );

        public Task<Result<HierarchyItem[]>> PrepareCallHierarchyAsync(
            DocumentPosition position,
            CancellationToken cancellationToken
        ) =>
            connection.HierarchyAsync(
                LspMethods.TEXT_DOCUMENT_PREPARE_CALL_HIERARCHY,
                LspParameters.At(position),
                cancellationToken
            );

        public Task<Result<HierarchyItem[]>> PrepareTypeHierarchyAsync(
            DocumentPosition position,
            CancellationToken cancellationToken
        ) =>
            connection.HierarchyAsync(
                LspMethods.TEXT_DOCUMENT_PREPARE_TYPE_HIERARCHY,
                LspParameters.At(position),
                cancellationToken
            );

        public Task<Result<LspIncomingCall[]>> IncomingCallsAsync(
            HierarchyItem item,
            CancellationToken cancellationToken
        ) =>
            connection.ArrayAsync<LspIncomingCall>(
                LspMethods.CALL_HIERARCHY_INCOMING_CALLS,
                LspParameters.Item(item),
                cancellationToken
            );

        public Task<Result<LspOutgoingCall[]>> OutgoingCallsAsync(
            HierarchyItem item,
            CancellationToken cancellationToken
        ) =>
            connection.ArrayAsync<LspOutgoingCall>(
                LspMethods.CALL_HIERARCHY_OUTGOING_CALLS,
                LspParameters.Item(item),
                cancellationToken
            );

        public Task<Result<HierarchyItem[]>> SupertypesAsync(
            HierarchyItem item,
            CancellationToken cancellationToken
        ) =>
            connection.HierarchyAsync(
                LspMethods.TYPE_HIERARCHY_SUPERTYPES,
                LspParameters.Item(item),
                cancellationToken
            );

        public Task<Result<HierarchyItem[]>> SubtypesAsync(
            HierarchyItem item,
            CancellationToken cancellationToken
        ) =>
            connection.HierarchyAsync(
                LspMethods.TYPE_HIERARCHY_SUBTYPES,
                LspParameters.Item(item),
                cancellationToken
            );

        /// <summary>
        /// False when Roslyn cannot rename the symbol at the position.
        /// </summary>
        public async Task<Result<bool>> PrepareRenameAsync(
            DocumentPosition position,
            CancellationToken cancellationToken
        ) =>
            (
                await connection.RequestAsync<JsonElement?>(
                    LspMethods.TEXT_DOCUMENT_PREPARE_RENAME,
                    LspParameters.At(position),
                    cancellationToken
                )
            ).Map(prepared => prepared is { ValueKind: JsonValueKind.Object });

        /// <summary>
        /// Null when Roslyn returns no edit, both for a position without a symbol and for a name it rejects.
        /// </summary>
        public async Task<Result<WorkspaceEdit?>> RenameAsync(
            DocumentPosition position,
            string newName,
            CancellationToken cancellationToken
        )
        {
            var parameters = LspParameters.At(position);
            parameters["newName"] = newName;
            var renamed = await connection.RequestAsync<JsonElement?>(
                LspMethods.TEXT_DOCUMENT_RENAME,
                parameters,
                cancellationToken
            );
            if (renamed.IsError(out var error, out var answer))
                return error;

            return answer is null
                ? (WorkspaceEdit?)null
                : WorkspaceEdit.Parse(answer).Map<WorkspaceEdit?>(edit => edit);
        }

        public async Task<Result<WorkspaceEdit>> WillRenameFilesAsync(
            string oldUri,
            string newUri,
            CancellationToken cancellationToken
        )
        {
            var parameters = new JsonObject
            {
                ["files"] = new JsonArray(
                    new JsonObject { ["oldUri"] = oldUri, ["newUri"] = newUri }
                ),
            };
            var renamed = await connection.RequestAsync<JsonElement?>(
                LspMethods.WORKSPACE_WILL_RENAME_FILES,
                parameters,
                cancellationToken
            );
            return renamed.Bind(WorkspaceEdit.Parse);
        }

        public async Task<Result<LspCodeAction[]>> CodeActionsAsync(
            DocumentRange range,
            CancellationToken cancellationToken
        )
        {
            var parameters = LspParameters.In(range);
            // Roslyn computes the diagnostics in the range itself, so the context stays empty
            parameters["context"] = new JsonObject { ["diagnostics"] = new JsonArray() };
            var listed = await connection.RequestAsync<JsonElement[]>(
                LspMethods.TEXT_DOCUMENT_CODE_ACTION,
                parameters,
                cancellationToken
            );
            return listed.Map(LspCodeAction.ReadAll);
        }

        public async Task<Result<ResolvedCodeAction>> ResolveCodeActionAsync(
            LspCodeAction codeAction,
            CancellationToken cancellationToken
        )
        {
            var action = codeAction.Raw;
            var data = action.Member("data");
            if (codeAction.Scope is null && data is null)
                return LspAnswers.ReadResolvedCodeAction(action);

            var (method, parameters) = codeAction.Scope is { } scope
                ? (
                    LspMethods.CODE_ACTION_RESOLVE_FIX_ALL,
                    new JsonObject
                    {
                        ["title"] = action.Member("title")?.ToNode(),
                        ["data"] = data?.ToNode(),
                        ["scope"] = scope,
                    }
                )
                : (LspMethods.CODE_ACTION_RESOLVE, action.ToNode());
            return (
                await connection.RequestAsync<JsonElement?>(method, parameters, cancellationToken)
            ).Bind(LspAnswers.ReadResolvedCodeAction);
        }

        private async Task<Result<LspLocation[]>> LocationsAsync(
            string method,
            JsonObject parameters,
            CancellationToken cancellationToken
        ) =>
            (
                await connection.RequestAsync<JsonElement?>(method, parameters, cancellationToken)
            ).Bind(LspAnswers.ReadLocations);

        private async Task<Result<HierarchyItem[]>> HierarchyAsync(
            string method,
            JsonObject parameters,
            CancellationToken cancellationToken
        ) =>
            (
                await connection.RequestAsync<JsonElement[]>(method, parameters, cancellationToken)
            ).Bind(LspAnswers.ReadHierarchy);

        private async Task<Result<T[]>> ArrayAsync<T>(
            string method,
            JsonObject parameters,
            CancellationToken cancellationToken
        ) =>
            (await connection.RequestAsync<T[]>(method, parameters, cancellationToken)).Map(
                answer => answer ?? []
            );
    }
}
