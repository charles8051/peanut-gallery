using System.Linq;
using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

// The block reaches both prompt builders, in the user turn, scanned from what each request sends.
public class CitedDecisionsWiringTests
{
	private static readonly RepoTarget Repo = new("demo", "/repos/demo");

	private const string DecisionText = "Retries back off exponentially.";

	private static readonly DecisionLibrary Library = new(
		[DecisionDocument.Parse("docs/pay/adr.md", $"---\nid: pay-adr\n---\n\n## Decision 3 — Retry\n\n{DecisionText}\n")],
		["pay-adr"]);

	private static readonly Diff Citing = Diff.Parse(
		"diff --git a/Pay.cs b/Pay.cs\n--- a/Pay.cs\n+++ b/Pay.cs\n@@ -1,1 +1,1 @@\n-retry();\n+retry(); // [[pay-adr/D3]]\n");

	private static readonly Diff Plain = Diff.Parse(
		"diff --git a/Pay.cs b/Pay.cs\n--- a/Pay.cs\n+++ b/Pay.cs\n@@ -1,1 +1,1 @@\n-retry();\n+retry(2);\n");

	private static readonly ReviewSession Continued = new("old1234", 1, "prev summary", []);

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void SessionPlanner_sends_cited_decisions_in_the_shared_user_turn(bool firstTurn)
	{
		var req = SessionPlanner.Advance(
			TestData.Architect, Repo, firstTurn ? ReviewSession.Initial : Continued, Citing, "new5678",
			decisions: Library);

		Assert.Contains(DecisionText, req.Messages[0].Content);
		Assert.Equal(ChatRole.User, req.Messages[0].Role);
		Assert.Single(req.Messages, m => m.Content.Contains(DecisionText));
		Assert.DoesNotContain(DecisionText, Msg.System(req));
	}

	[Fact]
	public void PromptAssembly_sends_cited_decisions_in_the_user_turn()
	{
		var req = PromptAssembly.Build(TestData.Contrarian, Repo, Citing, decisions: Library);

		Assert.Contains(DecisionText, Msg.User(req));
		Assert.DoesNotContain(DecisionText, Msg.System(req));
	}

	[Fact]
	public void A_turn_with_no_citations_is_byte_identical_to_one_without_the_feature()
	{
		var context = new ContextSelection([new FileContext("Pay.cs", "retry(2);")], []);

		Assert.Equal(
			SessionPlanner.Advance(TestData.Architect, Repo, ReviewSession.Initial, Plain, "new5678", context: context),
			SessionPlanner.Advance(TestData.Architect, Repo, ReviewSession.Initial, Plain, "new5678", context: context,
				decisions: Library),
			RequestComparer.Instance);
		Assert.Equal(
			SessionPlanner.Advance(TestData.Architect, Repo, Continued, Plain, "new5678"),
			SessionPlanner.Advance(TestData.Architect, Repo, Continued, Plain, "new5678", decisions: Library),
			RequestComparer.Instance);
		Assert.Equal(
			PromptAssembly.Build(TestData.Architect, Repo, Plain),
			PromptAssembly.Build(TestData.Architect, Repo, Plain, decisions: Library),
			RequestComparer.Instance);
	}

	[Fact]
	public void No_library_means_no_block_even_with_citations()
	{
		Assert.Equal(
			SessionPlanner.Advance(TestData.Architect, Repo, ReviewSession.Initial, Citing, "new5678"),
			SessionPlanner.Advance(TestData.Architect, Repo, ReviewSession.Initial, Citing, "new5678", decisions: null),
			RequestComparer.Instance);
		Assert.DoesNotContain(DecisionText,
			Msg.User(SessionPlanner.Advance(TestData.Architect, Repo, ReviewSession.Initial, Citing, "new5678")));
	}

	[Fact]
	public void A_citation_only_in_context_goes_when_the_shrink_ladder_drops_the_context()
	{
		var context = new ContextSelection([new FileContext("Pay.cs", "retry(2); // [[pay-adr/D3]]")], []);

		var full = SessionPlanner.Advance(
			TestData.Architect, Repo, ReviewSession.Initial, Plain, "new5678", context: context, decisions: Library);
		var shrunk = SessionPlanner.Advance(
			TestData.Architect, Repo, ReviewSession.Initial, Plain, "new5678", context: null, decisions: Library);

		Assert.Contains(DecisionText, Msg.User(full));
		Assert.DoesNotContain(DecisionText, Msg.User(shrunk));
	}

	[Fact]
	public void Two_personas_share_the_block_byte_for_byte()
	{
		ReviewRequest For(Persona p) => SessionPlanner.Advance(
			p, Repo, ReviewSession.Initial, Citing, "new5678", decisions: Library);

		Assert.Equal(For(TestData.BugHunter).Messages[0], For(TestData.Contrarian).Messages[0]);
	}

	/// <summary>Requests compared by their messages' bytes, not by list reference.</summary>
	private sealed class RequestComparer : System.Collections.Generic.IEqualityComparer<ReviewRequest>
	{
		public static readonly RequestComparer Instance = new();

		private static readonly Message[] None = [];

		public bool Equals(ReviewRequest? x, ReviewRequest? y) =>
			x is not null && y is not null
			&& (x with { Messages = None }) == (y with { Messages = None })
			&& x.Messages.SequenceEqual(y.Messages);

		public int GetHashCode(ReviewRequest obj) => obj.Messages.Count;
	}

	[Fact]
	public void ReviewPlanner_hands_the_library_to_every_task()
	{
		var repo = TestData.FullConfig.Repos[0].Name;

		var tasks = ReviewPlanner.Plan(TestData.FullConfig, repo, Citing, decisions: Library);

		Assert.NotEmpty(tasks);
		Assert.All(tasks, t => Assert.Contains(DecisionText, Msg.User(t.Request)));
	}
}
