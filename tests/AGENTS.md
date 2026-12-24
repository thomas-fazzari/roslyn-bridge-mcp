# Roslyn Bridge test guidelines

## What to test

- Write very few tests. Add one only when its failure would reveal broken behavior, and never to test wiring.
- For a bug fix, add a regression test that fails before the fix.
- Test through a tool call, never through its internals. Keep one test per distinct failure mode, and never test the same behavior at two levels.
- Assert error codes and result lines, never message wording.
- Wait for an effect the test can observe, never with sleeps or delays.
- Integration tests run the real Roslyn server on temporary copies of the fixtures. Never run them against a real project.

## How to write it

- Move a fake or a payload builder to `Fakes` when a second test file needs it, and name it after its subject. No general `TestExtensions` class.
- Describe a scenario with a small table, as `FakeSymbolServer.With` does, instead of a `switch` over LSP methods.
- Assert on a call that throws through a local function at the end of the test, after an explicit `return;`.
