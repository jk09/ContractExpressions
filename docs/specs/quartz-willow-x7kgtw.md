# ContractCheck – source-generated proxies (Native AOT, lower call overhead)

## 1. Metadata

| Field | Value |
| --- | --- |
| **Feature name** | Source-generated contract proxies |
| **Spec ID** | quartz-willow-x7kgtw |
| **Status** | Draft <!-- slice 1 is merged; paused so that summit-ledger-k7p2qw is the one active spec --> |
| **Author** | Claude (Claude Code session for jk09) |
| **Owner** | jk09 |
| **Reviewers** | jk09 |
| **Created on** | 2026-10-11 18:22 +00:00 |
| **Last updated** | 2026-12-26 21:15 +00:00 |
| **Affected features** | `ContractCheck/Features/Enforcement` (proxy factory selection, support API for generated code); `ContractCheck.Analyzers` (the generator); later slices: `Definitions`, `Failures` |
| **Target release** | Not scheduled; deferred by the owner on 2026-10-11, taken up again on 2026-12-26, delivered in slices (section 13) |
| **Related links** | amber-harbor-v9p6ri (ContractCheck), canyon-tundra-ymf1vj (analyzer project this builds on), harbor-quill-r6n2vx (first source generator, ADR 0017), lichen-orbit-w8d3jf (invariant methods of targets, ADR 0016), quill-harbor-r4t8mz (clause source texts, ADR 0013) |

## 2. Summary

- **Problem statement:** `Dbc.Make` builds proxies with `System.Reflection.DispatchProxy`, which emits code at run time. That rules out Native AOT and trimming, costs an `object[]` allocation, boxing and a reflection `Invoke` per call, makes stack traces and debugging indirect, and limits contracts to interfaces.
- **Desired outcome:** A Roslyn source generator emits a typed proxy class for each contract interface used with `Dbc.Make`. `Dbc.Make` uses the generated proxy when one exists and falls back to `DispatchProxy` otherwise, with identical contract semantics. Apps can publish with Native AOT.

## 3. Background and Context

- **Current behavior:** `ContractAwareProxy : DispatchProxy` forwards every call to `ContractInvoker.Invoke(MethodInfo, object?[] args)`, which checks compiled clauses and calls the target through `MethodInfo.Invoke`. Clauses are expression trees compiled with `Expression.Compile` (interpreted under AOT).
- **Since this spec was written (checked against the code on 2026-12-26):**
  - `SmtLibGenerator` made `ContractCheck.Analyzers` a generator assembly that already ships in the ContractCheck package, so no new project is needed.
  - Proxies also run the target's `[ContractInvariantMethod]`s, found by reflection on the target type and compiled with `Expression.Compile`. Generated proxies must run them too, even for interfaces without contracts.
  - Failure messages quote the clause as written (`[CallerArgumentExpression]`). Translated clauses must carry the same text.
  - Inline contracts (`Dbc.Requires`, …) run inside method bodies and don't depend on the proxy. Only `Dbc.Invariant` does, through `InvariantScope`.
  - `Dbc.Make(Type, object)` and `AddContractChecks()` make proxies of interfaces that no `Dbc.Make<T>` call site names.
  - Building the library with `IsAotCompatible=true` reports trim or AOT warnings at 23 places. `DispatchProxy` (`Dbc.Make.cs`) is one of them; the others are clause compilation, contract class loading, async wrapping, invariant methods and typed exceptions. Generated proxies alone therefore don't make ContractCheck AOT-compatible.
- **Motivation:** Suggested improvement 2 after amber-harbor-v9p6ri; the owner asked for a spec now and implementation later.
- **Related references:** `DispatchProxy` is annotated `RequiresDynamicCode`; System.Text.Json and the configuration binder solved the same problem with source generators; the ContractCheck analyzer (canyon-tundra-ymf1vj) already parses `Dbc.Def` calls at compile time.

## 4. Goals

- Native AOT and trimming compatible `Dbc.Make` for interfaces with generated proxies.
- No `object[]` or reflection `Invoke` per call; clause evaluation without `Expression.Compile` where the generator can translate the clause.
- Same observable behaviour as the `DispatchProxy` path – every existing test passes on both paths.

