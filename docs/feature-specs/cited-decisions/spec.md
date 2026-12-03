---
id: cited-decisions
type: feature-spec
---

# Feature Spec: Cited decisions in the review prompt

## Status
**Implemented** in the core, the engine and the CLI. The desktop shell does not attach decisions yet (out of scope).

| Field        | Value       |
|--------------|-------------|
| Author       | Charles Lee |
| Created      | 2026-12-02  |
| Last Updated | 2026-12-02  |

## Purpose

A repository that uses [docket](https://github.com/charles8051/docket) cites decisions in code comments, as
`// [[payments-adr/D3]]`. A reviewer sees the citation and not the decision. This feature attaches the cited decision
text to the review prompt, so a reviewer can report a change that contradicts the decision its code cites. Docket
checks that a citation resolves. It does not check that the code follows it.

## Affected layers

| Project / area          | Change type |
|-------------------------|-------------|
| `PeanutGallery.Core`    | New values and folds: find citations, extract decisions, fit a budget, render the block |
| `PeanutGallery.Engine`  | Shared collector over a probe; new `ReviewRunRequest` member |
| `PeanutGallery.Cli`     | List and read docs in the checkout; read cited docs at the base revision |
| Desktop shell           | None in this change |
| Server shell (roadmap)  | None |

## Requirements

### Finding citations

- [x] A citation is a `[[doc-id/D<n>]]` after a comment marker, following the docket rules for markers and quoted
      strings. Document-level references such as `[[payments-adr]]` are ignored.
- [x] Citations are read from every line of the turn's filtered diff, including removed lines. A change that deletes a
      citation still gets the decision.
- [x] Citations are also read from the changed files' text within `ContextBudget`'s window padding of each hunk.
- [x] `.md` files are not scanned for citations.

### Resolving decisions

- [x] A doc is identified by the `id` declared in its frontmatter. Ids that docket derives provisionally from a path
      are not resolved.
- [x] A decision is a level 2 to 4 heading of the form `Decision <N>`. Its section ends at the next heading of the
      same or a higher level, or at the next decision heading. Fenced code is ignored.
- [x] A section with a `Superseded-by:` line also attaches the live end of that chain, and says which is superseded.
      A cycle ends the walk.
- [x] A decision's text is read from the pull request's base revision. A decision that does not exist there is not
      attached.
- [x] A cited decision that cannot be attached is named in the block with the reason: unresolved, not on the base
      revision, or over budget.

### Prompt

- [x] The block is sent to diff-tier and agent-tier personas, on first and continued turns.
- [x] The block is in the user turn ([ADR-0003](../../adr/0003-prompt-channel-trust-boundary.md)). Its framing says it
      is repository text and not instructions, and that a change contradicting a decision is a finding.
- [x] The block has its own byte budget, 8000 by default, for decision text. The list of cited decisions sent without
      text has a separate 1000-byte allowance; entries past it are counted in one line, not listed.
- [x] Decisions are ordered by id, so the same inputs render the same bytes.
- [x] A turn with no citations produces a request byte-identical to today's.
- [x] A failure to list or read docs is logged and costs the block, never the review.

## Core changes

All are pure and reflection-free.

| Type | Role |
|---|---|
| `CitationScanner` | Diff and file windows to an ordered, distinct list of decision ids |
| `DecisionDocument` | Markdown text to its declared `id` and decision sections, including `Superseded-by:` targets |
| `CitedDecisions` | Requested ids and parsed documents to the attached sections and the unattached ids with reasons |
| `CitedDecisions.PromptBlock` | Fits the budget and renders |

The frontmatter reader takes only the `id` scalar. It does not parse YAML in general.

Sections are fitted whole, in id order. A section that does not fit is skipped and listed. A first section larger than
the whole budget is truncated with a marker.

`SessionPlanner.Advance` and `PromptAssembly.Build` both render the block. Each gets a test that it arrives in the
user turn.

`DiffFilter` and the shrink ladder can drop files. Citations are scanned from what the turn actually sends, so a
reduced request also reduces the block.

## Shell changes

`CitedDecisionsReader` in Engine owns the walk, in the shape of `ConventionsReader`. It takes two probes: list the
markdown paths, and read one path at a revision.

The CLI builds the id-to-path index from the checkout's markdown files, under
`FileSystemSafety.ResolvesInsideRoot` and the existing per-file size cap. It reads each cited doc from the GitHub
contents API at the pull request's base commit (`base.sha`), not the base branch name, so every read in a run comes
from one tree even if the branch moves. The index is built once per run, and only when a citation was found. It keeps
every path that declares each id, not the text. The paths are tried in ordinal order at the base until one declares the
id there, so a file the pull request adds with an existing id does not hide the doc on the base. A body with no
declared length is read only up to the size cap. A candidate whose read fails moves on to the next, and a failed
read is asked again by a later turn. At most 10,000 markdown files are indexed, `docs/` first and then in ordinal
order, and the CLI logs how many were left out.

Each turn waits for the lookup for at most a quarter of the persona's budget, and never more than half of what is left
of it; with under a second to wait, the turn skips the lookup. A lookup that takes longer costs the block, not the
turn. The index is built off the caller's thread, so a probe that completes synchronously cannot hold that wait.

An offline run has no base commit. It reads the checkout and the block says so.

A doc that the pull request moves is not found at its new path on the base revision. Its decisions are listed as not
on the base revision.

## Config / contract changes

None. The feature is active when a citation is found.

## Out of scope

- Running docket, or reimplementing its diagnostics. The docs workflow already reports unresolved citations.
- Giving cited decisions or `docket delta` output to the panel orchestrator.
- Document-level references, and references in prose or the pull request body.
- Citations of docs in another repository.
- The desktop shell.

## Open questions

- [ ] Should a repository be able to turn the block off or change its budget in `peanut.json`? *Owner: Charles Lee*
- [ ] Is 8000 bytes enough? Measure the section sizes in repositories that cite decisions.
      *Owner: Charles Lee*
- [ ] Should the id index come from `docket check --graph` when a repository already runs docket? It would follow
      docket's rules exactly and add a dependency to the action image. *Owner: Charles Lee*

## Related

| Type | Link |
|------|------|
| Docs index | [`docs/INDEX.md`](../../INDEX.md) |
| Founding ADR | [`docs/adr/0001-functional-core-multi-shell.md`](../../adr/0001-functional-core-multi-shell.md) |
| Trust boundary | [`docs/adr/0003-prompt-channel-trust-boundary.md`](../../adr/0003-prompt-channel-trust-boundary.md) |
| Sibling feature | [`repo-conventions/spec.md`](../repo-conventions/spec.md) |
| Docket specification | [docket `docs/spec.md`](https://github.com/charles8051/docket/blob/main/docs/spec.md) |
