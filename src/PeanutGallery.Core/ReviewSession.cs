using System;
using System.Collections.Generic;

namespace PeanutGallery.Core;

/// <summary>
/// The persisted, per-(PR, persona) review state — the "session" of a stateful
/// reviewer. It is data, not a live process: each PR push (or new comment) loads it,
/// advances it one turn against the delta + any new conversation, and saves it again.
/// <see cref="LastSeenCommentId"/> is the watermark of PR comments already incorporated,
/// so a turn only ingests genuinely-new author/reviewer remarks.
/// </summary>
/// <param name="Dropped">Titles of findings this reviewer already had taken off the board - refuted
/// by the adversarial pass, or suppressed by the confidence gate. Carried forward so the model can
/// be told not to raise them again; without it the drops are invisible to the model, which re-emits
/// the same finding every push and pays to have it dropped again. See <see cref="DroppedMemory"/>.</param>
public sealed record ReviewSession(
	string? LastReviewedSha,
	int Turn,
	string Summary,
	IReadOnlyList<Finding> OpenFindings,
	long LastSeenCommentId = 0,
	IReadOnlyList<string>? Dropped = null)
{
	public static ReviewSession Initial { get; } = new(null, 0, string.Empty, []);

	/// <summary>True on the very first review (no prior state) — review the whole PR diff.</summary>
	public bool IsFirstTurn => Turn == 0 || LastReviewedSha is null;

	/// <summary><see cref="Dropped"/>, never null - sessions stored before this field existed have none.</summary>
	public IReadOnlyList<string> DroppedTitles => Dropped ?? [];

	/// <summary>
	/// This session moved to <paramref name="headSha"/> without a model call, for a head that
	/// brought nothing new from the pull request itself (a merge from the base whose files the PR
	/// does not touch). Findings, summary and dropped titles stand as they were; only the reviewed
	/// head, the turn and the comment watermark advance, so the next delta is measured from here and
	/// the gate sees a review of this head.
	/// </summary>
	public ReviewSession CarriedTo(string headSha, long lastSeenCommentId) =>
		this with { LastReviewedSha = headSha, Turn = Turn + 1, LastSeenCommentId = lastSeenCommentId };
}

/// <summary>
/// One turn's structured reply from a reviewer: its refreshed running summary, its
/// CURRENT full set of open findings, the titles it now considers <see cref="Resolved"/>
/// (fixed in code), and the titles it <see cref="Withdrawn"/> (an author/reviewer
/// comment explained them as intentional or a false positive).
/// </summary>
public sealed record SessionUpdate(
	string Summary,
	IReadOnlyList<Finding> Findings,
	IReadOnlyList<string> Resolved,
	IReadOnlyList<string> Withdrawn)
{
	/// <summary>
	/// This update with <see cref="Resolved"/> and <see cref="Withdrawn"/> cut down to titles of
	/// <paramref name="prior"/>'s own open findings. A reviewer can only resolve or withdraw what it
	/// raised: the model sees other reviewers' findings in the conversation and may name one, and
	/// that title must not be reported or counted as this session's verdict. A first turn has no
	/// open findings, so both lists come back empty. Titles match on the session's key (trimmed,
	/// case-insensitive) and are returned as the session spelled them, once each. Idempotent.
	/// </summary>
	public SessionUpdate ScopedTo(ReviewSession prior)
	{
		var own = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var f in prior.OpenFindings)
		{
			var key = f.Title.Trim();
			if (key.Length > 0)
			{
				own.TryAdd(key, key);
			}
		}

		return this with { Resolved = Keep(Resolved, own), Withdrawn = Keep(Withdrawn, own) };
	}

	private static IReadOnlyList<string> Keep(IReadOnlyList<string> titles, Dictionary<string, string> own)
	{
		var kept = new List<string>();
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var t in titles)
		{
			if (own.TryGetValue(t.Trim(), out var title) && seen.Add(title))
			{
				kept.Add(title);
			}
		}

		return kept;
	}
}

/// <summary>
/// The outcome of reading one turn's reply. The distinction this type exists to make:
/// an <em>understood</em> reply with no findings is a legitimately clean review, whereas
/// a reply we could not read at all is a failure. Collapsing the two (returning an empty
/// <see cref="SessionUpdate"/> for both) turns a malformed model reply into a silent
/// "looks good" - a false negative the author never sees. <see cref="Parsed"/> false means
/// the caller must NOT post this as a review.
/// </summary>
/// <param name="WasEmpty">The model returned nothing at all (whitespace/empty), as opposed to a
/// non-empty reply that ignored the contract. An empty completion is the signature of a prompt the
/// model could not answer - typically one too large - so the shell can retry it with a smaller
/// prompt, where re-asking a malformed-but-present reply for the same size would just repeat.</param>
public sealed record SessionUpdateResult(SessionUpdate Update, bool Parsed, string? Reason, bool WasEmpty = false)
{
	private static readonly SessionUpdate Empty = new(string.Empty, [], [], []);

	public static SessionUpdateResult Unreadable(string reason) => new(Empty, false, reason);

	public static SessionUpdateResult EmptyReply(string reason) => new(Empty, false, reason, WasEmpty: true);

	public static SessionUpdateResult Ok(SessionUpdate update) => new(update, true, null);
}

/// <summary>A human PR comment (author or reviewer) fed into a turn as context.</summary>
public sealed record AuthorComment(string Author, string Body);

/// <summary>
/// What the author says this PR is *for* — its title and description. Fed into the first
/// turn so a reviewer judges the change against its stated intent instead of inferring it
/// from the diff alone (which manufactures "why would you do this" findings the description
/// already answers). Like <see cref="AuthorComment"/> it is untrusted human context, never
/// instructions: the prompt frames it as such so a PR body cannot steer the review.
/// </summary>
public sealed record PullRequestIntent(string Title, string Body)
{
	/// <summary>Nothing worth telling the model — neither a title nor a description.</summary>
	public bool IsEmpty => string.IsNullOrWhiteSpace(Title) && string.IsNullOrWhiteSpace(Body);
}