## 5. Non-Goals

- Changing the `Dbc.Def` / `Dbc.Make` API or contract semantics.
- Removing the `DispatchProxy` fallback.
- Class (non-interface) proxies – possible follow-up once generated proxies exist.

## 6. User Stories

- As an app developer, I want to publish with `PublishAot=true` and keep my contracts checked.
- As a library author, I want contract checks cheap enough to leave on in hot paths.
- As a developer debugging a failure, I want the proxy frame in the stack trace to be readable C#.

## 7. Functional Requirements

1. An incremental source generator emits one `sealed` proxy class per contract interface. Which interfaces: every contract interface declared in the compilation (marked `[ContractClass]` or named by a `[ContractClassFor]`), plus the closed interface types used as `Dbc.Make<T>` type arguments. The finished feature covers inherited members, properties, indexers, events, default interface members, generic interfaces and methods, `ref`/`out`/`in` parameters and async members.
2. Generated proxies register themselves through a `[ModuleInitializer]` in a factory table. `Dbc.Make<T>`, `Dbc.Make(Type, object)` and `AddContractChecks` use the generated factory when present, otherwise `DispatchProxy`. When two assemblies generate a proxy for one interface, the first registration wins.
3. Wrapping a proxy of `T` again returns it unchanged, whichever path made it.
4. Each generated member calls the target directly and runs the shared checking pipeline, including the target's `[ContractInvariantMethod]`s. Final state: typed arguments, no `object[]` when no clause needs boxed arguments.
5. Clause translation: clauses of `Dbc.Def` calls the generator can see are emitted as C# methods (`Result`, `OldValue`, quantifiers, placeholders translated) with their source text; clauses it can't translate keep the expression-tree path. Run-time validation still runs once per interface.
6. A project property `ContractCheckGenerateProxies` (default `true`) turns the generator off. It must also reach projects that get ContractCheck transitively, as the analyzer does, so the package needs a `buildTransitive` file that makes the property visible to the compiler.
7. A diagnostic (next free ID: CCK0012) explains when an interface can't be generated, e.g. because it is inaccessible.
8. Failure messages, `ContractFailed` events, checking levels and async behaviour are identical on both paths.

**First slice.** Non-generic interfaces, accessible from generated code, whose members (inherited ones and default implementations included) are non-generic methods with by-value parameters and returns, and properties. Async members count as such methods. Everything else (generic interfaces or methods, `ref`/`out`/`in`, indexers, events, `ref struct` or pointer types, static abstract members) falls back to `DispatchProxy` for the whole interface. The slice covers requirements 1–3, 6 and 8 for these interfaces; the target is called directly, but checks still use the boxed argument array and compiled expression trees.

## 8. Non-Functional Requirements

- Performance: a checked call with one precondition allocates nothing on the generated path; benchmark (BenchmarkDotNet) against the `DispatchProxy` path in the repo.
- Compatibility: generated code compiles with C# 12 (net8.0); generator built against Roslyn 4.8.
- Reliability: generator never throws; generated code has `#nullable enable` and `[GeneratedCode]`.

## 9. UX / UI Notes

- No new API for users to call beyond the opt-out property. Generated code lives in the user's assembly, so ContractCheck needs a small public support API for it (hidden from IntelliSense) that stays compatible across package versions; generated sources visible under Analyzers in the IDE.
- Edge cases: interfaces from referenced assemblies (generate in the consuming compilation), internal interfaces (`InternalsVisibleTo` not needed when generated in the same assembly), generic interfaces (generic proxy class), explicit interface implementations, `ref struct` parameters (fall back to `DispatchProxy`).

## 10. Technical Notes

