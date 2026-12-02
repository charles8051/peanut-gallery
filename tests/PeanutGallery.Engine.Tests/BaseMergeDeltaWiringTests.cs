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

	private sealed class CountingReviewer : IReviewer
	{
		private int _calls;

		public int Calls => _calls;

		public ReviewRequest? FirstRequest { get; private set; }

		public Task<PersonaReview> ReviewAsync(ReviewTask task, CancellationToken ct = default) =>
			Task.FromResult(new PersonaReview(task.Persona, task.Repo, []));

		public Task<ModelReply> CompleteAsync(ReviewRequest request, string repoPath, CancellationToken ct = default)
		{
			Interlocked.Increment(ref _calls);
			FirstRequest ??= request;
			return Task.FromResult(ModelReply.Untracked("""{"summary":"s","findings":[]}"""));
		}
	}
}
