---
id: eval-harness-adr
type: feature-adr
---

# ADR: Evaluation harness

**Status:** Draft
**Date:** 2026-12-02
**Deciders:** Charles Lee
**Feature:** [Evaluation harness](spec.md)

---

## Context

Each earlier A/B wrote a throwaway driver, compiled a second build to vary a prompt, ran one to eight
trials on a few diffs, and scored by hand. The results were useful but not comparable with each
other. None of them could answer how much the orchestrator matters relative to the reviewers,
because the orchestrator and reviewers always ran together. The decisions below shape a harness
that makes experiments repeatable and separates the stages.

## Decision 1: The harness drives the production pipeline, not a copy

Runs go through `ReviewRunner.RunAsync` with `Publish = null`, the same entry point `--preview`
uses. Variants enter only through values the pipeline already takes (config, personas, a frozen
panel) or through `PromptSet`.

A parallel "eval pipeline" would drift from production. Then every result would describe a reviewer
nobody ships. The auto-panel A/B found a shipped bug only because it crossed the real CLI guard.

## Decision 2: Prompts become a value with a byte-identical default

`PromptSet` carries the orchestrator meta-prompt, the convened system prompt, the brief wrapper and
the verifier prompt. `PromptSet.Default` is today's text, asserted by test.

The alternative was a decorator that rewrites requests at the `IReviewer` seam by matching known
strings. It needs no production change, but it breaks silently when a prompt is edited, and the
variant is invisible to the code that composes the request. A value is testable and visible.

The trust boundary from ADR-0003 is unchanged. A `PromptSet` is operator input. Orchestrator output
still travels only in the user-turn brief.

## Decision 3: Stages are frozen and replayed to separate their effects

An orchestrator run produces a `PinnedPanel`, which the harness stores. The review pass consumes
stored panels. Orchestrator levels and reviewer levels are crossed over the same stored panels.

Running orchestrator and reviewers together confounds their noise. One bad orchestrator trial looks
like a weak reviewer. Freezing the panel is also cheaper: `k` orchestrator calls per case instead of
`k × m`.

## Decision 4: Every model turn is cached by content and run coordinates

The cache sits at the `IChatClient` seam, beneath the tool-invocation loop, so each model turn is
cached on its own. An `IReviewer` wrapper would see a repo-tier tool loop as one call and could not
resume it partway.

The cache key is the hash of a sample namespace, model, sampling parameters, messages, tools and the
run coordinates: case, cell, orchestrator trial and reviewer trial. The namespace defaults to the
experiment id. Sharing samples across experiments is opt-in, so a replication never silently replays
an earlier run. A resumed experiment re-issues no call whose reply was cached. A call that finished
at the provider but crashed before its reply was written is re-issued and paid twice. The loss is
bounded by the calls in flight, and the providers offer no idempotency key to close it. Re-scoring
never calls a reviewer or an orchestrator. It calls the matcher only for pairs with no cached verdict.

The coordinates are in the key on purpose. Without the trial indexes, five "trials" of a cell would
be one call returned five times. Without the orchestrator trial, two orchestrator trials that
produced the same panel would share one reviewer sample.

## Decision 5: Ground truth is graded by source, and scorer agreement is reported

Every defect records how it was found (`fix-traced`, `review-caught`, `seeded`, `adjudicated`,
`benchmark`) and, where one exists, the producer that first raised it. Analyses can exclude
`review-caught` defects, which favour whichever reviewer was on the original PR, and can stratify
`benchmark` defects by producer, since they favour reviewers that resemble those producers.
Confirmed false positives are kept as known-false entries, so the matcher can label a repeat of one
as noise without a human. An automated matcher counts only after calibration against human labels, and its kappa appears
next to every result that uses it.

The local-inference A/B showed a judge that was anti-correlated with truth. An uncalibrated matcher
would turn that failure into confident numbers.

## Decision 6: Exposure is checked in the pure core

Each case is `public` or `private`. Each arm declares the exposure it requires. `ExposureGate.Check`
rejects the plan before any call if a private case would reach an arm that needs public input, such
as a third-party review service.

Sending code to a third party cannot be undone. A check in the planner runs before money or data
moves, and it is a total function that can be tested exhaustively.

## Decision 7: Corpora and results live outside this repository

The harness takes a store directory. Manifests, snapshots, traces, labels and reports are written
there. Only experiment templates and the harness code live here.

Corpora can contain code from any repository the operator can read. Keeping the store out of this
repository means nothing from a corpus is ever committed here by accident.

## Decision 8: The harness is a separate project, not part of the action

`PeanutGallery.Eval` builds into the CLI but not into the action image. The action's attack surface
and image size stay as they are.

## Consequences

- The production change is limited to `PromptSet`, a brief override and an optional verifier model.
  Each one keeps today's behaviour as its default.
- Past A/B documents become reproducible from experiment files. New A/B write-ups cite an experiment
  hash.
- Human adjudication is the slowest step and the one that cannot be automated away. The label cache
  is what keeps it from growing with every run.
