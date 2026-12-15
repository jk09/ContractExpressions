# ContractCheck – source text of `Dbc.Def` clauses via `CallerArgumentExpression`

## 1. Metadata

| Field | Value |
| --- | --- |
| **Feature name** | Clause source text (`[CallerArgumentExpression]` on `Dbc.Def`/`Dbc.DefSetter`, `Dbc.Clauses<T>()`) |
| **Spec ID** | quill-harbor-r4t8mz |
| **Status** | Active |
| **Author** | Claude (Claude Code session for jk09) |
| **Owner** | jk09 |
| **Reviewers** | jk09 |
| **Created on** | 2026-12-15 21:05 +00:00 |
| **Last updated** | 2026-12-15 21:41 +00:00 |
| **Affected features** | `ContractCheck/Features/Definitions` (new overloads, source-text splitting, `Dbc.Clauses<T>()`, `ContractClauseInfo`); `ContractCheck/Features/Failures` (messages quote source text; no API change); `ContractCheck.Analyzers` (must still recognise the new overloads); `ContractCheck.CodeFixes` (generated calls must still bind) |
| **Target release** | ContractCheck 0.2.0 |
| **Related links** | ADR 0011 (loop contracts already use `CallerArgumentExpression`) |

## 2. Summary

- **Problem statement:** Failure messages and definition errors quote clauses as `ExpressionPrinter` rebuilds them from the expression tree. That text is close to the source but not the same: closure captures, casts, `checked` arithmetic, literals (`1e3`, `0x10`, `'a'`), named constants and comments come out different or are lost. The text a developer wrote is also not available to tools.
- **Desired outcome:** Every clause passed to `Dbc.Def`/`Dbc.DefSetter` (up to 8 per call) carries the exact source text the compiler captured with `[CallerArgumentExpression]`. Failure messages and definition errors quote it, and a public query returns it. `ExpressionPrinter` stays as the fallback.

## 3. Background and Context

- **Current behavior:** `ClauseCompiler` sets `CompiledClause.ContractText`/`ConditionText` from `ExpressionPrinter.Print`; `MemberSelector`/`DefinitionErrors` print the offending lambda the same way. The definitions are not exposed publicly.
- **Motivation:** Messages that match the source exactly can be searched for (grep) and are trusted by readers. Tools (docs generators, the `dbc-property-tests` skill, reports) can list contracts without reading the expression trees.
- **Language constraint:** a `[CallerArgumentExpression]` parameter must be optional, and an optional parameter cannot follow a `params` array. Putting it before the array would break every existing positional call (`Dbc.Def(sel, c1, c2)`). So the text comes in through **fixed-count overloads**: for each existing `Def`/`DefSetter` arity, overloads that take 1–8 clauses as ordinary parameters, followed by optional `[CallerArgumentExpression]` string parameters. C# overload resolution prefers a candidate that is applicable in its normal form over a `params` candidate that is applicable only in its expanded form. Existing calls with 1–8 clauses therefore bind to the new overloads without any source change. Calls with 0 or more than 8 clauses keep binding to the `params` overload.
- **Related issues or references:** `LoopContract.Invariant/Variant` (`ContractCheck/Features/Loops/LoopContract.cs`) already capture text this way.

## 4. Goals

- Goal 1: Clause and selector source text is captured with no change to call sites.
- Goal 2: `ContractViolationException.ContractText`/`ConditionText`, failure-handler arguments and definition-error messages quote the source text.
- Goal 3: A public, read-only `Dbc.Clauses<T>()` lists the defined clauses of an interface with their source text.

## 5. Non-Goals

- Non-goal 1: Removing `ExpressionPrinter`. It stays the fallback for `params` calls (0 or more than 8 clauses), for calls made through reflection or expression trees, and for callers that pass the string parameters explicitly as `null`.
- Non-goal 2: Changing what a definition accepts or rejects, or any analyzer diagnostic (CCK0001–CCK0009).
- Non-goal 3: Source text for `Dbc.Loop`/`LoopContract`, which already has it.
- Non-goal 4: Source generators or interceptors.

