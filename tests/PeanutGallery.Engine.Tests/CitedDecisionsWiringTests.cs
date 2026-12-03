using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PeanutGallery.Core;
using PeanutGallery.Engine;
using Xunit;

namespace PeanutGallery.Engine.Tests;

/// <summary>
/// End to end through <see cref="ReviewRunner"/>: the decisions a shell reads reach the persona's
/// user turn, a turn that cites nothing never asks for them, and a source that fails costs the block
/// and not the review.
/// </summary>
public class CitedDecisionsWiringTests
{
	private const string Repo = "acme-api";

	private const string DecisionText = "Retries back off exponentially.";

	private static PeanutConfig Config(ReviewTier tier = ReviewTier.Diff) => new(
		Providers: [new ProviderConfig("openrouter", "https://x", "OPENROUTER_API_KEY")],
		Personas:
		[
			new Persona("architect", "architect", "bugs", tier,
				new ModelRef("openrouter", "some/model"), 0.2, "review it"),
		],
		Repos: [new RepoTarget(Repo, ".")],
		Assignments: [new Assignment("architect", Repo)],
		Verify: false);

	private static readonly Diff Citing = Diff.Parse(
		"diff --git a/Pay.cs b/Pay.cs\n--- a/Pay.cs\n+++ b/Pay.cs\n@@ -1,1 +1,1 @@\n"
		+ "-retry();\n+retry(); // [[pay-adr/D3]]\n");

	private static readonly Diff Plain = Diff.Parse(
		"diff --git a/Pay.cs b/Pay.cs\n--- a/Pay.cs\n+++ b/Pay.cs\n@@ -1,1 +1,1 @@\n-retry();\n+retry(2);\n");

	private static readonly DecisionLibrary Library = new(
		[DecisionDocument.Parse("docs/pay.md", $"---\nid: pay-adr\n---\n\n## Decision 3 - Retry\n\n{DecisionText}\n")],
		["pay-adr"]);

	private sealed class Source(Func<DecisionLibrary?>? answer = null)
	{
		public List<IReadOnlyList<DecisionId>> Asked { get; } = [];

		public Task<DecisionLibrary?> ReadAsync(IReadOnlyList<DecisionId> cited, CancellationToken ct)
		{
			Asked.Add(cited);
			return Task.FromResult(answer is null ? Library : answer());
		}
	}

	private sealed class Capturing : IReviewer
	{
		public ReviewRequest? First { get; private set; }

		public Task<PersonaReview> ReviewAsync(ReviewTask task, CancellationToken ct = default) =>
			Task.FromResult(new PersonaReview(task.Persona, task.Repo, []));

		public Task<ModelReply> CompleteAsync(ReviewRequest request, string repoPath, CancellationToken ct = default)
		{
			First ??= request;
			return Task.FromResult(ModelReply.Untracked("""{"summary":"s","findings":[]}"""));
		}
	}

	private static Task<(ReviewRunResult Run, Capturing Reviewer, List<string> Log)> RunAsync(
		Diff diff, Source? source, ReviewTier tier = ReviewTier.Diff) =>
		RunWithAsync(diff, source is null ? null : source.ReadAsync, tier);

	private static async Task<(ReviewRunResult Run, Capturing Reviewer, List<string> Log)> RunWithAsync(
		Diff diff, Func<IReadOnlyList<DecisionId>, CancellationToken, Task<DecisionLibrary?>>? source,
		ReviewTier tier = ReviewTier.Diff, TimeSpan? personaBudget = null, TimeSpan? decisionsBudget = null,
		TimeProvider? time = null, Func<Task<Diff>>? delta = null)
	{
		var reviewer = new Capturing();
		var log = new List<string>();
		var run = await ReviewRunner.RunAsync(
			new ReviewRunRequest(
				Config(tier), Repo, "sha1", [], (_, _) => delta is null ? Task.FromResult(diff) : delta(), reviewer,
				PersonaBudget: personaBudget, DecisionsSource: source, DecisionsBudget: decisionsBudget,
				Time: time),
			log: m => { lock (log) { log.Add(m); } });
		return (run, reviewer, log);
	}

	[Theory]
	[InlineData(ReviewTier.Diff)]
	[InlineData(ReviewTier.Agent)]
	public async Task A_cited_decision_reaches_the_user_turn(ReviewTier tier)
	{
		var source = new Source();

		var (_, reviewer, _) = await RunAsync(Citing, source, tier);

		var cited = Assert.Single(source.Asked);
		Assert.Equal([DecisionId.TryParse("pay-adr/D3")!], cited);
		Assert.Contains(DecisionText, Msg.User(reviewer.First!));
		Assert.DoesNotContain(DecisionText, Msg.System(reviewer.First!));
	}

	[Fact]
	public async Task A_turn_that_cites_nothing_never_asks_and_sends_todays_request()
	{
		var source = new Source();

		var (_, with, _) = await RunAsync(Plain, source);
		var (_, without, _) = await RunAsync(Plain, source: null);

		Assert.Empty(source.Asked);
		Assert.Equal(
			without.First!.Messages.Select(m => m.Content),
			with.First!.Messages.Select(m => m.Content));
	}

