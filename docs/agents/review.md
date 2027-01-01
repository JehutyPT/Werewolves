# Independent review

## Before editing

1. Establish scope from the issue body's [Implementation Contract](implementation-contract.md)
   alone. Comments, surrounding text and the parent PRD provide context only.
   Check [readiness](issue-labels.md), native blockers and contract freshness
   against the default branch. Work on an integration branch cannot qualify a
   dependent ticket for admission. For unticketed work, record the owner's
   direct brief instead.
2. Record the starting commit and any pre-existing edits. Name the responsible
   module, existing pattern, comparable implementation and governing rule.
   Consult the relevant [Core](../../Werewolves.Core/docs/architecture.md) or
   [Client](../../Werewolves.Client/docs/architecture.md) architecture, [domain
   guide](domain.md), applicable ADRs and [Moderator interaction contract](../contracts/moderator-interaction.md).
   State the observable behavior to prove and follow [claim-first QA](qa-strategy.md).
3. Keep established patterns. For any proposed abstraction, pattern, dependency
   or refactor, explain the concrete need, why the current mechanism falls short,
   alternatives and maintenance cost. Exclude speculative work and unrelated cleanup.
   Escalate conflicting requirements or decisions to the owner before proceeding
   on the affected work. Obtain the owner's explicit decision before materially
   changing established architecture, responsibility boundaries, public contracts
   or persistence guarantees. Continue independent work.

## Review the complete candidate

The lead pins the base SHA immediately preceding each ticket and reviews
each ticket separately. For combined work, repeat both reviews against the
integration base, including interactions across tickets.

1. Inspect `git log --oneline <base>..HEAD` and `git status --short --untracked-files=all`.
   Stage the complete proposed change, including new files, or use a clean
   checkout of the candidate. Isolate unrelated edits in a separate checkout.
   Never add unrelated files to make a check pass.
2. Before requesting either review, run `docs/agents/scripts/verify.sh <base>`
   with the pinned commit. It [checks the proposed changes](hooks.md),
   exercises the hook, then builds and runs both managed test suites with the
   [repository SDK](dotnet.md). Keep the SDK version, test counts, verified
   tree ID and any warnings. Fix failures and rerun before handoff. Run the
   [web or local native build](dotnet.md) and browser or device checks
   separately when relevant.
3. Give both reviewers the same base, verified tree, scope and evidence.
   Inspect `git diff <base> <tree> --` and compare against the inventory.
   A committed range alone misses staged changes. After fixes, repeat
   verification on the new candidate before independent rechecks.

Run two reviewers in parallel, independent of the implementer and each other.
Keep their findings separate. Scale depth to risk. Both passes are mandatory.

- **Standards** checks ownership, architecture, domain integrity, privacy,
  complexity and unnecessary change. Cite the applicable decision. Generic
  design heuristics are advisory and cannot override a documented trade-off.
- **Spec** checks correctness against each criterion, scope, regressions and
  evidence for each claim. Trace affected interactions through the next legal
  action, including invalid input, visibility, recovery and simulator behavior
  where relevant. Check rendered choices, Portuguese copy and actual effects
  for Client changes. Distinguish browser, device and real-table evidence.

### Two review examples

**Standards.** A new Role adds a step to a large `GameFlowManager`.
[ADR-0003](../adr/0003-hook-listener-ordering-stays-centralized.md) and
[ADR-0004](../adr/0004-phase-navigation-stays-centralized.md) keep listener
order and Phase navigation visible together for rule auditing. Size alone
cannot justify splitting routing. Check call order, the absent Role path
and the next legal instruction.

**Spec.** A passing restore test may retrieve the live Game Session by ID.
Save at Start Game, advance to Start Night and load the earlier payload in
a fresh service. Verify the saved instruction's identity and meaning, answer
it and confirm play advances exactly once. Check what may replay under
[ADR-0002](../adr/0002-transient-state-not-serialized.md).

## Before delivery

Record each finding's impact, concrete example and evidence. The lead resolves
it on its merits, recording the fix or reason for dismissal. Have independent
reviewers recheck changes and affected claims. Resolve all blockers. Compare
the delivered tree with the reviewed candidate, for example by matching
`git rev-parse 'HEAD^{tree}'` to the reviewed index tree after commit.
Reopen review for any discrepancy. Keep pull requests in draft by default.

Give the owner a short account of table impact, evidence, remaining risks,
architectural impact and decisions needed. Explain trade-offs in terms the
owner can judge without reading code.
