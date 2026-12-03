# Peanut Gallery

**A panel of opinionated code reviewers on your pull requests. Bring your own models.**

Most review bots give you one reviewer with one opinion. Peanut Gallery convenes a
*panel* — an architect, a bug-hunter, a contrarian who argues the change should not
exist — each running on a model you choose, speaking through a verdict that updates
itself as you push.

## Quickstart

Drop it into any repository's PR workflow:

```yaml
# .github/workflows/review.yml
on:
  pull_request:
    types: [opened, reopened, synchronize, ready_for_review]
permissions:
  contents: read
  pull-requests: write
jobs:
  review:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v6
      - uses: charles8051/peanut-gallery@5cddebc44d2d963ea5e262728e57c1ec3035ba19   # v0.1.5
        with:
          openrouter-api-key: ${{ secrets.OPENROUTER_API_KEY }}
```

That is a working review on every push to a PR. With no config committed you get the
default panel described below. Keep the checkout: it is what lets the reviewers read
around the diff rather than seeing the patch alone.

> Pinned to a commit, with the release tag in a comment. This action runs with
> `pull-requests: write` and your model key, so a moving reference is a moving trust
> boundary — and a tag can be force-moved over a published release, which a commit cannot.
> That is what GitHub's hardening guidance recommends for third-party actions. Read the
> tag comment to see which version you are on; bump both together.

### Opt-ins

None of these is needed for a working review.

**Talk back to the panel.** Add the comment trigger, and a reply explaining that a
finding is intentional gets it withdrawn:

```yaml
on:
  issue_comment:
    types: [created]        # an EDIT to an existing comment does not re-run — see below
```

