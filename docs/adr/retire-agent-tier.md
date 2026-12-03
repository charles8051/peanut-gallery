---
id: adr-retire-agent-tier
type: adr
relations:
  related: [adr-0001, adr-0003, decision-record-review-adr, persona-management-adr, engine-reviewer]
---

# ADR: Retire the agent review tier

## Status

Proposed. Numbered at merge, per the process in [`README.md`](README.md).

Supersedes [[decision-record-review-adr/D6]]. Amends the tier mapping in [[persona-management-adr/D3]].

## Context

A persona runs at one of two tiers (`ReviewTier`). A diff-tier persona sees the filtered diff and the file windows
around its hunks. An agent-tier persona also gets three read-only tools over the checkout, `read_file`, `grep` and
`glob` (`RepoTools`), and calls them in a loop before it answers.

What the agent tier carries today:

- `RepoTools.cs` (278 lines) in the Engine.
- A branch on `Tier` in `PromptAssembly.BuildSystemPrompt`, in `SessionPlanner`'s protocol, in `ChatClientReviewer`
  (tools, and why JSON mode is diff-tier only), and in `PanelCodec.ParseTier`.
- The built-in Contrarian (`BuiltInPersonas.Contrarian`), which is the only built-in at the agent tier and is left
  out of `DefaultReviewers` for that reason.
- The subagent importer's rule that a `tools` key means agent tier ([[persona-management-adr/D3]]).
- The record reviewer ([[decision-record-review-adr/D6]]).

Convened personas are already pinned to the diff tier (`PanelComposition.ToPersonas`). Every operator config we know
of seeds diff-tier personas only, including this repository's own `peanut.json`, which runs the Contrarian at the
diff tier on purpose. In practice the record reviewer is the agent tier's only user.

Two trials on #109 and #110 planted the same four defects in a decision record and ran the record reviewer at each
tier:

| | Agent tier | Diff tier |
|---|---|---|
| Planted defects found | 2 of 4 | 2 of 4 |
| Found only by this tier | A false claim about the code | A removed consequence |
| Input tokens | 144k | 5k |
| Wall time | 31 s | 18 s |

The first run of the agent-tier record reviewer, on #108, read 387k input tokens and found nothing. The one thing the
agent tier did that the diff tier could not was check a claim against code outside the diff. It cost about 29 times
the diff tier to do it once. Each arm ran once, with one case per defect kind, so the hit rates are not
distinguishable. The cost difference is consistent across all three runs.

## Decision 1: There is one review tier

Every persona reviews the diff and the context the core attaches to it. No persona gets repository tools. Context a
reviewer needs beyond the diff is chosen by the core and placed in the user turn, as [[cited-decisions]] does for
cited decisions and [[repo-conventions]] does for conventions.

Context chosen by the core is bounded by a byte budget, deterministic for the same inputs, and part of the shared
prompt prefix. A tool loop is none of those: its cost depends on what the model decides to read, its requests differ
per persona, and its output arrives in the conversation as text the author controls.

## Decision 2: `"tier": "agent"` keeps working for one minor release, then is rejected

For one minor release, a config or persona file that sets `"tier": "agent"` decodes to the diff tier, and `validate`
reports a warning naming the persona. A review run prints the same warning in its log, so an operator who never runs
`validate` still sees it. The review runs. The release after that removes `ReviewTier.Agent`, and
`"tier": "agent"` becomes a validation error.

The action is public, so a config outside this repository may set the field. A silent change of meaning would be
worse than either an error or a warning: the operator would see a cheaper review and not know why.

The subagent importer ignores `tools` from the same release, and says so in its import report.

## Decision 3: Code removed in the second release

`RepoTools`, the `Tier` branches listed in the context, and the tools half of `ChatClientReviewer`'s options are
deleted. `Persona.Tier` and the `tier` key stay one more release as a no-op so a config that names `"diff"` does not
break, then go. `BuiltInPersonas.Contrarian` moves to the diff tier in the first release and joins the built-ins a
desktop user can pick without a tier caveat.

The run-metrics ledger keeps its `tr` field. Old lines read as before, and new lines always write `Diff`.

## Alternatives

**Keep the agent tier, unused by default.** It costs nothing while no config sets it. It wins if an operator shows a
review that the agent tier gets right and the diff tier plus attached context cannot, at a cost they accept. Nothing
shows that today, and the code is still maintained, documented and reasoned about in every prompt change, as the
`Tier` branches in both composers show.

**Keep tools but cap them.** A turn budget or a byte cap on tool output would bound the cost. It does not make the
requests shareable across personas, and it leaves the author-controlled tool output path that [[adr-0003]] has to
reason about. It wins if a cap measured on real pull requests keeps an agent turn within twice a diff turn and still
finds code-claim defects the diff tier misses.

**Remove it in one release.** Simpler, and right if no external config sets `"tier": "agent"`. There is no way to know
that for a public action, and one release of warnings costs little.

## Consequences

- A record's claims about code outside the diff are no longer checked by the record reviewer. The planned
  replacement is phase 4 of [[decision-record-review-spec]], which attaches related decisions, and [[cited-decisions]].
- `decision-record-review-adr/D6`'s diff-tier fallback becomes the design. The record config moves to
  `"tier": "diff"`.
- Verification already keeps the request's tier (`SessionPlanner.Verify`), so it becomes diff-only with no change of
  its own.
- Docs that describe the agent tier are living docs and are updated with the code: [[engine-reviewer]],
  [[persona-management]] and `docs/roadmap.md`.

## Revisit when

- An operator reports a class of defect that only repository reads catch, with a pull request that shows it.
- A planted-defect evaluation with several cases per kind shows the diff tier plus attached context missing
  code-claim defects at a rate the maintainers judge worth a tool loop.