## 6. User Stories

- As a developer whose precondition fails, I want the message to show `Contract.Requires(amount > 0 && amount <= MaxDeposit)` exactly as I wrote it, so I can find it with a text search.
- As a tool author, I want `Dbc.Clauses<IAccount>()` to return each clause's member, kind and source text, so I can generate documentation or tests from the contracts.

## 7. Functional Requirements

1. **Overloads.** For every public `Dbc.Def` overload (33) and `Dbc.DefSetter` overload (16), add overloads taking k = 1…8 clauses of the same delegate type as ordinary parameters `contract1 … contractk`, followed by optional `[CallerArgumentExpression]` string parameters: `memberText` (for `member`) and `contract1Text … contractkText`. The existing `params` overloads stay unchanged. The new overloads are generated (script or T4 checked into the repo), not hand-written, and carry the same XML docs as their `params` counterpart plus `<param>` docs for the text parameters, which say "filled in by the compiler; do not pass".
2. **Binding.** Every existing call in the repository (samples, tests, docs snippets) compiles unchanged and, for 1–8 clauses, binds to a new overload. Generic type arguments are inferred as before.
3. **Text normalisation.** A captured text is trimmed, and every run of whitespace outside string and character literals becomes one space. Comments (`//…`, `/*…*/`) are removed. Nothing else changes.
4. **Splitting.** From a clause's lambda text the runtime takes the body: the text after the top-level `=>`, without a surrounding `{ … ; }` block of one statement. The result becomes `ContractText`, e.g. `Contract.Requires(x.Count > 0)`. If the body is a call `Contract.M(...)` or `Contract.M<…>(...)`, possibly namespace-qualified, its first top-level argument becomes `ConditionText`. A small tokenizer does this. It respects parentheses, brackets, braces, generic angle brackets in the call head, and string literals: regular, verbatim, interpolated with nested holes, and raw. It also respects character literals.
5. **Fallback.** If a text is missing, empty, or cannot be split (no top-level `=>`, or the body is not a `Contract.*` call although the tree is), that clause uses `ExpressionPrinter` text for both properties. Splitting never throws.
6. **Failure messages.** `CompiledClause.ContractText`/`ConditionText`, and so `ContractViolationException`, `ContractFailedEventArgs.Condition`, `Contract.ContractFailed` handlers and `Exception.Data[ClauseKey]`, use the source text when it is available.
7. **Definition errors.** When a `Def` call is rejected, the `InvalidOperationException` message quotes the source text of the offending selector or clause (body as in requirement 4), when it has one. The reason after the dash stays the same. A sub-expression that the error points into (`ClauseCompiler`'s `{at}: reason`) keeps `ExpressionPrinter` text.
8. **Interface-invariant form.** In the invariant form (`Dbc.Def((IFoo x) => Contract.Invariant(...), …)`) the `member` text is itself an invariant clause's text and is used as such.
9. **Public query.** `public static IReadOnlyList<ContractClauseInfo> Dbc.Clauses<T>() where T : class` returns, for interface `T`, first the interface invariants and then the clauses of each member, in definition order. Members are ordered by the order of their first definition. Before reading the registry, it runs `T`'s contract class (`[ContractClass]`) once, the same way `Dbc.Make` does, so the result does not depend on whether a proxy was made. Inherited clauses (from base interfaces) are included, after `T`'s own, each with its declaring interface.
10. **`ContractClauseInfo`.** A public sealed record with `Type Interface`, `MemberInfo? Member` (`null` for interface invariants, the `PropertyInfo` for property getters and setters, else the `MethodInfo`), `bool IsSetter`, `ContractFailureKind Kind`, `Type? ExceptionType`, `string ContractText`, `string ConditionText`, and `bool IsSourceText` (true when the text came from `CallerArgumentExpression`, false when `ExpressionPrinter` produced it).
11. **Analyzer and code fix.** `ContractDefinitionAnalyzer` reports exactly the same diagnostics on the same locations for calls that now bind to the new overloads. It must not treat the `…Text` string parameters as clauses. `DefineContractsFullCodeFix` and any generated `Dbc.Def` code still compile.

## 8. Non-Functional Requirements

- Performance: splitting runs once per clause at definition time. It does not change checking cost per call.
- Reliability: definitions stay all-or-nothing. A text that cannot be split never makes a definition fail.
- Security: none.
- Accessibility: n/a.
- Compatibility: source compatible with every existing call. Binary compatible, because the existing `params` overloads remain. Works on net8.0–net10.0. `CallerArgumentExpressionAttribute` exists in all of them and needs C# 10 or later at the call site (default for those TFMs). Callers on older language versions get no text and fall back as in requirement 5.

## 9. UX / UI Notes

- User flow: nothing to opt into. IntelliSense shows the new overloads. Their `…Text` parameters are documented as compiler-filled.
- Visual considerations: messages look as they do now, but with the user's own spelling, e.g. `Precondition failed: Contract.Requires(amount > 0, "amount must be positive")`.
- Edge cases: multi-line lambdas (collapsed whitespace), comments inside clauses (removed), string literals containing `=>`, `,`, `)` or comment markers (untouched), clauses passed as variables (`Dbc.Def(sel, myClause)` captures `myClause`, which cannot be split, so the fallback is used), explicitly passed text arguments (used as given and split; `null` means fallback).

## 10. Technical Notes

- Proposed approach: a generator script (`ContractCheck/Features/Definitions/Generated/` + a PowerShell 7 or `dotnet run` file under `.claude/scripts/` or `tools/`) emits `Dbc.Def.Texts.g.cs` and `Dbc.DefSetter.Texts.g.cs`. Each new overload forwards to `ContractDefinitions.Define(member, [c1…ck], setter, memberText, [t1…tk])`. A new internal `SourceText` class handles normalisation, tokenising and splitting. `ClauseCompiler.Compile` takes an optional `SourceText` and sets the texts, with fallback. `CompiledClause` gains `IsSourceText`. `ContractRegistry` records the member order so `Dbc.Clauses<T>()` can return clauses in definition order.
- Dependencies: none new.
- Risks / unknowns: about 390 more public overloads make the assembly bigger and IntelliSense lists longer. Overload resolution with lambdas whose types are inferred from the first argument must stay unambiguous. Tests cover each arity with both `void` and value-returning members. The analyzer may index arguments by parameter position and needs a review for that.
- Open questions: none (max clauses = 8, public query = `Dbc.Clauses<T>()`, text = body split into contract/condition, as agreed with jk09).

## 11. Acceptance Criteria

- [x] All existing tests pass and every existing `Dbc.Def`/`DefSetter` call compiles unchanged.
- [x] For each clause count 1…8, a `Def` call binds to the fixed-count overload and its failure message quotes the source text. A call with 9 clauses uses the `params` overload with `ExpressionPrinter` text (a test asserts both).
- [x] A failing precondition written with a named constant, a hex literal and a comment reports `ContractText`/`ConditionText` exactly as written, minus the comment and with whitespace collapsed.
- [x] `ConditionText` is the first argument for `Requires`, `Requires<TException>`, `Ensures`, `EnsuresOnThrow<TException>`, `Invariant`, `Assert` and `Assume`, including when a message argument follows and when the condition contains strings with `,`, `)` or `=>`.
- [x] Multi-line clauses and clauses with block bodies (`x => { Contract.Requires(...); }`) are normalised and split correctly. (Block bodies can't be expression trees, so that part does not apply; see §14.)
- [x] A clause passed as a variable, and a text passed explicitly as `null`, fall back to `ExpressionPrinter` text with `IsSourceText == false`.
- [x] A rejected definition's `InvalidOperationException` quotes the source text of the offending selector or clause.
- [x] `Dbc.Clauses<T>()` returns invariants, then member clauses in definition order, including inherited ones, with correct `Member`, `IsSetter`, `Kind`, `ExceptionType` and texts. It works before any `Dbc.Make<T>` call.
- [x] The analyzer reports the same diagnostics at the same locations for the new overloads (existing analyzer tests pass, plus one test with 1, one with 8 and one with 9 clauses).
- [x] The generated files are reproducible: running the generator again gives no diff.
- [x] Definitions feature README, `docs/features.md` and a new ADR document the decision (fixed-count overloads instead of a breaking change).

## 12. Testing / Verification

- Manual test plan: run a sample with a failing contract and read the message.
- Automated test coverage: new `SourceTextTests` (normalising and splitting, including the tokenizer edge cases), `CallerArgumentTextTests` (binding for 1…9 clauses, `Def` and `DefSetter`, invariant form, fallback), `ClausesQueryTests`, and analyzer tests for the new overloads.
- Regression considerations: `ExpressionPrinterTests` stay unchanged. Existing failure-message assertions that compare exact text may change from printer text to source text; each such change is checked to be the source as written.

## 13. Rollout / Follow-up

- Rollout plan: ships in 0.2.0, no flag (purely additive).
- Follow-up work: the `dbc-property-tests` skill could read `Dbc.Clauses<T>()`. Consider an analyzer info diagnostic for calls with more than 8 clauses (no source text).

## 14. Changes during implementation

- **Overload count.** The library has 47 `params` overloads (32 `Def`: 0–15 parameters, `void` and value-returning; 15 `DefSetter`: 0–14 index parameters), not 49, so the generator adds 376 overloads (47 × 8).
- **No 0-clause overload.** A `Def(member, string? memberText = null)` overload makes `Dbc.Def(sel, [c1, c2])` ambiguous, because a collection expression converts to `string` as well as to the `params` array. So an interface invariant defined alone, `Dbc.Def((IFoo x) => Contract.Invariant(...))`, still binds to `params` and gets `ExpressionPrinter` text. With two or more invariants in one call, all of them get source text.
- **Block bodies dropped.** A statement lambda cannot become an expression tree (CS0834), so a clause is never `x => { ...; }`. The splitter does not handle blocks, and the criterion about them does not apply.
- **Normalisation.** Besides collapsing whitespace and removing comments, it drops the space right after `(`/`[` and before `)`/`]`/`,`/`;`, so a multi-line clause or a removed comment does not leave `Requires( x` or `a )`.
- **Call forms.** Under `using static System.Diagnostics.Contracts.Contract`, a body like `Requires(...)` is split too. The body must call the method the expression tree calls.
- **Definition errors** quote the whole lambda as written, e.g. `(IFoo x, int a) => Console.WriteLine(a)`, not just its body, because the messages already showed the whole lambda (as printed text).
- **`Dbc.Clauses<T>()` order:** for each interface, invariants first, then the clauses grouped by member, members in the order of their first definition. Inherited interfaces come nearest first. When contract inheritance is off for `T`, only `T`'s own clauses are listed. `Dbc.Clauses<T>()` lives in Enforcement, beside `Dbc.Make`, because it loads contract classes as `Make` does. `ContractClauseInfo` lives in Definitions.
- **Generator:** a .NET 10 file-based app, `tools/GenerateDefTextOverloads.cs` (`dotnet run tools/GenerateDefTextOverloads.cs`). It reads the `params` overloads and their XML docs and writes `Dbc.Def.Texts.g.cs` and `Dbc.DefSetter.Texts.g.cs`. Running it twice gives the same output.
- **Existing tests:** three expectations changed from printed text to the source as written: `int.MinValue` instead of `-2147483648`, and `xs!.Length` instead of `xs.Length`.
