// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using AwesomeAssertions.Primitives;
using static RoslynBridge.Tests.Assertions.ResultLines;

namespace RoslynBridge.Tests.Assertions;

[CustomAssertions]
internal static class ResponseTextAssertionsExtensions
{
    extension(StringAssertions assertions)
    {
        public AndConstraint<StringAssertions> BeApplied() => assertions.StartWith("applied:");

        public AndConstraint<StringAssertions> HaveSingleLocation(string file)
        {
            assertions
                .CurrentAssertionChain.ForCondition(
                    assertions.Subject is not null && IsSingleLocation(assertions.Subject, file)
                )
                .FailWith(
                    "Expected {context:response} to have the single location {0}, but found {1}",
                    file,
                    assertions.Subject
                );
            return new AndConstraint<StringAssertions>(assertions);
        }
    }
}
