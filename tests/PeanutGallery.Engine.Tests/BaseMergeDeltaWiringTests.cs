using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PeanutGallery.Core;
using PeanutGallery.Engine;
using Xunit;

namespace PeanutGallery.Engine.Tests;

/// <summary>
/// #87 end to end: after a merge from the base, a continued turn's compare carries the base's
/// changes, and the runner must review only the files the pull request itself touches.
/// </summary>
public class BaseMergeDeltaWiringTests
{
	private const string Repo = "acme-api";

	private const string Head = "bbbbbbb";

	private static readonly PeanutConfig Config = new(
		Providers: [new ProviderConfig("openrouter", "https://x", "OPENROUTER_API_KEY")],
		Personas:
		[
			new Persona("architect", "architect", "bugs", ReviewTier.Diff,
				new ModelRef("openrouter", "some/model"), 0.2, "review it"),
		],
		Repos: [new RepoTarget(Repo, ".")],
		Assignments: [new Assignment("architect", Repo)],
		Verify: false);

	private static string File(string path, string hunk) =>
		$"diff --git a/{path} b/{path}\n--- a/{path}\n+++ b/{path}\n@@ -1,1 +1,2 @@\n{hunk}";

	private const string BaseOnly = "docs/from-main.md";

	private const string PrFile = "src/Mine.cs";

	// The PR as a whole touches only its own file; the merge from main brought in another.
	private static readonly Diff Cumulative = Diff.Parse(File(PrFile, "+mine\n"));

	private static readonly Finding Standing = new(Severity.Major, PrFile, 1, "standing finding", "why");

	private static readonly ExistingComment[] AfterTurnOne =
	[
		new(1,
			SessionCodec.Embed(
				CommentRenderer.Marker("architect") + "\n### A\n",
				new ReviewSession("aaaaaaa", 1, "running", [Standing])),
			"github-actions",
			IsBot: true),
	];

	private static async Task<(ReviewRunResult Run, CountingReviewer Reviewer)> RunAsync(Diff delta, Diff? baseline)
	{
		var reviewer = new CountingReviewer();
		var run = await ReviewRunner.RunAsync(new ReviewRunRequest(
			Config, Repo, Head, AfterTurnOne,
			(_, _) => Task.FromResult(delta), reviewer, Baseline: baseline));
		return (run, reviewer);
	}

	[Fact]
	public async Task A_continued_turn_is_not_shown_the_files_a_merge_from_the_base_brought_in()
	{
		var delta = Diff.Parse(File(PrFile, "+more of mine\n") + File(BaseOnly, "+from main\n"));

		var (_, reviewer) = await RunAsync(delta, Cumulative);

		var user = Msg.User(reviewer.FirstRequest!);
		Assert.Contains(PrFile, user);
		Assert.DoesNotContain(BaseOnly, user);
	}

	[Fact]
	public async Task A_head_that_brought_nothing_from_the_pull_request_moves_the_session_without_a_model_call()
	{
		var delta = Diff.Parse(File(BaseOnly, "+from main\n"));

		var (run, reviewer) = await RunAsync(delta, Cumulative);

		Assert.Equal(0, reviewer.Calls);
		var result = Assert.Single(run.Personas);
		Assert.Equal(PersonaOutcome.Unchanged, result.Outcome);

		// The comment is rewritten so the reviewed head (and so the gate) moves to this push, and
		// the earlier finding still stands on it.
		var body = Assert.Single(run.RenderedBodies);
		var session = SessionCodec.Extract(body)!;
		Assert.Equal(Head, session.LastReviewedSha);
		Assert.Equal(2, session.Turn);
		Assert.Equal([Standing], session.OpenFindings);
		Assert.Contains("standing finding", body);
	}

	[Fact]
	public async Task Without_a_baseline_the_delta_is_reviewed_whole_as_before()
	{
		var delta = Diff.Parse(File(PrFile, "+more of mine\n") + File(BaseOnly, "+from main\n"));

		var (_, reviewer) = await RunAsync(delta, baseline: null);

		Assert.Contains(BaseOnly, Msg.User(reviewer.FirstRequest!));
	}

	[Fact]
	public async Task Reverting_a_file_with_an_open_finding_still_reaches_the_reviewer()
	{
		// The PR deleted the file its standing finding is on; the cumulative diff at the new head
		// no longer names it, but the deletion is what lets the reviewer resolve the finding.
		var cumulative = Diff.Parse(File("src/Other.cs", "+other\n"));
		var delta = Diff.Parse(File(PrFile, "-mine\n") + File(BaseOnly, "+from main\n"));

		var (_, reviewer) = await RunAsync(delta, cumulative);

		Assert.Equal(1, reviewer.Calls);
		var user = Msg.User(reviewer.FirstRequest!);
		Assert.Contains(PrFile, user);
		Assert.DoesNotContain(BaseOnly, user);
	}