Address the reply to `@peanut-gallery`. The bundled default gates conversation behind
that mention, so a reply without it starts a job and is then ignored — see
[Reviews are stateful](#reviews-are-stateful) for the modes and how to change the gate.

**Skip no-op jobs.** With the comment trigger on, every comment anywhere in the
repository starts a job. The action exits out of the ones that are not a human comment
on a PR, but only after a runner has taken the job and pulled the container. This filter
decides it while the cost is still unpaid:

```yaml
jobs:
  review:
    if: >-
      github.event.comment.user.type != 'Bot' &&
      (github.event_name != 'issue_comment' || github.event.issue.pull_request)
```

Cost, not correctness: since v0.1.1 the action refuses a bot comment and skips a comment
on a plain issue on its own. Worth adding on a busy repository.

**Gate on the review.** Turn on the commit status and make it a required check. This is
the way to gate on the review: auto-merge, which never reads comments, holds until it is
clean.

```yaml
permissions:
  contents: read
  pull-requests: write
  statuses: write
concurrency:
  group: >-
    ${{ (github.event_name != 'issue_comment' ||
    (github.event.issue.pull_request &&
    github.event.comment.user.type == 'User' &&
    contains(fromJSON('["OWNER","MEMBER","COLLABORATOR"]'), github.event.comment.author_association)))
    && format('peanut-gallery-{0}', github.event.pull_request.number || github.event.issue.number)
    || format('peanut-gallery-ignored-{0}', github.run_id) }}
  cancel-in-progress: false
# ...
      - uses: charles8051/peanut-gallery@<sha>
        with:
          commit-status: true
```

Then add `peanut-gallery` to the branch's required status checks. It is `pending` while the
panel reviews, `failure` while findings are open, `error` when a reviewer did not report,
and `success` when the whole panel has reported the head commit with nothing on the board.
A skip label or marker also posts `success` (a skipped draft stays `pending` until it is
marked ready), so green means "may merge", not "was reviewed". A finding withdrawn in the PR conversation clears it too, if the comment
trigger above is on. Needs the default `"comment": "panel"`. Details:
[commit-status gate](docs/feature-specs/commit-status-gate/spec.md).

Branch protection does the waiting. A comment that re-runs the panel on the same commit
leaves the earlier verdict standing until that run posts `pending`. A script or agent that
must block until the review lands can keep using `peanut-gallery await-review`, which is
deprecated in favour of this status but works until it is removed in a later release.

The concurrency group runs one review per PR at a time. Without it, an older run can finish
after a newer one started and overwrite the newer run's status. Only comments the action
will answer join it: GitHub keeps one waiting run per group and cancels the one it
replaces, so a bot's comment just after a push would otherwise cancel that push's review
and leave the new head with no status.

## The default panel

Two reviewers always run: an **architect** and a **bug-hunter**. An orchestrator reads
the diff when the PR opens and convenes up to two more aimed at what this particular
change risks — then pins them for the life of the PR, so the panel does not churn
between pushes.

They speak with one deduplicated comment rather than four, and they answer comments
addressed to `@peanut-gallery` with a single reconciliation call rather than a full
panel turn.

The two seeded reviewers run whether or not the orchestrator succeeds, so a planner
failure leaves you with a review rather than an empty board.

Commit a [`peanut.json`](examples/peanut.json) when you want to pin your own lenses.

## Reviews are stateful

Every persona keeps its own session — last SHA, running summary, open findings — and
that state rides inside the comment it is rendered in: the panel's single comment under
the default `comment: panel`, or the persona's own comment under `perPersona`. A new
push sends only the delta, and the reviewer reports what changed and what got resolved
rather than starting over.

**A review runs on a push to the PR, and on a new PR comment** — the latter needs the
`issue_comment` opt-in above. A comment is how you talk back: explain
that a finding is intentional and the reviewer withdraws it. Editing an existing comment
does *not* trigger a review — `types: [created]` is deliberate, since fixing a typo in a
reply is not worth a full panel turn. Post a new comment instead.

What a comment costs is configurable via
[`conversation`](docs/feature-specs/conversation-modes/spec.md): a `mentions` gate so
only comments addressed to the panel count, and a mode of `reconcile` (one call decides
what comes off the board), `panel` (every persona takes a full turn), or `off`. The
bundled default uses `reconcile` with `@peanut-gallery`, so two humans talking in a PR
thread cost nothing.

## Inputs

| Input | |
|---|---|
| `openrouter-api-key` / `fireworks-api-key` | convenience inputs for the two common providers |
| `provider-keys` | any other provider — one `KEY=VALUE` per line, exported before the review runs |
| `config` | repo-relative path to a config; omit for the default panel |
| `model` (v0.1.5+) | one model for the whole panel, as `provider:modelId` (e.g. `openrouter:openai/gpt-5.6-luna`); overrides every model in the config, bundled or committed. The provider must be one the config declares. A PR whose panel is already pinned keeps its pinned models |
| `pr-number` | defaults to the triggering PR |
| `github-token` | defaults to the workflow token |
| `commit-status` | `true` posts the `peanut-gallery` commit status; see [Opt-ins](#opt-ins) |

A config's provider block names only the *environment variable* its key lives in, never
the key itself. So any OpenAI-compatible provider works through `provider-keys`:

```yaml
      - uses: charles8051/peanut-gallery@5cddebc44d2d963ea5e262728e57c1ec3035ba19   # v0.1.5
        with:
          config: .github/peanut-gallery.json
          provider-keys: |
            NVIDIA_API_KEY=${{ secrets.NVIDIA_API_KEY }}
            TOGETHER_API_KEY=${{ secrets.TOGETHER_API_KEY }}
```

> **Runner note:** the action runs a prebuilt image from GHCR rather than building a
> Dockerfile per job, so `ubuntu-latest` needs no setup.

## Documentation

- [`docs/INDEX.md`](docs/INDEX.md) — the question → document map, and the place to start
- [`CONTRIBUTING.md`](CONTRIBUTING.md) — conventions, build and test, how to open a PR
- [`SECURITY.md`](SECURITY.md) — threat model and how to report a vulnerability privately

## License

[MIT](LICENSE). Copyright (c) 2026 Charles Lee.
