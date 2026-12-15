# ContractCheck – inline contracts in method bodies (`Dbc.Requires`, `Dbc.Ensures`, …)

## 1. Metadata

| Field | Value |
| --- | --- |
| **Feature name** | Inline contracts with flow-analysis and caller attributes |
| **Spec ID** | birch-signal-t6m4wd |
| **Status** | Active |
| **Author** | Claude (Claude Code session for jk09) |
| **Owner** | jk09 |
| **Reviewers** | jk09 |
| **Created on** | 2026-12-15 22:00 +00:00 |
| **Last updated** | 2026-12-15 21:56 +00:00 |
| **Affected features** | `ContractCheck/Features/Inline` (new); `ContractCheck/Features/Definitions` (`CompiledClause.FailureKindOf` extracted for reuse); `ContractCheck/Features/Failures` (reports inline failures, no API change); `ContractCheck/Features/Enforcement` (checking level, no API change); `ContractCheck.Analyzers` (CCK0007 points to the new API) |
| **Target release** | ContractCheck 0.2.0 |
| **Related links** | Design doc "Design by Contract: Program Verification in Eiffel, C# and F#": §5.2 *Preconditions: guard clauses and throw helpers*, §5.5 *Nullable reference types*, §5.6 *Assertions*, §5.9 *A small contract library for C#*; spec quill-harbor-r4t8mz |

## 2. Summary

- **Problem statement:** ContractCheck checks contracts only at interface boundaries, through `Dbc.Make` proxies. Inside a method body (a concrete class, a private helper, a struct) the only options are hand-written `if`/`throw` guards or `Debug.Assert`. Calling `Contract.Requires` there terminates the process (CCK0007). The design doc's §5.9 library shows the missing piece. `[DoesNotReturnIf(false)]` tells nullable analysis that the condition holds after the call. `[CallerArgumentExpression]` and `[CallerMemberName]` name the failing condition and its method. `[Conditional]` removes checks from builds that don't define a symbol.
- **Desired outcome:** `Dbc.Requires/Requires<TException>/Ensures/Ensuring/Assert/Assume/Invariant` for method bodies. They report failures exactly like proxy contracts (`Contract.ContractFailed`, then `ContractViolationException` or `TException`), follow `Dbc.CheckingLevel`, and carry the flow and caller attributes.

## 3. Background and Context

- **Current behavior:** CCK0007 tells users to "use an if/throw guard". `Dbc.Loop` already records `[CallerMemberName]`, file and line and reports through `FailureReporter`. Its failures have kind `Invariant` and no interface.
- **Motivation:** One reporting path, one checking-level switch and one exception type for every contract in a codebase, whether it sits on an interface, in a loop or inline. Nullable flow analysis treats `Dbc.Requires(x is not null)` like an `if`/`throw`.
- **Related issues or references:** `Debug.Assert` is `[Conditional("DEBUG")]` with `[DoesNotReturnIf(false)]`, the precedent for combining the two attributes.

## 4. Goals

- Goal 1: Inline pre- and postconditions, assertions, assumptions and invariants with the same failure behaviour as proxy contracts.
- Goal 2: Flow-analysis attributes, so nullable analysis and definite assignment learn from the checks.
- Goal 3: Checks other than preconditions can be compiled out per build, as in Eiffel and the design doc.

## 5. Non-Goals

- Non-goal 1: Automatic old values or `Result` inline. `Dbc.Ensuring` takes the result, and old values are ordinary locals.
- Non-goal 2: Inheriting or registering inline contracts. They aren't part of any interface and `Dbc.Clauses<T>()` doesn't list them.
- Non-goal 3: Making checks free when off. Arguments are evaluated unless the call is compiled away (`[Conditional]`), as with any method.

## 6. User Stories

- As a developer, I want `Dbc.Requires(order is not null)` at the top of a method to report a precondition failure naming the condition and the method, and the compiler to treat `order` as non-null afterwards.
- As a developer, I want `Dbc.Ensures`/`Assert`/`Invariant` to disappear from builds that don't define `CONTRACTS_FULL`, like the CodeContracts calls they replace.

## 7. Functional Requirements

1. **API** (`public static partial class Dbc`, feature folder `Inline`):
   - `Requires([DoesNotReturnIf(false)] bool condition, string? userMessage = null, [CallerArgumentExpression(nameof(condition))] string conditionText = "", [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)`. Not conditional.
   - `Requires<TException>(...)`, same parameters, `where TException : Exception`. Not conditional. Always throws `TException` on failure, built by `TypedExceptionFactory` as `Contract.Requires<TException>` clauses are. A `TException` that cannot be built throws `InvalidOperationException` naming the reason.
   - `Ensures`, `Assert`, `Assume` and `Invariant`, same parameters as `Requires`, each `[Conditional("CONTRACTS_FULL")]`.
   - `T Ensuring<T>(T result, Func<T, bool> postcondition, string? userMessage = null, [CallerArgumentExpression(nameof(postcondition))] string conditionText = "", member/file/line)`. Not conditional, because it returns a value. It checks `postcondition(result)` and returns `result`.
