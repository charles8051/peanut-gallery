---
id: stateful-sessions
type: feature-spec
---

# Feature Spec: Stateful PR review sessions

## Status
**Implemented.**

| Field        | Value        |
|--------------|--------------|
| Author       | Charles Lee  |
| Created      | 2026-06-25   |
| Last Updated | 2026-06-25   |

## Purpose

Make each reviewer **persistent across a PR's pushes**: it remembers what it already
flagged, comments on what changed since the last push, and confirms fixes — instead
of re-reviewing the whole diff cold every time. Faster, more thorough, cheaper.

## The key idea: session = persisted state, not a live process

The runner is ephemeral (a fresh job per push), so the "session" is **data we
persist and replay**, not a resident process. Each push: load the persona's saved
`ReviewSession`, send only the **delta since its last-reviewed SHA** plus its carried
summary + open findings, advance one turn, save the new state. No always-on infra.

Provider prompt-caching is a *bonus* speedup when pushes are close together (TTLs are
minutes); the durable win is the incremental conversation, which holds regardless of
cache state.

## Where state lives

Inside the persona's PR comment — the comment **is** the per-(PR, persona) datastore.
A base64-encoded `ReviewSession` (last SHA, turn, running summary, open findings) is
appended in a hidden `<!-- pg-state:1:… -->` blob after the visible review. No
external store; it dies with the PR. Extends the existing marker-based `CommentSync`.

## Affected layers

| Project / area              | Change type |
|-----------------------------|-------------|
| `PeanutGallery.Core`        | new pure `ReviewSession`/`SessionUpdate`, `SessionUpdateParser`, `SessionCodec`, `SessionPlanner` (Mealy step), `SessionCommentRenderer`; `FindingsParser`/`CommentRenderer` refactored to share helpers |
| `PeanutGallery.Engine`      | `IReviewer.CompleteAsync` (raw model call, throws on failure) on `ChatClientReviewer` + `StubReviewer` |
| `PeanutGallery.Cli`         | `review-pr` is now session-stateful; `GitHubClient` gains PR head/base + compare-diff |

> ADR-0001 held: the session logic is a pure Mealy core (`SessionPlanner.Advance` +
> `SessionUpdateParser`/`SessionCodec`); the shell owns the clock, GitHub IO, and the
> model call.

## Flow per push (`synchronize`)

1. Get the PR head SHA; read each persona's prior session from its comment.
2. If a persona already reviewed this exact head → skip (nothing new).
3. Diff = full PR diff on turn 1, else `compare(lastSHA...head)` (fall back to the
   full PR diff on a force-push), restricted to the files the PR itself changes (see
   [Updates from the base branch](#updates-from-the-base-branch)). If nothing is left
   and no comment is addressed to the panel, the session moves to the new head without
   a model call: findings stand, and the comment is re-rendered at the new SHA so the
   gate sees this head reviewed.
4. `SessionPlanner.Advance(prior, delta)` → model call → `SessionUpdateParser` →
   new session + a living comment (current findings + "resolved since last push").
5. On a model/provider failure: render a failure note but **do not advance** the
   session, so the next push retries from the same SHA.
6. Embed the new state in the comment and upsert in place.

## Updates from the base branch

When a PR branch is updated from its base (a merge of `main`, or GitHub's "Update
branch"), the last reviewed SHA is an ancestor of the merge, so `compare(lastSHA...head)`
carries every change the base brought in. Reviewing those as the PR's own work raises
findings on code the author did not write and cannot reasonably fix (#87).

`PullRequestScope.Restrict` (Core) narrows a continued turn's delta to the files that
appear in the PR's cumulative diff (`compare(base...head)`, the run's `Baseline`, which
each shell already resolves once per run). A renamed file matches on either its old or
its new path.

Absence from the cumulative diff at the new head does not prove a file is the base's. A file
the PR changed earlier and has now reverted (deleted again, or restored to the base's version)
is absent too, and the reversal is the PR's own work that other files may depend on. So when
the filter would drop anything, the runner fetches the PR's cumulative diff at the last
reviewed SHA (`compare(base...lastSHA)`, through the `PriorBaselineSource` seam, once per
distinct SHA per run) and keeps every delta file that appears there. A turn with nothing to
drop pays no extra call. Files the persona's open findings point at are also always kept.

The runner applies the filter before `DiffFilter` (and to the shrink ladder's retries);
`OwnRemovals` still reads the unrestricted delta, because its arithmetic needs a complete
diff. Every failure keeps the whole delta: a missing or unusable cumulative diff at either
SHA (failed fetch, no base ref, a parse with no files), or a stored SHA that is not a commit.

**Residual:** the filter is file-level. A file both the PR and the base changed keeps the
base's hunks in the delta. Removing those needs an interdiff of the two cumulative diffs.
The two cumulative diffs are each compared against the base branch by name, so if the base
moves between those two calls they can use different merge bases. That window is the time between
two API calls in one run. In that window the filter can review base files or skip files the PR reverted
for that one turn, possibly several of either.

## Tests

Core: codec round-trip (incl. null SHA / no-state), update parser, planner first-vs-
continued + agent tool note, living-comment render (resolved only from turn 2),
`PullRequestScopeTests` (base-only file dropped, renames, a file both sides touched, a file
the PR reverted kept via the diff at the last reviewed SHA).
Engine: `BaseMergeDeltaWiringTests` (base files kept out of the prompt; a base-only head
carries the session forward with no model call; a reverted file reaches the reviewer; the
diff at the last reviewed SHA is fetched only when something would drop, and a failed fetch
keeps the whole delta).
Offline `review-pr --diff … --dry-run` exercises the wiring.

## Out of scope / follow-ups

- Explicit provider `cache_control` markers (Anthropic) / cache-aware prompt ordering
  to realize prompt-cache savings on rapid pushes — provider-specific, via
  `ChatOptions.AdditionalProperties`.
- A periodic full re-review every K turns as a safety net against incremental drift.
- Persisted agent-tier repo index for cross-push warmth.

## Related
| Type | Link |
|------|------|
| Docs index | [`docs/INDEX.md`](../../INDEX.md) |
| PR review shell | [`docs/feature-specs/github-pr-review/spec.md`](../github-pr-review/spec.md) |
| Founding ADR | [`docs/adr/0001-functional-core-multi-shell.md`](../../adr/0001-functional-core-multi-shell.md) |
