using System.Linq;
using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

/// <summary>
/// <see cref="PullRequestScope.Restrict"/>: a continued turn's delta narrowed to the files the pull
/// request itself changes, so a merge from the base is not reviewed as the PR's work (#87).
/// </summary>
public class PullRequestScopeTests
{
	private static string File(string path, string hunk) =>
		$"diff --git a/{path} b/{path}\n--- a/{path}\n+++ b/{path}\n@@ -1,1 +1,2 @@\n{hunk}";

	private static string Renamed(string from, string to, string hunk) =>
		$"diff --git a/{from} b/{to}\nsimilarity index 90%\nrename from {from}\nrename to {to}\n"
		+ $"--- a/{from}\n+++ b/{to}\n@@ -1,1 +1,2 @@\n{hunk}";

	private static Diff Parse(params string[] files) => Diff.Parse(string.Join(string.Empty, files));

	private static string[] Paths(Diff d) => d.Files.Select(f => f.Path).ToArray();

	[Fact]
	public void A_file_only_the_base_changed_is_dropped_and_the_pull_requests_file_is_kept()
	{
		var delta = Parse(File("src/Mine.cs", "+mine\n"), File("docs/theirs.md", "+theirs\n"));
		var cumulative = Parse(File("src/Mine.cs", "+mine\n"));

		var scoped = PullRequestScope.Restrict(delta, cumulative);

		Assert.Equal(["src/Mine.cs"], Paths(scoped));
		Assert.Contains("+mine", scoped.Raw);
		Assert.DoesNotContain("theirs", scoped.Raw);
	}

	[Fact]
	public void A_delta_made_entirely_of_base_changes_comes_back_empty()
	{
		var delta = Parse(File("docs/theirs.md", "+theirs\n"));
		var cumulative = Parse(File("src/Mine.cs", "+mine\n"));

		var scoped = PullRequestScope.Restrict(delta, cumulative);

		Assert.True(scoped.IsEmpty);
		Assert.Empty(scoped.Files);
	}

	[Fact]
	public void A_file_both_sides_touched_is_kept_whole()
	{
		// The documented residual: the base's hunks in a file the PR also changes ride along.
		var delta = Parse(File("src/Shared.cs", "+from base\n+from the pull request\n"));
		var cumulative = Parse(File("src/Shared.cs", "+from the pull request\n"));

		var scoped = PullRequestScope.Restrict(delta, cumulative);

		Assert.Equal(["src/Shared.cs"], Paths(scoped));
		Assert.Contains("+from base", scoped.Raw);
	}

	[Fact]
	public void A_rename_in_the_delta_matches_the_cumulative_diff_on_its_old_path()
	{
		// The base renamed a file this PR edits; the cumulative diff still names it by the old path.
		var delta = Parse(Renamed("src/Old.cs", "src/New.cs", "+edit\n"));
		var cumulative = Parse(File("src/Old.cs", "+edit\n"));

		Assert.Equal(["src/New.cs"], Paths(PullRequestScope.Restrict(delta, cumulative)));
	}

	[Fact]
	public void A_rename_in_the_cumulative_diff_matches_a_delta_on_its_old_path()
	{
		var delta = Parse(File("src/Old.cs", "+edit\n"));
		var cumulative = Parse(Renamed("src/Old.cs", "src/New.cs", "+edit\n"));

		Assert.Equal(["src/Old.cs"], Paths(PullRequestScope.Restrict(delta, cumulative)));
	}

	[Fact]
	public void A_rename_on_both_sides_matches_on_its_new_path()
	{
		var delta = Parse(Renamed("src/Old.cs", "src/New.cs", "+edit\n"));
		var cumulative = Parse(Renamed("src/Old.cs", "src/New.cs", "+edit\n"));

		Assert.Equal(["src/New.cs"], Paths(PullRequestScope.Restrict(delta, cumulative)));
	}

