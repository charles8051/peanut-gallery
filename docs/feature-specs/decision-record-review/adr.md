---
id: decision-record-review-adr
type: feature-adr
relations:
  implements: [decision-record-review-spec]
  related: [decision-record-review, auto-panel-adr, conversation-modes, eval-harness-adr]
---

# ADR: Decision record review

**Status:** Draft
**Date:** 2026-12-02
**Deciders:** Charles Lee
**Feature:** [Decision record review](spec.md)

---

## Context

The exploration [[decision-record-review]] surveyed how the panel should review a decision record rather than code. A
four-lens review of that exploration corrected several of its claims and changed its recommendations. The corrections
that the decisions below depend on:

- Dedup keys on file, line and normalised title (`FindingSynthesis.KeyOf`, [[auto-panel-adr/D7]]). Session memory
  keys on title alone, so a line that moves costs dedup, not the finding's identity across turns.
- The shared doctrine is spread over three places: the proportionality clause in `PersonaPrompt.Compose`, "an empty
  list is valid" in each composer's protocol, and "high precision" in persona prompts and `ConvenedSystemPrompt`.
- The verification pass is self-verification. `SessionPlanner.Verify` appends a turn to the persona's own request and
  keeps its tier, so an agent-tier persona verifies with its repository tools. Per finding it refutes when it cannot
  tell. It is fail-open only when the verdicts are missing or unreadable.
- The orchestrator convenes lenses for "a hazard the CHANGE carries". It is unlikely to convene a steelman, and a
  convened persona runs under `ConvenedSystemPrompt`'s concrete-failure bar.
- `docket delta` reports a decision only when it is added, superseded, removed or retitled. A rewritten body under the
  same title appears nowhere.
- No decision in this repository carries `Superseded-by:`. A hindsight evaluation here has no cases.
- `PanelPlan.MaxPersonas` is 4, and personas have no path filter. A seeded record persona would run on every pull
  request and take a slot from a convened lens.

## Decision 1: Decision records are reviewed before merge, in a pull request

A change that adds or edits a decision record goes through a pull request in any repository that wants it reviewed.
Other docs may keep a direct-to-default-branch route.

A record is cheapest to change before it merges. After that, code and docs cite it, and docket's permanence rule
allows only supersession. Review after merge, on an issue or a push, arrives when a change costs the most.

Fork pull requests are refused before review (`Commands.cs`), so they get no record review. A record from a fork is
reviewed by a human or re-proposed from a branch in the repository.

## Decision 2: Record review runs as its own configuration and workflow

Record review is a second `peanut.json`-shaped config, run by a second workflow whose `paths:` filter matches the
repository's decision records. It is not a mode of the main panel.

The action already takes a `config` input, so this needs no core change to start. It keeps the record reviewers off
every code pull request, which a seeded persona in the main config cannot do: there is no path filter, and the panel
cap would cost a convened lens on every run. It also answers which changes count as records without a model: the
workflow's path filter decides, never the orchestrator. The orchestrator reads the untrusted diff, and choosing
reviewers from it is the selection power [[adr-0003]] keeps away from untrusted text.

The two workflows share a pull request, so the record config:

- uses `panel: fixed`, so it writes no panel pin;
- uses `comment: perPersona`, with persona ids distinct from the main config's, so comment markers and sessions do not
  collide;
- does not post a commit status, which would overwrite the main review's required check;
- uses its own concurrency group with GitHub's default `queue: single` and `cancel-in-progress: false`.

With `queue: single`, a group holds one running and one pending run, and a newer pending run cancels the older one. The
record workflow runs on pull request events, not comments. Most are pushes, and `opened`, `reopened` and
`ready_for_review` each review the head at that moment. So the run that is cancelled is usually for an older head,
which supersession would skip anyway, or for the same head the newer run reviews. `queue: max`, which keeps every
pending run, would queue obsolete reviews ahead of the current one.

GitHub orders runs by when they reach the group and does not guarantee that order follows the pushes. If an older
push's run arrives last, it cancels the newer pending run, then exits through supersession, and the current head gets
no record review until the next push. The record workflow posts no status, so the cost is a missing review comment on
that head, visible because the comment names the head it reviewed. If a merged record pull request is found whose record
comment did not review its final head, the workflow moves to `queue: max`.