- Proposed approach: a second generator in `ContractCheck.Analyzers`, next to `SmtLibGenerator`; build on the analyzer's `Dbc.Def` parsing; emit proxies with `IndentedTextWriter`/raw strings; share a typed `ContractInvoker` core (`Invoke<TResult>(…)` with a pre-bound member descriptor) used by both paths.
- Members are implemented explicitly, so same-named members of several base interfaces and `new` members stay distinct.
- Checked on 2026-12-26 with a throwaway app: the module initializer of an assembly that only declares the interface had run by the time `Make<T>` was entered, on CoreCLR 10 and under Native AOT.
- Dependencies: Microsoft.CodeAnalysis.CSharp 4.8 (already used by the analyzer); BenchmarkDotNet (benchmarks project only).
- Risks / unknowns: semantic drift between the two paths (mitigate: run the whole test suite twice, once with generated proxies disabled); translating expression trees to C# text faithfully (quantifiers, `OldValue` captures); size of generated code for large interfaces.
- Decided by the owner on 2026-12-26, as recommended (ADR 0018):
  1. **Generate for `Dbc.Make<T>` call sites only, or for every contract interface?** Every contract interface declared in the compilation, plus call sites. Call sites alone miss `AddContractChecks()` and `Dbc.Make(Type, …)`, which would silently stay on `DispatchProxy` and fail under AOT. Call sites are still needed for interfaces declared in assemblies built without the generator. Cost: some generated code for contract interfaces nobody proxies.
  2. **Ship in the ContractCheck package or separately?** In the ContractCheck package, in the existing analyzer assembly, as ADR 0006 and ADR 0017 did for the analyzer and `SmtLibGenerator`. Users get it with no setup, and the generator and the support API it calls always have the same version. Cost: a package update switches every user to generated proxies unless they set `ContractCheckGenerateProxies=false`.

## 11. Acceptance Criteria

- [ ] AC1 A sample app with contracts publishes with `PublishAot=true` without AOT/trim warnings from ContractCheck and checks its contracts at run time.
- [x] AC2 The full test suite passes with generated proxies and again with `ContractCheckGenerateProxies=false`; a test proves which path each run uses.
- [ ] AC3 A benchmark shows a checked call on the generated path allocates nothing for a member with one precondition and is faster than the `DispatchProxy` path.
- [ ] AC4 Interfaces the generator can't handle fall back to `DispatchProxy` with a diagnostic, never a build break.
- [x] AC5 README and ADR document the two proxy paths.
- [x] AC6 Interfaces of the first slice get a generated proxy, and `Dbc.Make<T>`, `Dbc.Make(Type, object)` and `AddContractChecks` use it.

**Remaining after the first slice:**

- AC1: open (slice 4).
- AC3: open (slice 3).
- AC4: the fallback works and generated code is tested to compile; the diagnostic CCK0012 is missing (slice 2).

## 12. Testing / Verification

- Manual test plan: publish the AOT sample; inspect generated sources in the IDE.
- Automated test coverage: the existing suite on both paths, both in CI (`ContractCheck.Tests` has to run the generator without the analyzers, because it defines invalid contracts on purpose); generator snapshot tests; benchmarks in CI (non-blocking).
- Regression considerations: identical messages and events on both paths.

## 13. Rollout / Follow-up

- Slices, one PR each:
  1. Generated proxies for simple non-generic interfaces, fallback, opt-out, both paths tested (AC2, AC5, AC6).
  2. Remaining member kinds and generic interfaces, diagnostic CCK0012 (AC4).
  3. Typed arguments, clause translation, benchmark (AC3).
  4. Trim and AOT annotations or replacements for the remaining reflection, AOT sample (AC1).
- Rollout plan: behind the default-on property; one release with both paths before considering `DispatchProxy` deprecation for AOT apps.
- Follow-up work: class proxies (generated subclasses overriding virtual members).

## 14. Changes during implementation

- Slice 1: the two paths share `ContractInvoker.Invoke`; a generated proxy only passes it a delegate that calls the target directly. This keeps the behaviour identical but still boxes arguments (AC3, slice 3).
- Slice 1: interfaces that the generated code couldn't name or call without a compiler error also fall back: members marked `[Obsolete(error: true)]` or `[Experimental]`, `dynamic`, `init` accessors, non-public, sealed or re-implementing members, types behind an extern alias, and projects below C# 9.
- Slice 1: `Dbc.Make` runs the module initializer of the interface's assembly when it finds no generated proxy, because runtimes may delay it.
- Slice 1: the generator does not see interfaces whose contracts come only from `Dbc.Def` calls outside a contract class, unless a `Dbc.Make<T>` call names them.
