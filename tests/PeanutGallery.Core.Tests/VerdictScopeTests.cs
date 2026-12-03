using System;
using System.Collections.Generic;
using System.Linq;
using CsCheck;
using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

/// <summary>
/// A reviewer can only resolve or withdraw a finding it raised. The model sees other reviewers'
/// findings in the conversation and may name one; that title must not be shown or counted as this
/// session's verdict (#112).
/// </summary>
public class VerdictScopeTests
{
	private static Finding F(string title) => new(Severity.Major, "a.cs", 1, title, "b");

	// A small pool, so generated verdicts often name an open title, in a different case or with
	// padding, and often name one the session never had.
	private static readonly Gen<string> Title = Gen.OneOfConst("null deref", "race", "leak", "key on runner", "off by one");

	private static readonly Gen<string> Spelled = Gen.Select(Title, Gen.Int[0, 3], (t, k) => k switch
	{
		0 => t,
		1 => t.ToUpperInvariant(),
		2 => "  " + t + " ",
		_ => t.Replace('o', 'O'),
	});

	private static readonly Gen<ReviewSession> Session = Gen.Select(
		Title.Array[0, 4], Gen.Int[0, 3],
		(titles, turn) => new ReviewSession(turn == 0 ? null : "sha", turn, "s", titles.Select(F).ToList()));

	private static readonly Gen<SessionUpdate> Update = Gen.Select(
		Spelled.Array[0, 5], Spelled.Array[0, 5],
		(resolved, withdrawn) => new SessionUpdate("s", [], resolved, withdrawn));

	private static string Key(string t) => t.Trim().ToUpperInvariant();

	private static HashSet<string> OpenKeys(ReviewSession s) => s.OpenFindings.Select(f => Key(f.Title)).ToHashSet();

	[Fact]
	public void Kept_verdicts_are_exactly_the_named_titles_the_session_holds() =>
		Gen.Select(Session, Update).Sample((prior, update) =>
		{
			var scoped = update.ScopedTo(prior);
			var open = OpenKeys(prior);

			foreach (var (raw, kept) in new[] { (update.Resolved, scoped.Resolved), (update.Withdrawn, scoped.Withdrawn) })
			{
				var expected = raw.Select(Key).Where(open.Contains).Distinct().ToList();
				Assert.Equal(expected, kept.Select(Key).ToList());
			}
		});

	[Fact]
	public void A_session_with_no_open_findings_keeps_no_verdicts() =>
		Update.Sample(update =>
		{
			var scoped = update.ScopedTo(ReviewSession.Initial);

			Assert.Empty(scoped.Resolved);
			Assert.Empty(scoped.Withdrawn);
		});

	[Fact]
	public void Scoping_is_idempotent_and_leaves_the_rest_of_the_update_alone() =>
		Gen.Select(Session, Update).Sample((prior, update) =>
		{
			var once = update.ScopedTo(prior);
			var twice = once.ScopedTo(prior);

			Assert.Equal(once.Resolved, twice.Resolved);
			Assert.Equal(once.Withdrawn, twice.Withdrawn);
			Assert.Same(update.Findings, once.Findings);
			Assert.Equal(update.Summary, once.Summary);
		});

	[Fact]
	public void Reconcile_verdicts_keep_only_titles_that_came_off_a_board() =>
		Gen.Select(Title.Array[0, 4], Spelled.Array[0, 5], Spelled.Array[0, 5]).Sample((removed, withdrawn, resolved) =>
		{
			var scoped = new ReconcileVerdicts(withdrawn, resolved).ScopedTo(removed);
			var off = removed.Select(Key).ToHashSet();

			Assert.Equal(withdrawn.Select(Key).Where(off.Contains).Distinct(), scoped.Withdrawn.Select(Key));
			Assert.Equal(resolved.Select(Key).Where(off.Contains).Distinct(), scoped.Resolved.Select(Key));
		});

	[Fact]
	public void A_first_turn_naming_another_reviewers_finding_renders_no_withdrawn_line()
	{
		var update = new SessionUpdate(
			"s", [F("own finding")], Resolved: ["someone else's finding"], Withdrawn: ["someone else's finding"]);

		var md = SessionCommentRenderer.Render(TestData.Architect, ReviewSession.Initial, update, "deadbeefcafe");

		Assert.DoesNotContain("Withdrawn", md);
		Assert.DoesNotContain("someone else's finding", md);
		Assert.Contains("own finding", md);
	}

	[Fact]
	public void A_later_turn_withdraws_its_own_finding_by_the_sessions_spelling()
	{
		var prior = new ReviewSession("sha0", 1, "s", [F("Null deref"), F("race")]);
		var update = new SessionUpdate("s", [F("race")], [], Withdrawn: ["  null DEREF ", "not mine"]);

		var md = SessionCommentRenderer.Render(TestData.Architect, prior, update, "deadbeefcafe");

		Assert.Contains("**Withdrawn (author-explained):** Null deref\n", md);
		Assert.DoesNotContain("not mine", md);
	}
}