A group shared with the main workflow was considered, to serialize the two writers of the per-pull-request metrics
ledger. It would make the main review, and the required `peanut-gallery` status, wait behind a record review. An
agent-tier record run is the slowest run on the pull request, and stale runs hold their place in the queue until they
start and exit through supersession. That delays every review to protect a metrics line. With separate groups, two runs
that finish together can lose one run's ledger entry. The ledger is best-effort here, and each run still prints its
`PG_METRICS` line in the job log.

A single config with path-filtered assignments is the alternative. It needs a new config field and a routing fold, and
nothing yet shows that record review is worth that. It can replace this decision if record review proves out and two
workflows become a maintenance cost.

## Decision 3: The record doctrine follows the persona, not the change

A persona declares which doctrine it runs under. The default is today's code doctrine. Only a persona that declares
the record doctrine gets it, whatever the change touches.

A doctrine chosen per change would alter every code reviewer's prompt when a pull request also edits a record, split
the shared prompt prefix that the cache depends on, and could flip between turns of one session while its findings
carry over. A doctrine chosen per file is impossible: a request has one system message.

Until the field exists, a record persona's `systemPrompt` carries the record rules (Decision 4) as operator text in
the system message. The shared code doctrine is still appended, which is acceptable for the experiment in phase 1 of
the spec and is what the field removes.

## Decision 4: What the record doctrine asks for

The record doctrine replaces the code doctrine's three parts for personas that declare it:

- **An alternative is a finding only if it names the condition under which it beats the chosen option.** The
  condition is an observable fact about the repository, its users or its cost.
- **A claim about the code is a finding only after it is checked.** The finding quotes what was found, or says it was
  not found.
- **A falsifier names something observable** that would show the decision is wrong.
- **Something the record already addresses is not a finding.** The reviewer reads the record's alternatives and
  consequences first.
- **An empty list is still valid.** A record that holds up gets no findings.
- **Proportionality is weighed against revisiting.** The cost of reopening the decision is weighed against the risk
  the finding names.

The first rule is the record's version of the code doctrine's concrete-failure bar. Without it a divergent reviewer
produces unbounded generic alternatives.

## Decision 5: Record verification asks two questions and still refutes when unsure

A persona under the record doctrine verifies with a record-specific prompt. For each finding:

1. Does the record already address it? Refute, quoting where.
2. Is each factual claim about the code true? Refute a claim the code contradicts.

A finding that cannot be grounded is still refuted, as today. An alternative is grounded by its stated condition, not
by being true in the sense a bug is.

**Amends [[auto-panel-adr/D5]].** That decision keeps the verifier constant while the finder panel varies. The
verifier is now constant per doctrine. Code personas keep today's prompt byte for byte, so the stable contract D5 gave
the code panel is unchanged.

Upholding every alternative that passes the two questions was considered and rejected. It removes the only filter on
divergent findings, and [[auto-panel-ab-proportionality-clause]] found that a prompt damper alone does not hold back
noise.

## Decision 6: The record reviewer is an operator-configured agent-tier persona

Superseded-by: [[adr-retire-agent-tier/D1]]

The record config seeds one persona at the agent tier. Its review and its verification both have repository tools,
because `SessionPlanner.Verify` keeps the request's tier. Checking a record's claims against the code is the most
valuable thing it does, and it needs to grep and read.

The pin that keeps convened personas at the diff tier (`PanelComposition.ToPersonas`) is unchanged. The record panel is
fixed, so nothing is convened.

Tool output is read from the pull request's head checkout, which the author controls. It is user-turn data under
[[adr-0003]], as the diff is. An agent-tier record persona reaches nothing a code agent-tier persona cannot.

A diff-tier persona given the code the record names was considered. It is cheaper and misses claims about code the
record does not name, which are the ones most likely to be wrong. It is the fallback if the cost measured in the spec
is too high.

## Decision 7: Findings keep today's key; no decision-id anchors yet

Findings on a record are keyed by file, line and normalised title, as every finding is. Keying them on a decision id
was considered and is deferred.

Session memory already keys on title, so a rewritten section costs a duplicate at worst. A key of decision id alone
would merge distinct findings about one decision, the over-merge [[auto-panel-adr/D7]] rejected. Adding the decision
id to the key is worth revisiting if measured duplicates on record pull requests become a reader complaint.

## Decision 8: An author's answer goes into the record, and the finding follows today's rules

