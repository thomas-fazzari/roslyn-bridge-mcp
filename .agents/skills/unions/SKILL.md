---
name: unions
description: Load before you add or change a type that is one of several outcomes or states, a closed record hierarchy, an enum with per-kind data, or a switch over one of them.
---

# Unions and closed records

Pick the first rule that fits when you model a fixed set of alternatives:

| Situation                                                                            | Representation                       |
| ------------------------------------------------------------------------------------ | ------------------------------------ |
| No case carries data                                                                 | `enum`                               |
| Other assemblies must add cases                                                      | Open interface or abstract class     |
| Values travel as `object`, dispatch by runtime type or live in a `volatile` field    | `closed record` hierarchy            |
| A case is external, a primitive, or shared across sets                               | `readonly union`                     |
| Every case has the same field, or the base gives defaults that cases override        | `closed record` hierarchy            |
| Persisted or wire JSON with several object shapes                                    | `closed record` with a discriminator |
| A method returns one of several outcomes, or a type represents one of several states | `readonly union`                     |

Keep `T?` when `null` has one clear meaning. Never pair an enum or a `bool` with a nullable field that only some of its values use.

## Declarations

- Mark a union `readonly union`. Declare each case as its own `sealed record` beside it. Give a case without data a private constructor and a static `Instance` property.
- Seal every leaf of a `closed record` hierarchy, or mark an intermediate subgroup `closed`. Never write `closed abstract`.
- Give a union a member only for a value that each case computes differently, such as `LocationFile.Text`. For a member that only reads the same field from every case, use a `closed record` with the field on the base, such as `FileOperation.Path`.

## Exhaustiveness

- Use `switch` expressions over unions, closed hierarchies and our enums. Do not write `switch` statements over them.
- Never write `_`, `var` or `default` over a closed set we own. List ignored cases with `or`, or use `if (value is Case x)` when only one case matters.
- After you add or change a union or a closed hierarchy, delete one arm, confirm that the build fails with `CS8509`, then restore the arm.

## Union pitfalls

- A union has no `==`. Its built-in `Equals` compares the case contents by value. Never write `Equals`, `GetHashCode` or `==` by hand. Use `.Equals`, or `Nullable.Equals` for `T?`.
- A union never equals a bare case. Cast the expected value in an assertion: `.Be((EditStep)CommandStep.Instance)`.
- A boxed union does not match its case types. `OfType<Case>()` on a sequence of unions returns nothing (`CA2021`). Match with `is` in a lambda instead.
- `default(TUnion)` matches no case, and a `switch` over it throws `SwitchExpressionException`. Reject it where it enters, never with `_`.
- `ToString` returns the name of the union type. Pass `.Value` or a member such as `Text` to logs.
- C# applies one union conversion at a time. Cast a case to its union before it becomes a `Result<TUnion>`: `(SymbolTarget)new NamedSymbol(name, file)`. In `Map`, name the union: `.Map<DocumentOperation>(...)`.

## Examples in this repository

```csharp
// Outcome union (EditOutcome.cs)
internal readonly union EditOutcome(WrittenEdit, EditRejected, EditFailure);

// State union that replaces an enum with nullable fields (EditStep.cs)
internal sealed record WriteStep(FileOperation Operation);
internal sealed record CleanupStep(string Path);
internal readonly union EditStep(WriteStep, CleanupStep, CommandStep, SynchronizeStep);

// Closed hierarchy for a field that every case has (EditResults.cs)
internal closed record FileOperation(string Path);
internal sealed record FileChanged(string Path) : FileOperation(Path);
internal sealed record FileRenamed(string OldPath, string Path) : FileOperation(Path);

// Closed hierarchy for a value in a volatile field (RoslynSession.cs)
internal closed record SessionState;
```
