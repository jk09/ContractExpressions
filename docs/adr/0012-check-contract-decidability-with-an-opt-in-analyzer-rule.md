# 0012. Check contract decidability with an opt-in analyzer rule

- Status: Accepted
- Date: 2026-12-14
- Features: Decidability
- Spec: cedar-lattice-k4m8tz

## Context
Clauses are arbitrary C# booleans. The run-time proxy can check them all, but a static verifier can only decide some
(design doc §2.10, §7.5, §10.1). Authors who want contracts that a solver could prove need to hear early when a
clause leaves the decidable fragment. Most existing contracts (LINQ, collection quantifiers, `float`) would be flagged.

## Options considered
1. **Run an SMT solver (Z3) at build time** – real answers, but a native dependency in an analyzer, slow, and it
   needs method bodies and frames, which ContractCheck doesn't model.
2. **A syntactic fragment check on by default** – cheap and explainable, but it warns on most existing contracts.
3. **The same check, opted into with `[DecidableContracts]`** – cheap, explainable and silent for code that doesn't ask.

## Decision
Option 3. The fragment is quantifier-free linear integer/real arithmetic with equality and uninterpreted pure
functions, plus bounded `ForAll`/`Exists(lo, hi, i => …)` without alternation. Purity is part of the fragment
(an impure call isn't a function), so there is no separate purity rule.

## Consequences
- Clauses of opted-in classes can later be translated to SMT-LIB/Boogie without hitting undecidable constructs.
- The check is syntactic: an equivalent but differently written formula (e.g. `x * y` with `y` always 2) is flagged.
- `[Pure]` is trusted, not verified. The list of known-pure BCL methods will need to grow.
- `Dbc.Loop` clauses aren't checked; that and SMT-LIB output are follow-up work.
