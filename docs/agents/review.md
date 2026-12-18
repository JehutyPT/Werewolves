# Independent review

## Before editing

1. Establish scope from the issue body's [Implementation Contract](implementation-contract.md)
   alone. Comments, surrounding text and the parent PRD provide context only.
   For unticketed work, record the owner's direct brief. Check [readiness](issue-labels.md),
   native blockers and contract freshness against the default branch. Work on
   an integration branch cannot qualify a dependent ticket for admission.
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

The lead pins the base SHA immediately preceding the work under review and
gives both reviewers the same candidate, scope and evidence. Review each
ticket separately. When combining work, repeat both reviews on the integrated
result against its own base, including interactions across tickets.

- Inspect `git log --oneline <base>..HEAD` and `git status --short --untracked-files=all`.
  A committed range misses pending changes. For an unstaged review, inspect
  `git diff <base> --` and read each new untracked file. Capture the full
  candidate patch including new files and modes. Preserve unrelated edits
  and exclude them from delivery.
- For a staged candidate, inspect `git diff --cached <base> --` and record
  `git write-tree` as its identity. This covers the index only. Check the
  inventory for omissions and compare with any earlier unstaged review.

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