	[Fact]
	public void A_file_the_pull_request_reverted_is_kept_while_a_finding_points_at_it()
	{
		// Added on an earlier turn, deleted on this one: gone from the cumulative diff at the new
		// head, but the deletion is what settles the finding filed against it.
		var delta = Parse(File("src/Gone.cs", "-was mine\n"), File("docs/theirs.md", "+theirs\n"));
		var cumulative = Parse(File("src/Mine.cs", "+mine\n"));

		var scoped = PullRequestScope.Restrict(delta, cumulative, ["src/Gone.cs", ""]);

		Assert.Equal(["src/Gone.cs"], Paths(scoped));
	}

	[Fact]
	public void A_file_the_pull_request_owned_at_the_last_review_and_has_now_reverted_is_kept()
	{
		// Last review: the PR changed A.cs and B.cs, and B.cs depends on A.cs. This push restores
		// A.cs to the base's version and adapts B.cs, alongside a merge from the base. A.cs is gone
		// from the cumulative diff at the new head, but the reversal is the PR's own work and B.cs
		// only makes sense next to it. The base's own file still drops out.
		var delta = Parse(
			File("src/A.cs", "-the pull request's change\n"),
			File("src/B.cs", "+now without A's change\n"),
			File("docs/theirs.md", "+theirs\n"));
		var cumulative = Parse(File("src/B.cs", "+now without A's change\n"));
		var previous = Parse(File("src/A.cs", "+the pull request's change\n"), File("src/B.cs", "+uses A\n"));

		var scoped = PullRequestScope.Restrict(delta, cumulative, previous: previous);

		Assert.Equal(["src/A.cs", "src/B.cs"], Paths(scoped));
	}

	[Fact]
	public void An_unusable_previous_diff_filters_nothing()
	{
		// Supplied but unreadable is not "the PR owned nothing": keep the whole delta.
		var delta = Parse(File("src/A.cs", "-reverted\n"), File("docs/theirs.md", "+theirs\n"));
		var cumulative = Parse(File("src/B.cs", "+b\n"));

		Assert.Same(delta, PullRequestScope.Restrict(delta, cumulative, previous: Diff.Parse("not a diff")));
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("not a diff at all")]
	public void An_unusable_cumulative_diff_filters_nothing(string? raw)
	{
		// No files is indistinguishable from "the PR changes nothing"; believing it would drop the
		// PR's own work, so the filter refuses to act on it.
		var delta = Parse(File("src/Mine.cs", "+mine\n"), File("docs/theirs.md", "+theirs\n"));

		var scoped = PullRequestScope.Restrict(delta, raw is null ? null : Diff.Parse(raw));

		Assert.Same(delta, scoped);
	}

	[Fact]
	public void A_delta_wholly_inside_the_pull_request_is_returned_as_is()
	{
		var delta = Parse(File("src/Mine.cs", "+mine\n"));

		Assert.Same(delta, PullRequestScope.Restrict(delta, Parse(File("src/Mine.cs", "+mine\n"))));
	}

	[Fact]
	public void RenamedFrom_reads_the_extended_header_and_is_null_without_one()
	{
		Assert.Equal("src/Old.cs", Parse(Renamed("src/Old.cs", "src/New.cs", "+x\n")).Files[0].RenamedFrom());
		Assert.Null(Parse(File("src/Mine.cs", "+rename from src/Other.cs\n")).Files[0].RenamedFrom());
	}

	[Fact]
	public void CarriedTo_moves_the_head_and_keeps_the_review()
	{
		var finding = new Finding(Severity.Major, "src/Mine.cs", 3, "t", "b");
		var prior = new ReviewSession("aaaaaaa", 2, "summary", [finding], 5, ["dropped"]);

		var carried = prior.CarriedTo("bbbbbbb", 9);

		Assert.Equal("bbbbbbb", carried.LastReviewedSha);
		Assert.Equal(3, carried.Turn);
		Assert.Equal(9, carried.LastSeenCommentId);
		Assert.Equal("summary", carried.Summary);
		Assert.Equal([finding], carried.OpenFindings);
		Assert.Equal(["dropped"], carried.DroppedTitles);
	}
}
