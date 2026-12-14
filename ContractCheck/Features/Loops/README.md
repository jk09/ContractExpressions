# Loops

Eiffel's loop invariants and loop variants (`from … invariant … until … loop … variant … end`) for C# loops: invariants that hold on entry and after every iteration, and a variant that proves the loop terminates.

## Entry points
- `Dbc.Loop()` – creates a `LoopContract`, recording the enclosing method, file and line for failure messages; `Dbc.Loop(bool check)` for loops whose checks the caller switches on and off – `Dbc.Loop.cs`
- `LoopContract.Invariant(cond, tag)` / `.Variant(expr, tag)` – the clauses; the compiler fills in their source text (`CallerArgumentExpression`) – `LoopContract.cs`
- Eiffel form: `.From(init).Until(exit).Body(iteration).Run()`; any C# loop: `.Start()` before it, `.Step()` at the end of each iteration – `LoopContract.cs`
- At compile time, `[DecidableContracts]` on the method, its type or the assembly makes analyzer rule CCK0009 keep `Invariant`, `Variant` and `Until` decidable (feature Decidability)

## Invariants
- Invariants are checked after the initialization and after every iteration, in declaration order; the body never runs when the entry check fails – `LoopContractTests.Invariants_are_checked_on_entry_and_after_every_iteration_in_declaration_order`, `Invariant_false_on_entry_fails_before_the_body`
- The variant is non-negative at every check and strictly smaller than at the previous check – `LoopContractTests.Variants_pass_exactly_when_non_negative_and_strictly_decreasing` (FsCheck)
- Failures go through `FailureReporter`: `Contract.ContractFailed`, then `ContractViolationException` of kind `Invariant` (never an entry-check failure), `ContractText` `loop invariant <tag>: <cond>` / `loop variant: <expr>`, `Method` = the enclosing method, `InterfaceType`/`Member` null – `LoopContractTests`, `LoopContractEventTests`, `LoopSampleTests`
- Checked at `ContractCheckingLevel.Full` only, and with `Dbc.Loop(false)` never; otherwise neither conditions nor the variant are evaluated – `LoopContractSettingsTests`, `LoopContractTests.A_loop_contract_switched_off_evaluates_nothing_but_Run_still_loops`
- Clauses are declared before `Start`/`Run`; at most one variant, `From`, `Until` and `Body` – `LoopContractTests.Clauses_cannot_be_added_after_the_loop_started`

## Dependencies
- Features: Failures (`FailureReporter`), Enforcement (`CheckingLevels`)
- External: none
- Config: `ContractCheck.CheckingLevel` (through Enforcement)

## Feature flags
| Flag | Default | Owner | Remove by |
|---|---|---|---|
| – | | | |

Specs: lantern-meadow-q7k2zp, ember-trellis-p3w9qd · ADRs: 0011, 0012