	[Fact]
	public async Task A_source_that_throws_costs_the_block_and_not_the_review()
	{
		var source = new Source(() => throw new InvalidOperationException("contents API down"));

		var (run, reviewer, log) = await RunAsync(Citing, source);

		Assert.Equal(PersonaOutcome.Reviewed, Assert.Single(run.Personas).Outcome);
		Assert.DoesNotContain(DecisionText, Msg.User(reviewer.First!));
		Assert.Contains(log, l => l.Contains("contents API down"));
	}

	[Fact]
	public async Task A_lookup_that_never_answers_costs_the_block_and_not_the_turn()
	{
		// The lookup ignores its token and never completes, as a stalled read can. Both deadlines run
		// on a clock only this test moves, and it moves past the lookup's budget and no further.
		var clock = new ManualClock();
		var personaBudget = TimeSpan.FromSeconds(30);
		var lookupBudget = TimeSpan.FromSeconds(1);
		var asked = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
		var never = new TaskCompletionSource<DecisionLibrary?>();

		var running = RunWithAsync(
			Citing,
			(_, token) =>
			{
				asked.TrySetResult(token);
				return never.Task;
			},
			personaBudget: personaBudget, decisionsBudget: lookupBudget, time: clock);

		// Raised by the runner calling the lookup, by which point its deadline is armed.
		var lookupToken = await asked.Task;
		clock.Advance(lookupBudget);

		// Timers fire inside Advance, so the lookup's own deadline has already cancelled its token.
		// Without a lookup budget the token is the persona's, which has 29 s left.
		Assert.True(lookupToken.IsCancellationRequested);

		var (run, reviewer, log) = await running;
		Assert.Equal(PersonaOutcome.Reviewed, Assert.Single(run.Personas).Outcome);
		Assert.DoesNotContain(personaBudget, clock.Fired);
		Assert.DoesNotContain(DecisionText, Msg.User(reviewer.First!));
		Assert.Contains(log, l => l.Contains("could not read the cited decisions"));
	}

	[Theory]
	[InlineData(0)]
	[InlineData(-3600)] // the system time is set back an hour while the diff is fetched
	public async Task A_lookup_late_in_the_turn_waits_only_for_part_of_what_is_left(int wallClockShiftSeconds)
	{
		// Fetching the diff takes 26 of the persona's 30 s. The configured lookup budget (20 s) would
		// outlive the persona; the lookup gets half of the 4 s left instead.
		var clock = new ManualClock();
		var personaBudget = TimeSpan.FromSeconds(30);
		var fetching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var fetched = new TaskCompletionSource<Diff>();
		var asked = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
		var never = new TaskCompletionSource<DecisionLibrary?>();

		var running = RunWithAsync(
			Citing,
			(_, token) =>
			{
				asked.TrySetResult(token);
				return never.Task;
			},
			personaBudget: personaBudget, decisionsBudget: TimeSpan.FromSeconds(20), time: clock,
			delta: () =>
			{
				fetching.TrySetResult();
				return fetched.Task;
			});

		await fetching.Task;
		clock.Advance(TimeSpan.FromSeconds(26));
		clock.SetWallClock(TimeSpan.FromSeconds(wallClockShiftSeconds));
		fetched.SetResult(Citing);

		var lookupToken = await asked.Task;
		clock.Advance(TimeSpan.FromSeconds(2));
		Assert.True(lookupToken.IsCancellationRequested);

		var (run, reviewer, _) = await running;
		Assert.Equal(PersonaOutcome.Reviewed, Assert.Single(run.Personas).Outcome);
		Assert.DoesNotContain(DecisionText, Msg.User(reviewer.First!));
		Assert.DoesNotContain(personaBudget, clock.Fired);
	}

	[Fact]
	public async Task A_turn_with_too_little_time_left_skips_the_lookup()
	{
		var clock = new ManualClock();
		var fetching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var fetched = new TaskCompletionSource<Diff>();
		var source = new Source();

		var running = RunWithAsync(
			Citing, source.ReadAsync, personaBudget: TimeSpan.FromSeconds(30), time: clock,
			delta: () =>
			{
				fetching.TrySetResult();
				return fetched.Task;
			});

		await fetching.Task;
		clock.Advance(TimeSpan.FromSeconds(29.5));
		fetched.SetResult(Citing);

		var (run, reviewer, log) = await running;
		Assert.Equal(PersonaOutcome.Reviewed, Assert.Single(run.Personas).Outcome);
		Assert.Empty(source.Asked);
		Assert.DoesNotContain(DecisionText, Msg.User(reviewer.First!));
		Assert.Contains(log, l => l.Contains("too little of the turn's budget"));
	}

	[Fact]
	public async Task A_null_library_sends_no_block()
	{
		var (run, reviewer, _) = await RunAsync(Citing, new Source(() => null));

		Assert.Equal(PersonaOutcome.Reviewed, Assert.Single(run.Personas).Outcome);
		Assert.DoesNotContain("cites documented design decisions", Msg.User(reviewer.First!));
	}
}
