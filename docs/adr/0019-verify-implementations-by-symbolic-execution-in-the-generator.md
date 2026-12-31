# 0019. Verify implementations by symbolic execution in the generator

- Status: Proposed
- Date: 2026-12-27
- Features: Decidability
- Spec: summit-ledger-k7p2qw

## Context
The SMT-LIB scripts of ADR 0017 show that a contract is consistent, not that a class meets it. Checking that needs
verification conditions computed from method bodies, in the logic CCK0009 already keeps the clauses in.

## Options considered
1. **Weakest preconditions**, backwards through the body – compact, but conditions lose the path and source line they
   came from, which is what makes a counterexample useful.
2. **Forward symbolic execution over Roslyn's `IOperation`**, merging branches with `ite` – one query per obligation
   and exit, readable names per variable version, size linear in the body.
3. **Translate to Boogie or Dafny** – mature verifiers, but a new toolchain for users and a second translation of clauses.

## Decision
Option 2, in the existing generator and with the existing clause translator. Calls on `this` and loops are replaced by
their contracts. Anything outside the supported subset makes the member "not verified", with the reason, instead of
adding an assumption. The invariants are proven wherever another member could start: on return, on throw and before each
call on `this`. An opted-in class is enough to get a script; z3 is run by the user, not by the build.

## Consequences
- `sat` can mean a weak loop invariant or callee contract, not only a bug; the README says so.
- Integers are unbounded and constructors aren't checked, so `unsat` is not a proof about overflow or about the initial
  state. Each script says this in its header.
- Marking a whole assembly `[DecidableContracts]` now also generates scripts for its implementing classes.
- New statements are supported by extending `SymbolicExecutor`; until then they are reported, so additions are safe.
