using CsCheck;
using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

// A comment is a persona's, or the panel's, only by its own first-line marker. Review text keeps '<'
// inside code spans, so another comment can quote a marker anywhere below its own.
public class CommentMarkerMatchTests
{
	private static readonly string ArchitectMarker = CommentRenderer.Marker("architect");
	private static readonly string HunterMarker = CommentRenderer.Marker("bug-hunter");
	private static readonly string PanelMarker = CommentRenderer.Marker(PanelCommentRenderer.PanelId);

	private static string Quoting(string ownMarker, string quoted) =>
		$"{ownMarker}\n### review\n\n- the fixture writes `{quoted}` here\n";

	[Fact]
	public void IsMarked_reads_only_the_first_line()
	{
		Assert.True(CommentSync.IsMarked(Quoting(ArchitectMarker, HunterMarker), ArchitectMarker));
		Assert.False(CommentSync.IsMarked(Quoting(ArchitectMarker, HunterMarker), HunterMarker));
		Assert.False(CommentSync.IsMarked("plain text " + HunterMarker, HunterMarker));
	}

	[Fact]
	public void Plan_does_not_update_a_comment_that_only_quotes_the_marker()
	{
		var plan = CommentSync.Plan(
			[new ExistingComment(1, Quoting(ArchitectMarker, HunterMarker))],
			[HunterMarker + "\nnew review"]);

		Assert.Equal(UpsertAction.Create, Assert.Single(plan).Action);
	}

	[Fact]
	public void Readiness_does_not_take_a_comment_quoting_the_panel_marker_for_the_panel()
	{
		var readiness = PanelReadiness.Read([Quoting(ArchitectMarker, PanelMarker)], "sha1");

		Assert.Equal(PanelArrival.Absent, readiness.Arrival);
	}

	[Fact]
	public void A_quoted_marker_never_makes_another_comment_match() =>
		Gen.Select(Gen.OneOfConst("architect", "bug-hunter", "panel"), Gen.String[0, 40], Gen.String[0, 40])
			.Sample((id, before, after) =>
			{
				var marker = CommentRenderer.Marker(id);
				var body = $"{ArchitectMarker.Replace("architect", "own")}\n{before}`{marker}`{after}";
				return !CommentSync.IsMarked(body, marker);
			});
}
