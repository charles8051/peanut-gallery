---
id: decision-record-review-spec
type: feature-spec
relations:
  related: [decision-record-review, cited-decisions, eval-harness-spec]
---

# Feature Spec: Decision record review

## Status
**Draft.** Phase 1's config and workflow are in place; its cost reading and pre-enable test are open.

| Field        | Value       |
|--------------|-------------|
| Author       | Charles Lee |
| Created      | 2026-12-02  |
| Last Updated | 2026-12-03  |

## Purpose

A decision record changes cheaply only before it merges. The panel reviews a record today as if it were code, looking
for defects. This feature gives records a review aimed at what they need: alternatives with the condition under which
each wins, claims about the code checked against the code the review is shown, observable falsifiers, and conflicts with other decisions.
The decisions are in [adr.md](adr.md). The survey that preceded them is [[decision-record-review]].

## Affected layers

| Project / area          | Change type |
|-------------------------|-------------|
| `PeanutGallery.Core`    | Phase 3: a doctrine on `Persona`, the record doctrine text, the record verification prompt |
| `PeanutGallery.Engine`  | None |
| `PeanutGallery.Cli`     | Phase 3: config validation for the doctrine field |
| Workflows and config    | Phase 1: a record config and a second workflow |
| Eval harness            | Phase 2: doctrine in `PromptSet`, planted-defect cases |
| Desktop shell           | None |

## Phases

Each phase ships on its own and gates the next.

### Phase 1: Record config and workflow (no code)

- [x] Decision records in this repository go through pull requests ([[decision-record-review-adr/D1]]).
- [x] `.github/peanut-gallery-records.json` holds the record panel ([[decision-record-review-adr/D2]]):
      `panel: fixed`, `comment: perPersona`, one diff-tier persona with id `record_reviewer` ([[adr-retire-agent-tier/D1]]).
- [x] The persona's `systemPrompt` carries the record rules from [[decision-record-review-adr/D4]], including the
      request to move an author's answer into the record ([[decision-record-review-adr/D8]]).
- [x] `.github/workflows/record-review.yml` runs it on `pull_request` with `paths:` matching `docs/adr/**`,
      `docs/feature-specs/**/adr.md` and `docs/service-specs/**/adr.md`. It uses its own concurrency
      group, `peanut-gallery-records-<pr>`, with the default `queue: single` and `cancel-in-progress: false`, and does not set
      `commit-status` ([[decision-record-review-adr/D2]]).
- [x] It carries the same fork gate and bot guard as `autoreview.yml`. It does not run on `issue_comment`. It runs on
      every push while the pull request's diff changes a record, and reads an author's answer on the next push
      ([[decision-record-review-adr/D8]]).
- [x] The record persona's input tokens and wall time per run are read from the run-metrics ledger, or from the job
      log's `PG_METRICS` line where a ledger race lost the entry. Read on 2026-12-03 from the job logs of this
      repository's record runs (20 of 21; the other skipped as superseded) and its last 60 code runs (52 with a line).
      Record review: median 6,744 input tokens per run, median slowest persona 4.5 s. Over the 13 diff-tier runs only,
      the median is 2,810. Code review: median 12,462 per run, 7.7 s. The record median is about half the code median,
      under the four-times bar in the cost requirement. The highest record runs, up to 386,944 tokens, were all at the agent tier.