When an author answers a finding in the thread, the reviewer asks for the answer to be added to the record's
alternatives or consequences, so it outlives the pull request. The finding is withdrawn or kept by the existing
conversation rules.

A `pull_request` path filter matches the pull request's whole diff against its base, not the latest push. The record
workflow therefore runs on every push to a pull request that changes a record, including a code-only push, and reads
the author's answer on the next push when the answer is addressed to the panel.

When a push removes the pull request's last record change, the workflow stops running and the record reviewer's
comment keeps its last findings. The comment names the head it reviewed, so the reader can see it is out of date. The
finding is about text no longer in the pull request, so leaving it costs a stale comment, not a wrong merge gate: the
record workflow posts no status.

A comment
trigger is deferred: `issue_comment` has no path filter, so the record workflow would wake on every pull request's
comments and start a first review of code-only changes. A record panel in `perPersona` mode also gets no remove-only
reconciler; a comment turn falls back to the full panel, which for a one-persona panel costs the same single turn.

The reviewer does not hold a finding open until the record changes. That would override the author's power to
withdraw a finding by explanation ([[conversational-reviewer]]). It does not draft record text either. The
comment-driven turn can only remove findings ([[conversation-modes]]), and drafting from an untrusted reply is the
authoring power that rule denies. Suggested changes would also need pull-request review comments, which nothing posts
today.

## Decision 9: Record review is measured with planted defects

The evaluation plants defects in real records and scores whether the record panel finds them, using the harness in
[[eval-harness-adr]]. A planted defect is one of:

- a false claim about the code;
- a deleted alternative that the record's decision depended on;
- a removed consequence that the code makes visible;
- a contradiction with another live decision.

Each has a location in the record and fits the harness's `seeded` ground-truth source and its `introduced` scope.
Hindsight cases from superseded records were the exploration's proposal. This repository has none, and their
superseding text risks leaking what the model is asked to find.

The harness needs the doctrine as a member of `PromptSet` ([[eval-harness-adr/D2]]), with a byte-identical default,
before a doctrine arm can run.

## Decision 10: The record reviewer answers or sharpens open questions

**Amends [[decision-record-review-adr/D4]] and the path set in [[decision-record-review-adr/D2]].** The record doctrine
gains a seventh rule, and the record workflow also runs on feature and service specs.

The exploration [[decision-record-review]] listed "an answer, or a sharper version, of a question in the record's open
questions" as one of a record review's useful outputs. D4 left it out. In this repository, open questions live in a
feature's `spec.md`, not its `adr.md`, so the record reviewer never saw them.

The rule. An open question in the diff of a decision record or a spec is a finding only when the reviewer does one of
these:

- **Answers it**, naming the evidence: code, another decision, or a measurement in the diff or the context shown
  with it, quoted.
- **Sharpens it** into a question with an observable answer, naming what would settle it.
- **Shows it is already answered** in the diff or the context shown with it, quoting where.

An answer without evidence is not a finding. The reviewer sees only the diff and the context shown with it, so an answer that exists only in an
unchanged file is out of its reach. An alternative offered as an answer meets D4's first rule: it names the
condition under which it wins. In a spec, the reviewer reviews only the open questions section. The rest of a spec is
a living document and stays with the code panel.

The record workflow's `paths:` adds `docs/feature-specs/**/spec.md` and `docs/service-specs/**/spec.md`. The workflow
then runs on most feature pull requests. That is acceptable only at the diff tier, where a record run cost about as
much as one code persona on #110: 5k input tokens. An agent-tier record run on every feature pull request is not. The `ignoreGlobs` that keep `src/**` and `tests/**` out of the record
reviewer's diff are unchanged.

Verification ([[decision-record-review-adr/D5]]) applies as written. An answer whose quoted evidence the code or the
record contradicts is refuted.

**Alternatives.** A separate open-questions persona in the record config was considered. It would split one turn into
two for most record pull requests and duplicate the record doctrine in a second prompt. It wins if the two kinds of
finding interfere: if adding this rule measurably lowers the record reviewer's hit rate on D9's planted defects.

Leaving specs out of the path set and reviewing only open questions inside `adr.md` was considered. No record in this
repository has an open questions section, so it would change nothing.

**Revisit when** more than half of open-question findings on a sample of pull requests are answered by the author
with "not yet known" or an equivalent. The rule is then producing speculation, not answers.