2. **Kinds:** `Precondition` for `Requires` and `Requires<TException>`, `Postcondition` for `Ensures` and `Ensuring`, `Assert`, `Assume`, and `Invariant`.
3. **Checking level:** a check runs only when `Dbc.CheckingLevel` includes its kind, using the same table as proxy clauses (`CheckingLevels.Includes`). Below that level `Ensuring` does not call the postcondition.
4. **Reporting** goes through `FailureReporter.Report`: `Contract.ContractFailed` first, and a handler's `SetHandled()` lets the call return. Then `ContractViolationException` with `Kind`, `Condition` = condition text, `UserMessage`, `ContractText` = `Dbc.<Method>(<condition>)`, `Method` = `member`, `InterfaceType`/`Member` = null, and a message ending `(in <member>, <file name>:<line>)`. `Requires<TException>` throws `TException` with the same message.
5. **Flow attributes:** `condition` carries `[DoesNotReturnIf(false)]` on all five `bool` methods. After `Dbc.Requires(s is not null)` the compiler treats `s` as non-null with no warning.
6. **Analyzer:** the CCK0007 message (a `Contract.*` call outside a `Dbc.Def` clause terminates the process) suggests `Dbc.Requires/Ensures/Assert/Invariant` as the replacement. The rule and its location don't change.
7. **Text:** `conditionText` is whitespace-normalised like clause source text (`SourceText.Normalize`). When it is empty (a caller passed it explicitly), the message says `(condition)`.

## 8. Non-Functional Requirements

- Performance: a passing check costs one level lookup and one branch. Nothing is allocated unless the check fails. `Ensuring` allocates its lambda, as noted in the design doc.
- Reliability: the methods never throw except for a reported failure.
- Compatibility: net8.0–net10.0. No new dependencies.

## 9. UX / UI Notes

- Message example: `Precondition failed: amount > 0  must be positive (in Withdraw, Account.cs:42)`.
- Edge cases: a `[Conditional]` call in a file without `CONTRACTS_FULL` disappears, arguments included, exactly like `Debug.Assert` in Release. The README says so next to the `Contract.*` caveat.

## 10. Technical Notes

- Proposed approach: a new feature folder `ContractCheck/Features/Inline/` with `Dbc.Inline.cs` (the API) and an internal `InlineContracts.Fail(kind, …)` that builds the `ContractFailure`. Reuse `CheckingLevels`, `FailureReporter`, `TypedExceptionFactory` and `SourceText.Normalize`.
- Dependencies: Failures, Enforcement (checking level), Definitions (`SourceText`, `ClauseKind`).
- Risks / unknowns: name clash. `Dbc.Requires` and `Contract.Requires` read alike, but they are different classes, so no ambiguity arises.
- Open questions: none.

## 11. Acceptance Criteria

- [x] Each method reports its kind, condition text, user message, method, file name and line through `Contract.ContractFailed` and `ContractViolationException`. A handler's `SetHandled()` lets the call continue.
- [x] `Requires<ArgumentOutOfRangeException>` throws that type with the message. An unconstructible `TException` gives `InvalidOperationException`.
- [x] `Ensuring` returns its argument, and reports a failing postcondition with the lambda's text.
- [x] At each `ContractCheckingLevel` exactly the kinds that the level includes are checked, and `Ensuring` doesn't call its postcondition when Postconditions are off.
- [x] A test compiled without `CONTRACTS_FULL` shows `Ensures`, `Assert`, `Assume` and `Invariant` removed (their argument isn't evaluated), while `Requires` stays.
- [x] An analyzer-harness test shows `Dbc.Requires(s is not null); s.Length` compiles without a nullable warning, and that a missing `Dbc.Requires` gives CS8602.
- [x] The CCK0007 message names the `Dbc.*` replacements.
- [x] Feature README `Inline`, `docs/features.md`, the root README and an ADR (conditional compilation of non-preconditions) are written.

## 12. Testing / Verification

- Automated test coverage: `InlineContractTests` (kinds, messages, handlers, typed exceptions, `Ensuring`), `InlineCheckingLevelTests`, `InlineConditionalTests` (a file without `CONTRACTS_FULL`), and analyzer-harness tests for flow analysis and CCK0007.
- Regression considerations: CCK0007 tests assert message fragments. Update only the fragments that change.

## 13. Rollout / Follow-up

- Rollout plan: ships in 0.2.0, additive, no flag.
- Follow-up work: a code fix that rewrites `Contract.Requires(...)` in ordinary code to `Dbc.Requires(...)`.

## 14. Changes during implementation

- `Ensuring` is evaluated only when the level includes postconditions, but `Requires`/`Ensures`/… cannot skip evaluating their `bool` argument (it is evaluated before the call); the level only decides whether a false value is reported.
- `CompiledClause.FailureKindOf(ClauseKind)` was extracted so inline contracts share the clause-kind → failure-kind mapping.
- The nullable-annotation audit of the library's own API (a separate item the user picked) found no place where flow attributes would replace a `!` or a manual check: there are no `Try*` methods, throw helpers or nullable out parameters with a success flag. Nothing was changed for it; the flow attributes landed here, on the inline API.
