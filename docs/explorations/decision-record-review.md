---
id: decision-record-review
type: exploration
status: decided
relations:
  related: [cited-decisions, auto-panel-adr, eval-harness-spec, adr-0003, decision-record-review-adr]
---

# Reviewing decision records

> **Decided.** The decisions are in [[decision-record-review-adr]] and the plan in [[decision-record-review-spec]]. A
> review of this survey changed several recommendations: record review runs as its own config, doctrine follows the
> persona, findings keep today's key, and evaluation uses planted defects. The ADR's Context lists the factual
> corrections. This survey is kept as written, apart from the claims corrected below.

## Problem

A decision record is cheapest to change before it merges. After that, other docs and code cite it, and in a repository
that runs [docket](https://github.com/charles8051/docket) a decision cannot be deleted or renumbered, only superseded.
The review a decision record gets before merge is therefore the one that matters most.

Peanut Gallery can review one today, but it reviews it as code. This document surveys what a review of a decision
record should produce, where the current pipeline works against that, and what would have to change. It feeds a later
feature spec and ADR.

## What a review of a decision record is for

A code review is convergent. It looks for the defects that are really there and drops the rest. A review of a decision
record is mostly divergent. The useful output is:

- an alternative the record did not consider, with the condition under which it would beat the chosen option;
- a claim about the code that is false ("nothing else calls this", "X does not exist");
- a consequence the record leaves out;
- a condition that would prove the decision wrong, so the record can say when to revisit it;
- a conflict with another decision, live or superseded;
- an answer, or a sharper version, of a question in the record's open questions.

A defect in the code-review sense, such as a typo or a broken link, is the least valuable part. Docket already checks
links and references.

## What happens today

A pull request that changes an ADR is reviewed like any other. Markdown is not in the default ignore list
(`DiffFilterPolicy.Default`), so the diff reaches the panel. Then:

| Stage | Behaviour | Effect on a decision record |
|---|---|---|
| Seed personas | Architecture and bug-hunter by default; this repo adds a contrarian | Only the contrarian questions premises |
| Doctrine | The proportionality clause (`PersonaPrompt.Compose`), "an empty list is valid" (each composer's protocol), "high precision" (persona prompts) | Pushes toward silence on an open question |
| Orchestrator | Convenes lenses for a hazard the change carries, always at the diff tier | Unlikely to convene a steelman, and cannot check a claim against the code |
| Verification pass | The persona argues against its own findings and refutes what it cannot ground, or cannot tell | An alternative is not grounded in that sense, so it is likely to be refuted |
| Anchoring | Dedup keys on file, line and normalised title; session memory keys on title | A rewrite of the record can produce duplicates across pushes |
| Output | A comment | The author's answer stays in the thread, not in the record |

None of this is wrong for code. It is the wrong default for this kind of document.

## The trigger

Some repositories let docs-only changes go straight to the default branch, because docs have no build to gate. A
decision record that takes that route is never reviewed.

Options:

| Option | Cost | What it gives up |
|---|---|---|
| Decision records always go through a pull request; other docs keep the shortcut | A repository rule, no code | Nothing for records. Small edits to a record need a PR |
| A push to the default branch that changes a record opens an issue and reviews it there | A new event path, and review on an issue rather than a diff | Review happens after merge, when changes cost the most |
| On-demand review of a path (`peanut-gallery review --doc <path>`) | A new CLI entry point | Nothing runs unless someone asks |

The first is the recommendation. It keeps review before merge, needs no code, and lines up with docket's permanence
rule. The third is worth having as well, for drafts that are not yet in a PR.

## Doctrine

The doctrine is shared by every persona, so a divergent reviewer still reads "an empty list is fine" and the
proportionality clause. A record review needs its own variant, selected by what the change touches, and composed by
`PersonaPrompt.Compose` like the current one.

The variant keeps the discipline that makes code findings worth reading. It changes what a finding must name:

- **An alternative is a finding only if it names the condition under which it beats the chosen option.** "Consider
  event sourcing" is not a finding. "Event sourcing wins if two shells must replay history, and the desktop spec says
  they will" is.
- **A claim about the code is a finding only after it is checked.** Quote what was found, or say it was not found.
- **A falsifier names something observable.** "If more than one shell writes sessions" qualifies. "If requirements
  change" does not.
- **Something the record already addresses is not a finding.** Read the alternatives and consequences sections first.

The proportionality clause still applies, reworded for decisions: the cost of revisiting is weighed against the risk.

## Verification

The adversarial pass is fail-open and asks whether a finding can be defended. For a record it should ask two narrower
questions:

1. Does the record already address this? Refute if so, and quote where.
2. Is each factual claim about the code true? Refute a claim that the code contradicts.

An alternative that passes both is upheld, even if the skeptic prefers the chosen option. Preferring the chosen option
is the author's call, made in the record.

## Grounding

Checking a record's claims against the code is the highest-yield thing a reviewer can do. "Read the cited line" plays
the same role in code review. That needs repository tools, which only agent-tier personas have. Convened personas are
pinned to the diff tier (`PanelComposition.ToPersonas`, discussed as a corollary in [[adr-0003]]), so an
orchestrator cannot grant filesystem access to a persona it invented.

Options:

- **A fixed agent-tier persona for records.** Configured by the operator, so the tier pin is untouched. The
  orchestrator still convenes diff-tier lenses on top.
- **Attach the code a record names.** Resolve the paths and symbols a record mentions and attach them, as
  [[cited-decisions]] does in the other direction. Cheaper than tools, and it misses claims about code the record does
  not name, which are the ones most likely to be wrong.

The first is the recommendation. The second can follow if the agent tier proves too expensive.

## Other decisions as context

The sibling records matter more than the diff. A new decision can contradict a live one, quietly reopen a superseded
one, or duplicate one under another name. `docket check --graph` lists every doc and decision with its status, its
`Superseded-by` chain and its relations. A "prior decisions" persona given the titles and status of every decision,
and the text of the ones the record relates to, can report those conflicts. The graph is generated from the checkout,
so it carries the same trust as the diff and goes in the user turn ([[adr-0003]]).

`docket delta --since <base>` says which decisions a change adds, retitles, supersedes or removes. It does not report a
body rewrite under the same title, so it cannot tell a reworded decision from an untouched one.

## Anchoring

A line anchor in a record moves with every edit the review prompts. Docket gives every decision a stable id, so a
finding about a decision can be keyed to `auto-panel-adr/D3` instead. An open question can be keyed by its checkbox
text, which is stable until it is answered. Dedup and the session's carried-forward findings would key on the same
thing, so a finding survives a rewrite of the section it is about.

A finding about the record as a whole, such as a missing consequence, keys on the doc id.

## Output

The finished product of a record review is a better record. When an author answers a finding ("considered, rejected
because..."), the answer belongs in the record's rejected-alternatives section, where docket keeps it with the
decision. Left in the thread, it is lost on merge.

Options, from least to most change:

1. The reviewer asks the author to add the answer to the record, and keeps the finding open until the diff shows it.
2. The reviewer replies with a GitHub suggested change that adds the text.
3. The reconcile turn drafts the suggestion from the author's reply.

Option 1 needs only a doctrine sentence and is the place to start. Options 2 and 3 need line anchors for the
suggestion, which conflicts with keying findings on decision ids. The finding keeps its decision key, and the
suggestion is placed on the section's current lines at render time.

## Personas

Lenses an orchestrator could convene, or an operator could seed:

| Lens | Asks |
|---|---|
| Steelman | What is the strongest alternative, and when does it win? |
| Falsifier | What observation would show this decision is wrong, and does the record say to revisit then? |
| Ground truth | Are the record's claims about the code true? (agent tier) |
| Prior decisions | Does this contradict, reopen or duplicate another decision? |
| Consequences | What does this cost later that the record does not mention? |

The contrarian persona already questions premises. It overlaps with the steelman, and an A/B should decide whether
both are needed.

## Measurement

The eval harness ([[eval-harness-spec]]) scores findings against known defects. A record has no known defects, so that
metric does not apply. Candidate measures:

- **Adoption.** The record changed in response to a finding, matched by decision id.
- **Rebuttal quality.** The author answered with a reason the record did not already give. A reason it did give means
  the finding was redundant.
- **Hindsight.** For records that were later superseded, whether the panel, run on the original PR, named the reason
  they were superseded. This is the closest thing to ground truth, and the records in this repository's history are a
  small first set.

Hindsight cases fit the harness's case format: the first-push commit of the record and, as the known item, the
superseding decision's stated reason.

## Recommendation

In order:

1. Route decision records through pull requests (repository rule, no code).
2. Add the record doctrine and the two-question verification, selected when a change touches a decision record.
3. Add a seeded agent-tier ground-truth persona for records.
4. Run a hindsight A/B on superseded records: current panel against steps 2 and 3.
5. If the A/B shows value, add docket graph context, decision-id anchors and suggested changes, in that order.

## Open questions

- [ ] How does the pipeline decide that a change touches a decision record? A path glob in config, the docket type in
      frontmatter, or the orchestrator?
- [ ] A PR that changes both code and a record gets which doctrine? One per persona, or one per file?
- [ ] Does the record review need a separate comment from the code review on the same PR?
- [ ] Are there enough superseded records with a stated reason to make the hindsight A/B worth running?