	[Fact]
	public async Task The_smaller_retry_after_an_empty_reply_keeps_the_same_scope()
	{
		// Large enough that the shrink ladder trims the diff: the PR's file is dropped by the cap,
		// and a retry built from the unscoped delta would then show only the base's file.
		var big = string.Concat(Enumerable.Repeat("+a line of this pull request's own work\n", 1800));
		var delta = Diff.Parse(File(PrFile, big) + File(BaseOnly, "+from main\n"));

		var reviewer = new CountingReviewer("", """{"summary":"s","findings":[]}""");
		await ReviewRunner.RunAsync(new ReviewRunRequest(
			Config, Repo, Head, AfterTurnOne,
			(_, _) => Task.FromResult(delta), reviewer, Baseline: Cumulative));

		Assert.True(reviewer.Requests.Count >= 2);
		Assert.All(reviewer.Requests, r => Assert.DoesNotContain(BaseOnly, Msg.User(r)));
	}

	private const string Reverted = "src/A.cs";

	// This push reverts A.cs (no finding on it), adapts the PR's file, and merges a base change.
	private static readonly Diff RevertDelta = Diff.Parse(
		File(Reverted, "-the pull request's change\n") + File(PrFile, "+now without A\n") + File(BaseOnly, "+from main\n"));

	private static async Task<(CountingReviewer Reviewer, List<string> Asked)> RunWithPriorAsync(
		Diff delta, System.Func<string, Diff> prior)
	{
		var reviewer = new CountingReviewer();
		var asked = new List<string>();
		await ReviewRunner.RunAsync(new ReviewRunRequest(
			Config, Repo, Head, AfterTurnOne,
			(_, _) => Task.FromResult(delta), reviewer, Baseline: Cumulative,
			PriorBaselineSource: (sha, _) =>
			{
				lock (asked)
				{
					asked.Add(sha);
				}

				return Task.FromResult(prior(sha));
			}));
		return (reviewer, asked);
	}

	[Fact]
	public async Task A_file_the_pull_request_reverted_reaches_the_reviewer_and_the_base_file_does_not()
	{
		var (reviewer, asked) = await RunWithPriorAsync(
			RevertDelta, _ => Diff.Parse(File(Reverted, "+the pull request's change\n") + File(PrFile, "+mine\n")));

		Assert.Equal(["aaaaaaa"], asked);
		var user = Msg.User(reviewer.FirstRequest!);
		Assert.Contains(Reverted, user);
		Assert.DoesNotContain(BaseOnly, user);
	}

	[Fact]
	public async Task The_diff_at_the_last_review_is_not_fetched_when_nothing_would_be_dropped()
	{
		var (_, asked) = await RunWithPriorAsync(
			Diff.Parse(File(PrFile, "+more of mine\n")), _ => throw new System.InvalidOperationException("not expected"));

		Assert.Empty(asked);
	}

	[Fact]
	public async Task A_failed_fetch_of_the_diff_at_the_last_review_keeps_the_whole_delta()
	{
		var (reviewer, _) = await RunWithPriorAsync(
			RevertDelta, _ => throw new System.InvalidOperationException("compare failed"));

		var user = Msg.User(reviewer.FirstRequest!);
		Assert.Contains(Reverted, user);
		Assert.Contains(BaseOnly, user);
	}

	private sealed class CountingReviewer(params string[] replies) : IReviewer
	{
		private readonly List<ReviewRequest> _requests = [];

		public int Calls => _requests.Count;

		public IReadOnlyList<ReviewRequest> Requests => _requests;

		public ReviewRequest? FirstRequest => _requests.FirstOrDefault();

		public Task<PersonaReview> ReviewAsync(ReviewTask task, CancellationToken ct = default) =>
			Task.FromResult(new PersonaReview(task.Persona, task.Repo, []));

		public Task<ModelReply> CompleteAsync(ReviewRequest request, string repoPath, CancellationToken ct = default)
		{
			lock (_requests)
			{
				_requests.Add(request);
				var n = _requests.Count;
				var text = replies.Length == 0
					? """{"summary":"s","findings":[]}"""
					: replies[n - 1 < replies.Length ? n - 1 : replies.Length - 1];
				return Task.FromResult(ModelReply.Untracked(text));
			}
		}
	}
}
