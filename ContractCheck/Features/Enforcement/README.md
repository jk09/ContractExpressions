# Enforcement

Wraps an implementation in a proxy (`Dbc.Make<T>`) that checks the registered contracts of the interface and its base interfaces on every call, at the configured checking level.

## Entry points
- `Dbc.Make<T>(T target)` – loads the contract classes, checks interface invariants, returns the proxy – `Dbc.Make.cs`; `Dbc.Make(Type, object)` and `Dbc.HasContracts(Type)` for interfaces known at run time – `Dbc.MakeNonGeneric.cs`
- `Dbc.Clauses<T>()` – lists the clauses that apply to `T` (own, then inherited nearest first) with their source text, after loading the contract classes as `Make` does – `Dbc.Clauses.cs`
- `Dbc.CheckingLevel` (`ContractCheckingLevel`: `None` … `Full`) – which clause kinds proxies check; initial value from runtimeconfig – `Dbc.CheckingLevel.cs`, filtered in `MemberContracts.cs`
- `GeneratedProxies` / `GeneratedProxy<T>` (public for generated code only) – the proxies `ContractProxyGenerator` (in `ContractCheck.Analyzers`) emitted – `GeneratedProxies.cs`; `ContractAwareProxy` (`DispatchProxy`) for all other interfaces
- `ContractInvoker.Invoke` – runs the checks around each call, for both kinds of proxy – `ContractInvoker.cs`
- `ContractClassLoader` – runs each contract class once (thread-safe), validates `[ContractClassFor]`, closes generic contract classes; falls back to the `[ContractClassFor]` class when a Release build dropped `[ContractClass]` – `ContractClassLoader.cs`
- `AsyncContracts` – defers postconditions and invariants of `Task`/`ValueTask` members to task completion – `AsyncContracts.cs`
- `ImplementationInvariants` – finds, validates and runs the target's `[ContractInvariantMethod]`s (base class first, compiled delegates, cached per type); `InvariantScope` tells inline checks inside them which proxied call they belong to – `ImplementationInvariants.cs`

## Invariants
- Generated and `DispatchProxy` proxies behave the same: the whole suite also runs with `-p:ContractCheckGenerateProxies=false`; which one is used – `GeneratedProxyTests`, `ContractProxyGeneratorTests`
- Order per call: entry checks → old values → target → `EnsuresOnThrow` (on throw) → `Ensures` → member invariants → interface invariants → the target's `[ContractInvariantMethod]`s – `EvaluationOrderTests`, `ImplementationInvariantTests`
- Invariant methods run where interface invariants do (creation, after non-pure members, async on success, `Full` level, not under `[ContractOption]` off), even for interfaces without contracts; invalid ones make `Dbc.Make` throw – `ImplementationInvariantTests`, `ImplementationInvariantLevelTests`
- Interface invariants are checked at creation and after non-pure members, never on entry, not after getters or `[Pure]` members – `InvariantTests`
- Contracts come from the proxied interface and its base interfaces (base first), never from siblings – `InheritanceTests`
- Async members: postconditions and invariants run when the task succeeds; `EnsuresOnThrow` covers faulted and cancelled tasks – `AsyncTests`
- `[ContractOption]` switches off runtime checking or inheritance; `[ContractRuntimeIgnored]` clauses are skipped – `ContractOptionTests`
- Contracts load the same in Debug and Release, even when `[ContractClass]` was compiled away – `ContractClassLoadingTests`
- Each checking level runs exactly its clause kinds; skipped kinds cost nothing (no old values, no creation invariants); a bad runtimeconfig value fails naming it – `CheckingLevelTests`
- Target exceptions keep their stack trace – `ProxyTests`
- `Dbc.Clauses<T>()` does not depend on whether a proxy was made; per interface: invariants, then clauses by member in first-definition order – `ClausesQueryTests`

## Dependencies
- Features: Definitions (`ContractRegistry`, `CompiledClause`), Failures (`FailureReporter`); Inline reads `InvariantScope`
- External: BCL only (`System.Reflection.DispatchProxy`)
- Config: runtimeconfig / `AppContext` setting `ContractCheck.CheckingLevel` (level name; default `Full`); MSBuild property `ContractCheckGenerateProxies` (default `true`; a permanent switch)

## Feature flags
| Flag | Default | Owner | Remove by |
|---|---|---|---|
| – | | | |

Spec: amber-harbor-v9p6ri, canyon-tundra-ymf1vj, quill-harbor-r4t8mz, lichen-orbit-w8d3jf, quartz-willow-x7kgtw · ADRs: 0001, 0003, 0004, 0007, 0013, 0016, 0018
