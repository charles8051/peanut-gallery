---
id: engine-reviewer
type: feature-spec
---

# Feature Spec: Engine reviewer (real model-backed reviews)

## Status
**Implemented** (live verification against real provider keys pending).

| Field        | Value        |
|--------------|--------------|
| Author       | Charles Lee  |
| Created      | 2026-06-25   |
| Last Updated | 2026-06-25   |

## Purpose

Turn a planned `ReviewTask` into real findings by calling the persona's chosen
model, replacing the offline stub. Uses **Microsoft.Extensions.AI** directly — no
external agent harness — over OpenAI-compatible providers (OpenRouter / Fireworks).

## Affected layers

| Project / area              | Change type |
|-----------------------------|-------------|
| `PeanutGallery.Core`        | new pure `FindingsParser` (model text → `Finding[]`, reflection-free, AOT-clean) |
| `PeanutGallery.Engine`      | NEW project: `IReviewer` port, `ChatClientReviewer`, `ProviderClientFactory`, `RepoTools`, `StubReviewer` |
| `PeanutGallery.Cli`         | `review` uses the real reviewer by default; `--dry-run` selects the stub; `IReviewer`/stub moved out to Engine |

> ADR-0001 held: the only *new* logic in the core is a pure function
> (`FindingsParser`). Everything with IO — the `IChatClient` call, the file-system
> tools, the env-var key lookup — lives in the Engine shell.

## How it works

- **Provider client** — `ProviderClientFactory` builds one OpenAI `OpenAIClient`
  re-pointed at the provider `BaseUrl` (`OpenAIClientOptions.Endpoint`), wraps it as
  an `IChatClient`. `ChatClientReviewer` layers `.UseFunctionInvocation()` over
  whatever client the factory returns, so an injected test client runs the same loop.
- **Diff-tier personas** — one `GetResponseAsync` call; the model is prompted (by the
  core's `PromptAssembly`) to return `{"findings":[…]}`, which the pure
  `FindingsParser` extracts from the reply.
- **Agent-tier personas** — the same call plus `ChatOptions.Tools = RepoTools` (read
  `read_file` / `grep` / `glob`, sandboxed to the repo root, output-capped). The
  `FunctionInvokingChatClient` runs the tool loop — this is what removes the need for
  an external harness.
- **Tool-round cap** — the loop may run at most `AgentToolRoundCap` (12) rounds of
  tool calls per model call (`MaximumIterationsPerRequest`; the library default is
  40). Anyone can configure an agent-tier persona, and every round resends the whole
  growing conversation, so the wall-clock budget alone is too loose a bound on cost.
  At the cap the library returns the model's last turn — an unanswered tool call and
  no text — and the reviewer turns that into a non-retryable failure ("still calling
  tools after 12 rounds"). The persona's turn ends `Failed` with that reason in its
  comment, never a clean review, and the empty reply never reaches the shrink-retry
  ladder or the JSON re-ask, each of which would start another capped loop.
- **Totality at the seam** — a missing key, unknown provider, or provider outage
  becomes a `Major` "review could not run" finding, never a throw, so one persona's
  trouble never sinks the concurrent fan-out.

## Secrets

Provider API keys are read from the environment variable named by each
`ProviderConfig.ApiKeyEnv` (`OPENROUTER_API_KEY`, `FIREWORKS_API_KEY`). Keys never
appear in config on disk. The env lookup is injected (`Func<string,string?>`) so the
reviewer is testable offline.

## Tests

- Core: `FindingsParser` (plain / fenced / prose-wrapped JSON, unknown severity,
  numeric-or-string line, dropped-empty, unparseable → empty).
- Engine: missing-key and unknown-provider → failure finding (env seam, no network);
  `RepoTools` sandbox escape refusal + glob/grep; a fake model that requests a tool
  call every round is stopped at the cap and fails, and one that answers inside the
  cap returns its reply.

## Out of scope / follow-ups

- Live verification against real provider keys (BACKLOG).
- Provider-native structured output (`response_format` json_schema) as an
  alternative to prompt-and-parse, where supported.
- A review **status** on `PersonaReview` so the CLI can exit non-zero on
  infrastructure failure vs. a clean review, and a `--fail-on <severity>` gate.
- A per-task token budget for agent-tier reviewers, and a config knob for the tool-round
  cap. Both deferred: the fixed cap bounds the runaway case, and neither has a
  measured need yet. A capped turn's usage is also not metered (it throws before the
  reply is read).

## Related
| Type | Link |
|------|------|
| Docs index | [`docs/INDEX.md`](../../INDEX.md) |
| Founding ADR | [`docs/adr/0001-functional-core-multi-shell.md`](../../adr/0001-functional-core-multi-shell.md) |
