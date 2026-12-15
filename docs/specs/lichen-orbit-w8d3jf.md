# ContractCheck – implementation invariants with `[ContractInvariantMethod]`

## 1. Metadata

| Field | Value |
| --- | --- |
| **Feature name** | `[ContractInvariantMethod]` on implementation classes, checked by `Dbc.Make` proxies |
| **Spec ID** | lichen-orbit-w8d3jf |
| **Status** | Active |
| **Author** | Claude (Claude Code session for jk09) |
| **Owner** | jk09 |
| **Reviewers** | jk09 |
| **Created on** | 2026-12-15 22:40 +00:00 |
| **Last updated** | 2026-12-15 22:17 +00:00 |
| **Affected features** | `ContractCheck/Features/Enforcement` (finds and runs invariant methods); `ContractCheck/Features/Inline` (failures inside them carry the proxy context); `ContractCheck.Analyzers` (CCK0011 for invalid invariant methods; CCK0006 now also covers `[ContractInvariantMethod]`); `ContractCheck.Samples` (`NonNullStack` gets an invariant method) |
| **Target release** | ContractCheck 0.2.0 |
| **Related links** | Design doc §5.1 (Code Contracts' `[ContractInvariantMethod]`), §3.5 *Class invariants*, §5.4 (`CheckInvariant()` pattern), §4.8 *Invariants and inheritance*; specs birch-signal-t6m4wd (inline `Dbc.Invariant`), fennel-quarry-z3h8pk |

## 2. Summary

- **Problem statement:** Interface invariants (`Dbc.Def((IFoo x) => Contract.Invariant(...))`) can only talk about what the interface exposes. Eiffel's class invariants, and Code Contracts' `[ContractInvariantMethod] void ObjectInvariant()`, constrain an implementation's private state too (`_count <= _items.Length`). ContractCheck has no place for them. The design doc's §5.4 workaround is a hand-called `CheckInvariant()` after every mutating method.
- **Desired outcome:** A class implementing a proxied interface declares `[ContractInvariantMethod] private void ObjectInvariant() { Dbc.Invariant(_count >= 0); … }`. `Dbc.Make` proxies run it whenever they check interface invariants: at creation and after every non-pure member, including when an async member's task completes.

## 3. Background and Context

- **Current behavior:** `System.Diagnostics.Contracts.ContractInvariantMethodAttribute` exists in the BCL, `[Conditional("CONTRACTS_FULL")]`, but ContractCheck ignores it. `Contract.Invariant` in a method body terminates the process (CCK0007). The inline `Dbc.Invariant` (spec birch-signal-t6m4wd) reports instead.
- **Motivation:** Code Contracts users migrating keep their invariant methods (with `Contract.Invariant` → `Dbc.Invariant`). Implementations get Eiffel-style class invariants checked at the same points as interface invariants, without hand-written calls.

## 4. Goals

- Goal 1: Run the target's `[ContractInvariantMethod]` methods, base classes first, wherever the proxy checks interface invariants.
- Goal 2: Report a failure inside one as an `Invariant` failure of the proxied interface and member, naming the invariant method and its source line.
- Goal 3: Reject invalid invariant methods at `Dbc.Make` and at compile time (CCK0011).

## 5. Non-Goals

- Non-goal 1: Checking invariant methods of objects that aren't behind a `Dbc.Make` proxy. Call the method yourself, or use `Dbc.Invariant` inline.
- Non-goal 2: Running `Contract.Invariant` calls inside the method. Those need the retired rewriter; CCK0007 already says so and suggests `Dbc.Invariant`.
- Non-goal 3: Invariant methods on contract classes (`[ContractClassFor]`). Interface invariants already have `Dbc.Def`.

## 6. User Stories

- As a developer, I want my `BoundedStack<T>`'s `ObjectInvariant()` checked after every `Push`/`Pop` through the proxy, without calling it myself.
- As a developer migrating from Code Contracts, I want my `[ContractInvariantMethod]` methods to work after replacing `Contract.Invariant` with `Dbc.Invariant`.

## 7. Functional Requirements

1. **Discovery:** the instance methods marked `[ContractInvariantMethod]` on the target's runtime type and its base classes, of any accessibility, base class first and then in declaration (metadata) order. The result is cached per type.
2. **Validity:** an invariant method returns `void`, has no parameters, isn't generic and isn't static. Otherwise `Dbc.Make` throws `InvalidOperationException("Invalid contract invariant method {Type}.{Method}: {reason}.")`, which is the CodeContracts rule. CCK0011 (error) reports the same at the method, with the same reason.
3. **When:** wherever interface invariants are checked. That is after `Dbc.Make` creates the proxy (before it returns), and after every member that isn't `[Pure]` and isn't a property getter, once it returns normally. For `Task`/`ValueTask` members it runs when the task succeeds. It runs after the interface invariants, and even when the interface has no contracts.
4. **Not when:** the checking level excludes invariants (anything below `Full`), `[ContractOption("runtime", "checking", false)]` applies to the interface or member, or the member threw.
5. **Reporting:** `Dbc.Invariant` failures inside an invariant method carry `InterfaceType` and `Member` = the proxied call (null `Member` at creation), and `Method` = the member's name (`.ctor` at creation, as for interface invariants). The message ends with `(in {InvariantMethod}, {file}:{line}, checked after {Interface}.{Member})`, or `checked by Dbc.Make` at creation. `Dbc.Assert`/`Dbc.Requires` inside report the same way with their own kinds.
6. **Exceptions** thrown by an invariant method propagate unchanged.

## 8. Non-Functional Requirements

- Performance: one cached lookup per call. Nothing else runs when the type has no invariant methods. Methods are called through compiled delegates, not `MethodInfo.Invoke`.
- Reliability: thread-safe cache. The reporting context is restored after each call, nested proxies included.
- Compatibility: additive, no new dependencies.

## 9. UX / UI Notes

- Example: `Invariant failed: _count <= _items.Length (in ObjectInvariant, BoundedStack.cs:57, checked after IStack.Push)`.
- Edge cases: an invariant method that calls a proxied member of the same object recurses. The README warns about it, because Code Contracts had the same rule.

## 10. Technical Notes

- Proposed approach: `ImplementationInvariants` in Enforcement builds the per-type cache (validation and compiled `Action<object>`) and has `Check(target, interfaceType, member)`. `ContractInvoker` and `Dbc.Make` call it. `AsyncCompletion` gets an "after success" hook. `MemberContracts.HasChecks` is per interface, so `Invoke` also checks the type cache before taking its fast path. A `[ThreadStatic]` `InvariantScope` gives `InlineContracts.Fail` the interface, member and trigger.
- Risks: wrapping async members whose interface has no contracts now allocates a wrapper task, but only when the target type has invariant methods.

## 11. Acceptance Criteria

- [x] A target's invariant method runs at creation and after non-pure members, and doesn't run after getters, `[Pure]` members, throwing members or below `Full`. A test counts the calls.
- [x] Base-class invariant methods run first, and every method found runs.
- [x] Async members: the invariant runs after successful completion, and a failure faults the returned task.
- [x] A failing `Dbc.Invariant` inside reports `InterfaceType`, `Member`, `Method` and the "checked after" location. At creation it reports `checked by Dbc.Make`.
- [x] An interface without any contracts still gets the target's invariant methods checked.
- [x] Invalid invariant methods (static, with parameters, non-void, generic) make `Dbc.Make` throw, and CCK0011 reports them with the same reasons.
- [x] Enforcement README, root README (migration and invariants sections), analyzer table and ADR are updated.

## 12. Testing / Verification

- Automated test coverage: `ImplementationInvariantTests` (sync, async, levels, options, inheritance, reporting, validation) and `ContractInvariantMethodAnalyzerTests`.

## 13. Rollout / Follow-up

- Follow-up work: a code fix that rewrites `Contract.Invariant` to `Dbc.Invariant` inside invariant methods.

## 14. Changes during implementation

- **CCK0006** now also reports `[ContractInvariantMethod]` in files without `CONTRACTS_FULL`, because ContractCheck reads that attribute now and losing it silently drops the invariant. The CCK0006 test that used it as an "ignored attribute" example now uses the other attributes, and a new test covers the report.
- **`RuntimeAgreementTests`** skips CCK0011. That test covers `Dbc.Def` rules, while CCK0011 is a `Dbc.Make` rule. Agreement with the runtime is shown by identical reason texts in `ImplementationInvariantTests` and `InvariantMethodAnalyzerTests`.
- **Validation** runs in every `Dbc.Make`, whatever the checking level, as `Dbc.Def` errors do. Running the methods depends on the level.
- **Sample:** `NonNullStack<T>` declares an `ObjectInvariant()` over `nextFree` and `Items`, which the interface contract can't see.
