---
id: eval-harness-spec
type: feature-spec
---

# Feature Spec: Evaluation harness

## Status
**Draft**

| Field        | Value        |
|--------------|--------------|
| Author       | Charles Lee  |
| Created      | 2026-12-02   |
| Last Updated | 2026-12-02   |

## Purpose

Every panel decision so far came from a one-off A/B: a throwaway driver, a few hand-picked diffs, and
a write-up. This spec replaces that with a standing harness. An experiment is a file. It names a set
of cases (historical PR diffs with known defects), the arms to compare, the factors that vary, and
the trial count. The harness runs every cell, records every model call, scores findings against
ground truth, and produces the report.

The questions it has to answer:

1. Which panel configuration finds the most real defects per dollar?
2. How much of the outcome is due to the orchestrator model, the reviewer model, the lens set, the
   brief text, and trial noise? Each should be measured separately.
3. Does the starting context the orchestrator hands each reviewer (lens, risk, focus) matter, or does
   the reviewer find the same things with a generic brief?
4. How does Peanut Gallery compare with an external reviewer such as CodeRabbit on the same diffs?

## Lessons from the earlier evaluations

These come from the `ab-*.md` documents under `docs/feature-specs/`.

| Observed | Requirement it creates |
|---|---|
| Each A/B wrote and then deleted its own driver ([ab-finding-scope](../finding-scope/ab-finding-scope.md)). | One durable runner. An experiment is data, not code. |
| Arms had to be "two builds" because prompts are compiled constants ([ab-disproportion-lens](../auto-panel/ab-disproportion-lens.md)). | Prompts become values that an arm can override. |
| n=1 per cell gave a variance that matched the effect ([ab-evaluation](../auto-panel/ab-evaluation.md)). | Trials per cell are a first-class parameter. Reports show intervals, not point counts. |
| A local judge was anti-correlated with truth ([ab-local-inference](../auto-panel/ab-local-inference.md)). | Any automated scorer is calibrated against human labels, and its agreement is reported. |
| Diffs had to be reconstructed as first pushed, not as merged. | The case format stores the first-push commit. A merged head appears only as the base of a seeded case, labelled as such. |
| Each write-up states that nothing changed after results were seen. | The experiment file is frozen and hashed before the first call. Results reference that hash. |

## Concepts

All of these are immutable values in a pure core. Section headings match the type names.

### Case

One unit of review input.

