# Changelog

Changes to the `ContractCheck`, `ContractCheck.DependencyInjection` and `ContractCheck.FsCheck` packages, which share one
version. Versions follow [Semantic Versioning](https://semver.org/); while the major version is 0, a minor version may
break the API.

## Unreleased

### ContractCheck

- **Generated proxies.** A source generator in the package emits a proxy class for each contract interface and each
  interface used with `Dbc.Make<T>`, if it is non-generic and has only properties and non-generic methods without `ref`,
  `out` or `in`. `Dbc.Make` uses it instead of `DispatchProxy`, with the same checks, and calls the target without
  reflection. `<ContractCheckGenerateProxies>false</ContractCheckGenerateProxies>` turns the generator off.
- **Verification conditions.** A class marked `[DecidableContracts]` that implements an interface with decidable contracts
  gets an SMT-LIB script, `Verify_<Class>`, that asks a solver such as Z3 whether its members can break their contracts,
  the invariants, a callee's precondition or a loop invariant. Members with unsupported code are listed as not verified.

## 0.1.0

The first release on nuget.org. Targets .NET 8, 9 and 10.

### ContractCheck

- **Interface contracts.** `Dbc.Def` and `Dbc.DefSetter` define preconditions, postconditions and invariants with the
  `System.Diagnostics.Contracts` API, and `Dbc.Make<T>` returns a proxy that checks them on every call. Supported:
  `Requires`, `Requires<TException>`, `Ensures`, `EnsuresOnThrow`, `Invariant`, `Assert`, `Assume`, `Result`, `OldValue`,
  `ValueAtReturn`, `ForAll` and `Exists`; async members; generic and inherited interfaces; `out` and `ref` parameters
  through `Dbc.Out<T>` and `Dbc.Ref<T>`.
- **Implementation invariants.** Proxies also run the target's `[ContractInvariantMethod]`s.
- **Contracts in method bodies.** `Dbc.Requires`, `Ensures`, `Ensuring`, `Assert`, `Assume` and `Invariant`, and loop
  invariants and variants with `Dbc.Loop`.
- **Failures.** `Contract.ContractFailed` is raised, then `ContractViolationException` is thrown with the clause as written.
- **Checking levels.** `Full`, `PreAndPost`, `Preconditions`, `ReleaseRequires` or `None`, in code or runtimeconfig.
- **Analyzer.** Rules CCK0001–CCK0011, with a code fix for CCK0006. Needs the .NET 8 SDK or newer.
- **SMT-LIB.** Contracts marked `[DecidableContracts]` are translated to SMT-LIB 2.6 scripts;
  `-p:ContractCheckEmitSmtLib=true` writes them to files.

### ContractCheck.DependencyInjection

- `services.AddContractChecks<T>()` and `services.AddContractChecks()` wrap existing registrations in checking proxies.

### ContractCheck.FsCheck

- `DbcPropertyTest.Check`, `CheckAsync`, `CheckSequence`, `CheckSequenceAsync` and `CheckCalls` turn contracts into FsCheck 3
  properties.

### Known limitations

- Only interfaces can be proxied, and Native AOT is not supported. See
  [Limitations](https://github.com/jk09/ContractExpressions#limitations).