- [x] Before enabling, a test pull request that changes code and a record confirms that the record workflow posts no
      commit status, that the main workflow's status and comments are unchanged, and how often the two ledger writes
      collide. Run on 2026-12-03 as #127. The record run set `commit-status: false`, and the only statuses on the head
      were the main review's. The main panel posted its comment and status as usual. The ledger writes collided on the
      first push: the main run's comment snapshot predated the record run's ledger, so it posted a second ledger
      comment that readers never see (#128). Of three planted defects, the record reviewer found the conflict with
      Decision 2 only. The code panel found that conflict and the false `MaxPersonas` value. Neither reported the
      missing alternatives or falsifier.

### Phase 1b: Open questions

- [x] The record persona's `systemPrompt` carries the open-questions rule ([[decision-record-review-adr/D10]]).
- [x] `record-review.yml`'s `paths:` adds `docs/feature-specs/**/spec.md` and `docs/service-specs/**/spec.md`.
- [ ] Phase 2's case set gains an open question with a known answer in the repository, planted in a spec.

### Phase 2: Planted-defect evaluation

- [ ] `PromptSet` gains the doctrine: the proportionality clause, the protocol's empty-list line, and the verification
      prompt. `PromptSet.Default` is byte-identical to today, asserted by test.
- [ ] A case set plants each defect kind in [[decision-record-review-adr/D9]] into this repository's decision records,
      at least one per kind per record. The planted text and its location are the case's known defect.
- [ ] Arms: no record reviewer, phase 1's prompt-carried rules, and phase 3's doctrine once it exists.
- [ ] Scoring follows the harness: a defect is found when a finding names its location and its substance. The matcher
      is calibrated against human labels before its results count.

### Phase 3: Persona doctrine in the core

Built only if phase 2 shows the phase 1 reviewer finds planted defects that the code panel misses.

- [ ] `Persona` gains `Doctrine`, `code` by default. Config accepts `"doctrine": "decisionRecord"`. An unknown value is a
      validation error.
- [ ] `PersonaPrompt.Compose` appends the record doctrine instead of the proportionality clause for a record persona.
- [ ] Both composers, `SessionPlanner` and `PromptAssembly`, emit the record protocol's empty-list line for a record
      persona.
- [ ] `SessionPlanner.Verify` uses the record verification prompt ([[decision-record-review-adr/D5]]) for a record
      persona.
- [ ] A code persona's requests are byte-identical to today's, asserted by test.
- [ ] A convened persona's doctrine is always `code`. The orchestrator cannot set it.

### Phase 4: Docket context

- [ ] The record persona's first turn carries, in the user turn, the title and status of every decision in the
      repository and the full text of decisions the changed record relates to or cites, within the cited-decisions
      block's byte budget, in this order: the full texts that fit; the title and status of each related or cited
      decision whose text did not fit, as [[cited-decisions]] names an over-budget decision; then the title-and-status
      list of every other decision, ordered by decision id. Only that last list is cut when the budget runs out, and
      the block states how many decisions it left out.
- [ ] The decision reader is the one [[cited-decisions]] builds. The two features share it.
- [ ] Where the repository runs docket, `docket delta` output is attached as well. Its limit is stated in the block:
      a body rewrite under the same title is not reported.

## Non-functional requirements

- **Cost.** The median input tokens of a record review are computed over every record run: the ledger's entries, plus
  the job log's `PG_METRICS` line for any run whose ledger entry was lost. `peanut-gallery metrics` reads only ledgers,
  so the job-log runs are added by hand until a race-free ledger write exists. If the median exceeds four times
  the median of a code review on the same repository, record review's place in the pipeline is
  revisited. The record reviewer runs at the diff tier ([[adr-retire-agent-tier/D1]]).
- **Trust.** Record text, tool output and docket output are user-turn data ([[adr-0003]]).
- **Diff size.** A long record is the file most likely to be dropped by the 128 KB diff cap. The record config's
  `ignoreGlobs` drops `src/**` and `tests/**`, so a mixed pull request does not crowd the record out.

## Revisit when

- **Phase 2 finds nothing extra.** The phase 1 reviewer finds no more planted defects than the code panel: stop at
  phase 1 or remove it.
- **Authors push back.** More than half of record findings are answered with a reason the record already gave: the
  "already addressed" rule is not working.
- **Duplicates.** Readers report duplicate findings across pushes on record pull requests: revisit decision-id keys
  ([[decision-record-review-adr/D7]]).
- **Two workflows cost too much.** Keeping two configs in step becomes a maintenance burden: revisit path-filtered
  assignments ([[decision-record-review-adr/D2]]).
- **Panel slots.** A mixed pull request's code panel convenes fewer security or correctness lenses than before. That
  should be impossible with two workflows, so it means a regression.

## Out of scope

- Exploration documents. They have no decision ids and are reviewed by the code panel as any doc is.
- Fork pull requests ([[decision-record-review-adr/D1]]).
- Suggested changes and drafting record text ([[decision-record-review-adr/D8]]).
- Decision-id keys for findings ([[decision-record-review-adr/D7]]).
- Review on `issue_comment` for the record workflow. It has no path filter, so it needs a guard that skips pull
  requests with no record change before it can be added ([[decision-record-review-adr/D8]]).

## Open questions

- [ ] Does a second workflow on the same pull request change how the main review's unchanged-skip or supersession
      reads existing comments? The phase 1 test pull request answers it, with the commit status and ledger checks.
      *Owner: Charles Lee*
- [ ] Is this repository's set of decision records large enough to plant a useful number of cases, or does phase 2
      need records from other public repositories that use docket? *Owner: Charles Lee*
- [ ] Should a record persona's findings count toward the `peanut-gallery` commit status once phase 3 lands?
      *Owner: Charles Lee*

## Related

| Type | Link |
|------|------|
| Docs index | [`docs/INDEX.md`](../../INDEX.md) |
| Decisions | [`adr.md`](adr.md) |
| Exploration | [`explorations/decision-record-review.md`](../../explorations/decision-record-review.md) |
| Trust boundary | [`docs/adr/0003-prompt-channel-trust-boundary.md`](../../adr/0003-prompt-channel-trust-boundary.md) |
| Shared decision reader | [`cited-decisions/spec.md`](../cited-decisions/spec.md) |
| Evaluation | [`eval-harness/spec.md`](../eval-harness/spec.md) |
