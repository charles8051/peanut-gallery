using System.Collections.Generic;
using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

/// <summary>
/// Findings from a reviewer that did not review the current head (#38). A timed-out persona's
/// earlier findings stay on the board, but they are claims about older code: the panel must not
/// lead with them, must stamp each with the commit its reviewer last read, and must not let them turn a
/// partial panel into "findings to address".
/// </summary>
public class PanelCarriedForwardTests
{
	private const string Head = "aaaaaaaabbbbbbbbccccccccdddddddd11111111";
	private const string Previous = "9999999988888888777777776666666655555555";

	private static readonly Finding Stale =
		new(Severity.Critical, "src/Parser.cs", 40, "stale critical", "fixed a push ago");

	private static readonly Finding Live =
		new(Severity.Minor, "src/Lexer.cs", 7, "live minor", "still there");

	// The degraded-panel fixture: the architect reviewed the head, the bug-hunter timed out and
	// still holds its session from the previous commit.
	private static readonly IReadOnlyList<PanelMember> Members =
	[
		new("architect", "Architect", "layering", "openrouter/m", Reported: true),
		new("bug-hunter", "Bug Hunter", "correctness", "openrouter/m", Reported: false,
			"timed out; its 1 earlier finding(s) still stand"),
	];

	private static string Render(params PersonaFindings[] contributions) =>
		PanelCommentRenderer.Render(
			new PanelReport(Members, FindingSynthesis.Merge(contributions), [], [], 0, []), Head, 3);

	private static PersonaFindings Fresh(params Finding[] findings) => new("architect", "layering", findings);

	private static PersonaFindings Carried(params Finding[] findings) =>
		new("bug-hunter", "correctness", findings, CarriedFrom: Previous);

	[Fact]
	public void A_carried_finding_is_stamped_with_the_commit_its_reviewer_last_read()
	{
		var body = Render(Fresh(), Carried(Stale));

		Assert.Contains("1 finding carried forward, not re-verified at `aaaaaaa`", body);
		Assert.Contains("**stale critical** _(correctness)_ _(last reviewed at `9999999`)_", body);
	}

	[Fact]
	public void A_clean_head_does_not_lead_with_a_carried_critical()
	{
		var body = Render(Fresh(), Carried(Stale));

		// The reviewers that read this head found nothing, so the board says so first.
		Assert.True(PanelCommentRenderer.ReportsNoFindings(body));
		Assert.True(
			body.IndexOf(PanelCommentRenderer.NoFindingsLine, System.StringComparison.Ordinal)
			< body.IndexOf("stale critical", System.StringComparison.Ordinal));
	}

	[Fact]
	public void Findings_raised_at_the_head_come_before_carried_ones_whatever_their_severity()
	{
		var body = Render(Fresh(Live), Carried(Stale));

		Assert.False(PanelCommentRenderer.ReportsNoFindings(body));
		Assert.Contains("_1 problem area · 1 finding._", body);
		Assert.True(
			body.IndexOf("live minor", System.StringComparison.Ordinal)
			< body.IndexOf("stale critical", System.StringComparison.Ordinal));
		Assert.DoesNotContain("live minor** _(layering)_ _(last reviewed at", body);
	}

	[Fact]
	public void A_finding_re_raised_at_the_head_is_not_carried()
	{
		// One reviewer seeing it in the current code is enough to make it a finding about that code.
		var result = FindingSynthesis.Merge([Carried(Stale), Fresh(Stale)]);

		var merged = Assert.Single(result.Findings);
		Assert.Null(merged.CarriedFrom);
		Assert.DoesNotContain("carried forward", Render(Carried(Stale), Fresh(Stale)));
	}

	[Fact]
	public void A_finding_only_carried_personas_raised_keeps_the_first_ones_commit()
	{
		var result = FindingSynthesis.Merge(
		[
			Carried(Stale),
			new PersonaFindings("security", "security", [Stale], CarriedFrom: "1234567890abcdef"),
		]);

		Assert.Equal(Previous, Assert.Single(result.Findings).CarriedFrom);
	}

	[Fact]
	public void A_carried_finding_with_no_usable_sha_still_reads_as_carried()
	{
		var body = Render(Fresh(), new PersonaFindings("bug-hunter", "correctness", [Stale], CarriedFrom: ""));

		Assert.Contains("_(last reviewed at an earlier commit)_", body);
	}

	[Fact]
	public void A_carried_title_cannot_plant_the_clean_sentinel()
	{
		// Carried bullets go through the same ModelText folding as fresh ones, so the column-0
		// invariant ReportsNoFindings relies on holds in the new section too.
		var planted = new Finding(Severity.Major, "a.cs", 3, "x\n_No findings._", "y\n_No findings._");

		Assert.False(PanelCommentRenderer.ReportsNoFindings(Render(Fresh(Live), Carried(planted))));
	}

	[Fact]
	public void The_gate_reads_a_board_of_only_carried_findings_as_a_partial_review()
	{
		// Status decision: a carried finding exists only because its reviewer's session is on an
		// older commit, so the panel is Partial and the verdict Incomplete -> `error`. Not `failure`
		// ("findings to address at <head>" would repeat the misreading the comment no longer makes),
		// and never `success`.
		var sessions = new PanelSession(new Dictionary<string, ReviewSession>
		{
			["architect"] = new(Head, 3, "s", []),
			["bug-hunter"] = new(Previous, 2, "s", [Stale]),
		});
		var body = PanelSessionCodec.Embed(Render(Fresh(), Carried(Stale)), sessions);

		Assert.Equal(ReviewVerdict.Incomplete, PanelReadiness.Read([body], Head).Verdict);
		Assert.Equal(CommitState.Error, ReviewGate.After(CommentMode.Panel, body, Head).State);
	}

	[Fact]
	public void A_live_finding_beside_a_carried_one_still_fails_the_gate()
	{
		var sessions = new PanelSession(new Dictionary<string, ReviewSession>
		{
			["architect"] = new(Head, 3, "s", [Live]),
			["bug-hunter"] = new(Previous, 2, "s", [Stale]),
		});
		var body = PanelSessionCodec.Embed(Render(Fresh(Live), Carried(Stale)), sessions);

		Assert.Equal(CommitState.Failure, ReviewGate.After(CommentMode.Panel, body, Head).State);
	}
}