| Field | Meaning |
|---|---|
| `id` | Stable id, for example `peanut-gallery#82@1a4bddf` |
| `repo`, `pr` | Source pull request |
| `baseSha`, `headSha` | Merge base and the head under review. The diff is `baseSha..headSha`. |
| `origin` | `first-push` (`headSha` is the PR's first-pushed commit), `pre-review` (`headSha` is the last commit before any review feedback, as imported benchmarks define it), or `seeded` (see below) |
| `seededFrom` | For a seeded case only: the source PR's first-pushed head, its merged head, and the seed patch applied to the merged head |
| `intent` | PR title and body as first written. Both arms see the same text. |
| `defects` | Known defects present at `headSha` (see below) |
| `knownFalse` | Claims about this diff that a human has confirmed are wrong (see below) |
| `exposure` | `public` or `private`. Gates which arms may see the case. |
| `tags` | Free labels: language, size bucket, domain |

A `Defect` has these fields:

| Field | Meaning |
|---|---|
| `file`, `lines` | Location at `headSha` |
| `description` | One sentence, plus an optional justification |
| `severity` | `info`, `minor`, `major` or `critical`, the scale Peanut Gallery findings use. An imported defect keeps its original value in `severityRaw`. |
| `scope` | `introduced` (this PR added it), `exacerbated` (this PR made an existing problem worse), or `pre-existing` |
| `tags` | Per-defect labels: `category`, `difficulty`, `context` (`diff-only`, `diff-plus-related`, `repo`) |
| `source`, `producer` | How it was found (table below). `producer` names the reviewer or tool that first raised it, when one did. |

| Source | How it is found | Bias |
|---|---|---|
| `fix-traced` | A later fix PR, blamed back to lines this PR introduced | None toward either tool. Preferred. |
| `review-caught` | A finding from the PR's own review that changed code before merge | Favours whichever reviewer was on the PR. Tagged so an analysis can exclude it. |
| `seeded` | A bug deliberately injected into a clean merged diff | None, but synthetic |
| `adjudicated` | A novel finding from an earlier experiment, confirmed by a human | Grows the ground truth over time |
| `benchmark` | A finding raised by another reviewer or tool, labelled by an external benchmark's maintainers | Favours reviewers that resemble the producers. `producer` is kept so an analysis can exclude or stratify by it. |

Recall counts only `introduced` and `exacerbated` defects. A `pre-existing` defect that an arm reports
is scored as a true finding, not as a miss when absent. The `context` tag lets a report compare arms
only on the defects their context could reach. A diff-tier persona is not charged for missing a
defect tagged `repo`.

A **known-false** entry has the same location and description fields as a defect, plus the reason it
is wrong. A candidate finding that the matcher pairs with a known-false entry is labelled `noise`
without going to the human queue. Imported benchmarks that label false positives supply these.

A seeded defect does not exist at any real commit. A seeded case therefore has `origin: seeded`, and
its `headSha` is a synthetic commit: the seed patch applied on top of the source PR's merged head.
`seededFrom` keeps the real provenance. A first-push case is never rewritten into a seeded one.

A case with no defects is a **clean control**. Clean controls measure noise.

A **corpus** is a versioned manifest of cases plus a snapshot of each case. The snapshot is a git
bundle holding `baseSha` and `headSha` with their full trees, plus the extracted diff. Any arm can
materialise a worktree from the bundle, including repo-tier personas and external tools that read
unchanged files. A repository with submodules gets one more bundle per submodule, holding every commit
its gitlinks pin at `baseSha` and at `headSha`. If a submodule commit cannot be fetched, `corpus add` rejects the case.
A bundle holds Git LFS pointers, not their contents, so the snapshot also stores the LFS objects
referenced at every pinned commit, submodules included. If an LFS object cannot be fetched,
`corpus add` rejects the case. Cases never
need a live checkout or network access once snapshotted.

### Arm

One complete reviewer under test. An arm is either internal or external.

An **internal arm** is a Peanut Gallery pipeline, fully specified by factor levels:

| Stage | Factors |
|---|---|
| Orchestrator | model, temperature, meta-prompt variant, context given (diff budget, conventions on/off, intent on/off), cap |
| Panel | mode (`fixed`, `auto`, `seedAndAuto`, `frozen`), seed personas |
| Brief | `orchestrator` (as produced), `lens-only`, `generic`, `swapped` (another arm's brief) |
| Reviewer | model, temperature, top-p/top-k, system-prompt variant, tier (diff or repo tools) |
| Verifier | on/off, model (today it always reuses the reviewer's model) |
| Synthesis | merge on/off, min confidence |

An **external arm** is a black box. It takes a case and returns findings. CodeRabbit is the first one.
An external arm declares the exposure it needs. A third-party service needs `public`.

### Experiment

```jsonc
{
  "id": "orchestrator-vs-reviewer-01",
  "corpus": "corpora/pg-public@v3",
  "cases": { "tags": ["csharp"], "exclude": { "defectSource": ["review-caught"] } },
  "trials": { "orchestrator": 3, "reviewer": 3 },  // a plain number for the other designs
  "design": "crossed-stages",          // or "factorial", "one-at-a-time"
  "base": "arms/seed-and-auto.json",  // the production arm all variants start from
  "factors": {
    "orchestrator.model": ["luna", "sonnet-5.5", "haiku-5.5"],
    "reviewer.model":     ["luna", "sonnet-5.5"],
    "brief":              ["orchestrator", "generic"]
  },
  "controls": ["panel:oracle", "panel:random"],
  "external": ["coderabbit-cli"],
  "scoring": "scoring/default.json",
  "sampleSet": "orchestrator-vs-reviewer-01",  // optional; defaults to id
  "budget": { "maxUsd": 120, "maxCalls": 4000 },
  "hypotheses": [
    "reviewer.model explains more recall variance than orchestrator.model"
  ]
}
```

`plan` expands it into cells (one per factor combination) and runs. For `factorial` and
`one-at-a-time`, `trials` is one number and runs are cell × case × trial. For `crossed-stages`,
`trials` names both stage counts, and the counts follow the formulas in
[Separating the orchestrator from the reviewers](#separating-the-orchestrator-from-the-reviewers).
The cost estimate and the budget check use the same expansion. `plan` prints the run count and the
cost estimate, and refuses to schedule a `private` case to an arm that needs
`public`. Before the first call, the harness writes the expanded plan and its hash. Results reference
that hash.

### Trace

Everything one run did, recorded as data:

- every model call: stage, request hash, model, messages, reply, usage, latency, attempt, failure
  class (reusing `FailureClassifier`)
- the orchestrator's raw candidates, the fence's accepted and rejected sets, and each persona's brief
- each persona's findings before and after verification, with the verifier's verdicts
- the synthesised findings

Scoring and reporting read traces only. Re-scoring never calls a reviewer or an orchestrator. It may
call the semantic matcher for a finding-defect pair that has no cached verdict under the current
scoring config hash (see [Scoring](#scoring)).

## Separating the orchestrator from the reviewers

This is the design's main reason to exist. The pipeline is a chain of stages, and each stage's output
is a value: the orchestrator yields a `PinnedPanel` (personas with briefs), and reviewers yield
findings. Because those outputs are values, the harness can **freeze a stage and replay it** under
different downstream stages.

The `crossed-stages` design runs in two passes:

1. **Panel pass.** For each case, run every orchestrator level `k` times (`trials.orchestrator`).
   Store each resulting panel as an artifact. Orchestrator noise and orchestrator choice are now both
   captured.
2. **Review pass.** For each stored panel, run every reviewer level `m` times (`trials.reviewer`)
   with the panel frozen.

With `O` orchestrator levels, `R` reviewer levels, `B` brief levels and `C` cases, the panel pass is
`C × O × k` orchestrator calls and the review pass is `C × O × k × R × B × m` review runs. `plan`
reports both numbers.

Each review trial carries a known (orchestrator, orchestrator-trial, reviewer, reviewer-trial)
tuple. The scores then decompose into a model of the form

```
recall ~ orchestrator + reviewer + orchestrator:reviewer + (1 | case) + (1 | panel) + residual
```

The `(1 | panel)` term is orchestrator run-to-run noise. The residual is reviewer run-to-run noise.
The report gives each component's share of variance, with intervals from a case-clustered bootstrap.

Brief experiments hold everything fixed except the user-turn brief:

| Brief level | What the reviewer receives |
|---|---|
| `orchestrator` | The brief as produced (lens, risk, focus) |
| `lens-only` | The lens name, no risk or focus |
| `generic` | A fixed "review this diff for defects" brief. The panel keeps its size. |
| `swapped` | The brief another orchestrator wrote for the same lens on the same case |

`orchestrator` vs `generic` measures what the starting context is worth. `swapped` holds the lens set
fixed while the wording changes, separating "chose the right lens" from "wrote a good brief".

Two reference panels give the orchestrator's panels something to be compared against:

- `panel:oracle`: hand-written from the case's known defects, one persona aimed at each. A strong
  reference, not a bound. Reviewer noise, and defects adjudicated after the oracle was written, can
  let another panel score above it.
- `panel:random`: the same number of personas, lenses drawn from a fixed pool.

The report shows the orchestrator's score beside both references, paired by case, with intervals.
It does not compute a normalised ratio. A per-case `(score − random) / (oracle − random)` is
undefined when the references tie and misleading when the oracle scores below random, and both
happen with stochastic reviewers.

## Scoring

### Matching findings to defects

A ladder, each verdict cached by content hash:

1. **Location.** A finding whose cited file matches and whose line range overlaps the defect within a
   window is a likely match. Location orders the work. It never rules a pairing out.
2. **Semantic matcher.** A fixed, strong judge model decides whether a finding describes a defect
   or a known-false entry. Every finding is checked against every defect and known-false entry in
   its case, likely matches first. A finding that cites a nearby call site or a broader range can
   still match. The judge runs at temperature 0, and its prompt is part of the scoring config hash.
   A finding matched only to a known-false entry is labelled `noise` and stops here. A finding
   matched to both a defect and a known-false entry is `ambiguous`. It goes to the human queue, and
   the human's verdict decides whether it counts toward recall or noise. Until then it counts toward
   neither, and the report shows the number of open ambiguous findings beside recall.
3. **Human adjudication.** Findings that match neither, and `ambiguous` findings, go to a queue. A
   human gives each one label:

   | Label | Meaning | Counts toward |
   |---|---|---|
   | `matches-defect <id>` | Describes a known defect of this case | Recall, as a match for that defect |
   | `true-novel` | A real problem no known defect covers. Becomes an `adjudicated` defect in the next corpus version. | Precision and novel true positives |
   | `noise` | Wrong, unverifiable or out of scope | Noise |
   | `duplicate-of <finding>` | Restates another finding from the same run | Whatever that finding counts toward, once |

   An `ambiguous` finding is resolved with `matches-defect` or `noise`.

   `duplicate-of` is a queue action, not a stored label. The label cache stores the target's
   resolved label (`matches-defect`, `true-novel` or `noise`) for the duplicate, so a later run
   scores it correctly even when the target finding is absent. Within any one run, findings that
   resolve to the same defect or the same novel issue count once.

Before any matcher result counts, a human-labelled calibration set is run through it. The report
states matcher agreement (Cohen's kappa) beside every result that depends on it. A matcher below the
configured agreement threshold fails the score step.

Labels are keyed by the case id plus a hash of the finding's normalised file, line range, title and
body. The same finding at the same location on the same case in a later run reuses its label. The
same text at a different location is a different finding. The same text on a different case is adjudicated
again, because ground truth is per case. The label cache and the adjudication queue use the same key.

### Metrics

| Metric | Definition |
|---|---|
| Recall | Matched / known `introduced` and `exacerbated` defects, severity-weighted and unweighted, sliceable by defect tag, `source` and `producer` |
| Precision | Matched + `true-novel` / all posted findings, over adjudicated findings |
| Novel true positives | Count of `true-novel` per case |
| Noise | Posted `noise` findings per case, reported separately on clean controls |
| Stability | Mean Jaccard of matched-defect sets across trials of one cell |
| Panel stability | Mean Jaccard of lens sets across orchestrator trials of one case |
| Cost | USD and tokens, split by stage (orchestrator, review, verify) |
| Latency | Wall-clock per stage |
| Failure rate | Runs with any failed persona, by `FailureClass` |

A case with no `introduced` or `exacerbated` defects, a clean control included, has no recall. It
is left out of recall aggregates and still counts toward noise.

The headline is recall at a fixed noise level, plus cost. Raw finding counts are never a headline
result. Earlier write-ups showed they mislead.

## External arms

An external arm implements one port: given a case snapshot, return findings with file, line, title
and body. The harness normalises them into the same `Finding` shape and scores them the same way.

The CodeRabbit adapter uses the CodeRabbit CLI. It materialises a worktree at `headSha` from the case
bundle, runs `coderabbit review --committed --base-commit <baseSha>` with plain output, and parses the
result. Its limits are the per-hour review quota and local authentication.

External arms cannot vary temperature or model, and may keep state
between reviews (CodeRabbit caches and learns). The adapter records the tool version, and the report
flags any external arm that reviewed the same case twice in one cache window.

Context differs between arms. CodeRabbit sees the whole repository, while a diff-tier persona sees
the diff and changed files. The report states each arm's context next to its results and does not
correct for it.

## Affected layers

| Project / area | Change type |
|---|---|
| `PeanutGallery.Core` | `PromptSet` value, with the current constants as its default. Brief override on `PanelComposition`. No other change. |
| `PeanutGallery.Engine` | Separate verifier model. No other change. The cache plugs into the existing `clientFactory` parameter. |
| `PeanutGallery.Eval` shell | Recording and caching `IChatClient`, a client factory that inserts it |
| `PeanutGallery.Eval` (new) | `Eval.Core`: Case, Arm, Experiment, Trace, plan expansion, scoring, statistics, all pure. Shell: corpus store, runner, external adapters. |
| `PeanutGallery.Cli` | `eval` verb group |
| Action image | None. `PeanutGallery.Eval` is not shipped in the action. |

## Core changes

- `PromptSet`: the orchestrator meta-prompt, `ConvenedSystemPrompt`, the brief wrapper, and the
  verifier prompt, as one value. `PromptSet.Default` holds today's strings exactly, so production
  behaviour does not change. A test asserts that.
- `PanelPlanner.BuildRequest`, `PanelComposition.ToPersonas`, and `SessionPlanner.Verify` take an
  optional `PromptSet`.
- `PeanutConfig` gains an optional `Verifier` model. Absent means the current behaviour: the
  reviewer's own model.
- `Eval.Core`: `ExperimentPlan.Expand`, `ExposureGate.Check`, `Matcher.Locate`, `Metrics.Compute`,
  `VarianceDecomposition.Fit`, `Bootstrap.Interval`, `ReviewBenchImport.Map`. All are total
  functions over values.

## Shell changes

- **Call cache.** Recording and caching sit at the `IChatClient` seam, not around `IReviewer`. A
  repo-tier `CompleteAsync` runs a tool loop of several model turns, and an `IReviewer` wrapper could
  only cache the whole loop. The harness passes `ChatClientReviewer` its own `clientFactory`, which
  places a recording and caching client beneath `UseFunctionInvocation`. Each model turn is then
  recorded and cached on its own. Tool results are deterministic, because tools read the case bundle.
- **Cache key.** `hash(sampleSet, model, sampling, messages, tools, runCoordinates)`. `sampleSet`
  defaults to the experiment id and is stable across resume. A replication takes a new `sampleSet`,
  so it draws fresh samples instead of replaying the first run. Experiments that should share
  samples, such as one that adds a factor to an earlier one, name the same `sampleSet` explicitly.
  The run coordinates are the case id, cell id, orchestrator-trial index and reviewer-trial index. Two orchestrator trials
  that happen to produce identical panels still get distinct reviewer samples. The coordinates are
  derived from the expanded plan, so they are the same on resume. A reply is written to the cache
  durably before the run continues. On resume, every call with a cached reply is skipped. A call
  that completed at the provider but stopped before its reply was written is issued again and paid
  for twice. That loss is bounded by the calls in flight, which the concurrency limit caps. Providers
  here offer no idempotency key to reconcile it.
- **Runner.** Takes the expanded plan, runs it with a per-provider concurrency limit, and appends one
  trace per run to an append-only ledger. It stops at the budget cap and reports what it did not run.
  It calls `ReviewRunner.RunAsync` with `Publish = null`, the same entry point `--preview` uses, so
  the harness exercises the production pipeline.
- **Corpus store.** A directory, outside this repository, holding manifests and snapshots. The
  results store is the same. Neither is ever committed here.
- **Adjudication.** `eval adjudicate` writes the unlabelled queue as a local HTML page or markdown
  sheet, and reads labels back.

## CLI

```
peanut-gallery eval corpus add    --repo <owner/repo> --pr <n> [--defect file:lines:desc] --store <dir>
peanut-gallery eval corpus trace  --repo <owner/repo> --since <date> --store <dir>   # fix-traced candidates
peanut-gallery eval corpus import reviewbench --checkout <ReviewBench clone> --store <dir>
peanut-gallery eval plan          <experiment.json> --store <dir>
peanut-gallery eval run           <experiment.json> --store <dir> [--max-usd <n>]
peanut-gallery eval score         <run-id> --store <dir>
peanut-gallery eval adjudicate    <run-id> --store <dir>
peanut-gallery eval report        <run-id> --store <dir> > report.md
```

`corpus trace` only proposes cases. A human confirms each defect before it enters a manifest.

## Imported benchmarks

`corpus import` turns a public benchmark into cases. Importing is a pure mapping from the benchmark's
files to `Case` values, plus the usual snapshot step. The first importer is
[ReviewBench](https://github.com/review-bench/ReviewBench): 219 public PRs, each with a
human-audited set of findings labelled true or false positive.

| ReviewBench | Case / Defect |
|---|---|
| `pr_key` | `id` |
| `nwo`, `pr_number`, `title`, `body` | `repo`, `pr`, `intent` |
| `base`, `head` | `baseSha`, `headSha`, with `origin: pre-review` |
| `language`, change size | case `tags` |
| mirror repo `review-bench/<owner>_<repo>` | the source the snapshot fetches from |
| (all public) | `exposure: public` |
| finding with `tp_fp: tp` | a `Defect` with `source: benchmark` and `producer` copied |
| finding with `tp_fp: fp` | a `knownFalse` entry, its justification as the reason |
| `scope`: `introduced-by-pr`, `exacerbated-by-pr`, `pre-existing` | `introduced`, `exacerbated`, `pre-existing`. `unrelated` findings are dropped. |
| `severity`: `low`, `medium`, `high` | `minor`, `major`, `critical`, with the original in `severityRaw` |
| `category`, `difficulty`, `context_required` | defect `tags`. `context_required` maps to `context`: `diff-only`, `diff-plus-related`, `repo`. |

The import is versioned by the ReviewBench commit it read. Its ground truth is the deduplicated
union of what earlier reviewers and tools found, so its recall measures agreement with those
producers. The report shows recall by `producer`, and an experiment can exclude producers that share
a model family with an arm under test.

## Requirements

- [ ] An experiment file plus a corpus fully determines the plan. Its hash is recorded before any call.
- [ ] Re-running an interrupted experiment makes no call whose reply was durably cached. Any call
      without a durably cached reply may be re-issued, including one whose reply arrived but was not
      yet written.
- [ ] Re-scoring makes no reviewer or orchestrator call. Matcher calls happen only for pairs without
      a cached verdict, and count against the budget.
- [ ] A `private` case never reaches an arm that requires `public`. Enforced in core, tested.
- [ ] `PromptSet.Default` reproduces today's requests byte for byte.
- [ ] `crossed-stages` reuses each stored panel across every reviewer level.
- [ ] Importing ReviewBench yields one case per manifest entry, and every golden finding becomes
      exactly one defect, one known-false entry, or one counted drop.
- [ ] Every report states trials per cell, the matcher's kappa, and each arm's context.
- [ ] Acceptance: the [auto-panel A/B](../auto-panel/ab-evaluation.md) and the
      [disproportion-lens A/B](../auto-panel/ab-disproportion-lens.md) re-run from experiment files,
      with no driver code.

## Rollout

1. Trace, call cache, Case, Arm, Experiment, and `eval run`/`plan` on a hand-entered corpus of the
   cases earlier A/Bs used. Acceptance test: reproduce the auto-panel A/B.
2. `PromptSet`, brief overrides, frozen panels, and the `crossed-stages` design.
3. Scoring ladder, adjudication queue, matcher calibration, metrics, and `eval report`.
4. `corpus import reviewbench`. It gives the first large public corpus, with known-false entries
   that keep adjudication small.
5. `corpus trace` and the fix-traced corpus.
6. External arms, starting with the CodeRabbit CLI adapter.

## Out of scope

- Online A/B on live PRs. Every run here is offline and posts nothing.
- Choosing a production default. The harness produces evidence. Each default change is still its own
  decision, recorded in the owning feature's ADR.
- A hosted dashboard. Reports are markdown.
- A mirror-PR transport for external arms (pushing cases to a scratch repository for a review bot).
  The CLI covers the same reviews without publishing case code. Revisit only if the CLI lacks a
  capability an experiment needs.

## Open questions

- [ ] Which model is the semantic matcher, and what kappa threshold gates it? *Owner: Charles Lee*
- [ ] What is the per-experiment budget ceiling by default? *Owner: Charles Lee*
- [ ] Where does the corpus and results store live, and how is it backed up? *Owner: Charles Lee*
- [ ] Is the CodeRabbit CLI quota on the available plan enough for the trial counts above, or does
      the external arm run once per case? *Owner: Charles Lee*

## Related

| Type | Link |
|------|------|
| Docs index | [`docs/INDEX.md`](../../INDEX.md) |
| Founding ADR | [`docs/adr/0001-functional-core-multi-shell.md`](../../adr/0001-functional-core-multi-shell.md) |
| Sibling ADR | [`adr.md`](adr.md) |
| Auto panel | [`../auto-panel/spec.md`](../auto-panel/spec.md) |
| Run metrics | [`../run-metrics/spec.md`](../run-metrics/spec.md) |
