# 0017. Emit SMT-LIB with a source generator and an MSBuild target

- Status: Proposed
- Date: 2026-12-16
- Features: Decidability
- Spec: harbor-quill-r6n2vx

## Context
CCK0009 keeps `[DecidableContracts]` clauses in a decidable logic, but nothing hands them to a solver. Roslyn analyzers
and generators may not write files (RS1035), and `Dbc.Loop` clauses are delegates, not expression trees.

## Options considered
1. **Run-time API over the expression trees** (`Dbc.ToSmtLib(typeof(IFoo))`) – simple, but can't see loop clauses
   and produces nothing at build time.
2. **A command-line tool** loading the project with MSBuildWorkspace – writes files directly, but another package
   and a fragile dependency on MSBuild loading.
3. **An incremental source generator** reusing CCK0009's walker, the scripts compiled in as constants, and an MSBuild
   target in the package extracting them to `.smt2` files from the emitted generated sources.

## Decision
Option 3: it sees both `Dbc.Def` and loop clauses with the same classification as CCK0009, adds no runtime dependency,
and costs nothing unless a class opts in. Each script holds declarations, each clause as a named `define-fun`, and
consistency queries (preconditions satisfiable, postconditions consistent with them), not full verification
conditions.

## Consequences
- `ContractCheck.Generated.SmtLib` appears in opted-in assemblies; `ContractCheckEmitSmtLib=true` turns on
  `EmitCompilerGeneratedFiles`, so generated sources also land in `obj/`.
- The MSBuild target depends on the generated-source layout (`SmtLib.<name>.smt2.g.cs` with one verbatim string).
- Verification conditions for implementations remain follow-up work; tests need z3 to check solver answers.
