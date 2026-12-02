using System;
using System.Collections.Generic;
using System.Linq;

namespace PeanutGallery.Core;

/// <summary>
/// Narrows a continued turn's delta to the files the pull request itself changes (#87).
///
/// <para>A continued turn's delta is <c>compare/{lastReviewed}...{head}</c>. Once the branch is
/// updated from its base, the last reviewed commit is an ancestor of the merge, so that compare
/// carries every change the merge brought in from the base. None of those are the PR's work, and
/// a finding on one blocks a gate the author cannot clear. A file the base alone touched is absent
/// from the PR's cumulative diff (merge base to head), which is what this filter keys on.</para>
///
/// <para>Absence from the cumulative diff at the new head is not enough on its own: a file the PR
/// changed earlier and has now reverted (deleted again, or restored to the base's version) is
/// absent too, and the reversal is the PR's own work that other files may depend on. The PR's
/// cumulative diff at the last reviewed commit tells the two apart, so a shell that can fetch it
/// passes it as <c>previous</c>.</para>
///
/// <para>File-level only. A file both the PR and the base changed keeps the base's hunks too; an
/// interdiff of the cumulative diff at the two heads would remove them.</para>
/// </summary>
public static class PullRequestScope
{
	/// <summary>
	/// <paramref name="delta"/> without the files the pull request does not own, matching a renamed
	/// file on either of its paths. A file is owned when it is in <paramref name="cumulative"/>, in
	/// <paramref name="previous"/>, or named by <paramref name="findingFiles"/>.
	///
	/// <para>A missing or unusable <paramref name="cumulative"/> returns the delta unchanged, and so
	/// does a <paramref name="previous"/> that was supplied but is unusable. That is the safe
	/// direction: a parse that yielded no files is indistinguishable from "this PR changed nothing",
	/// and believing it would drop files the PR did change. A null <paramref name="previous"/> means
	/// it was not consulted.</para>
	/// </summary>
	/// <param name="cumulative">The PR's cumulative diff at the new head (base...head).</param>
	/// <param name="findingFiles">Files the reviewer's open findings point at, always kept, so a
	/// reversal that should resolve a finding reaches the reviewer even when
	/// <paramref name="previous"/> could not be had.</param>
	/// <param name="previous">The PR's cumulative diff at the last reviewed commit
	/// (base...lastReviewed). A delta file in it was the PR's before this push, so a change to it
	/// now is a reversal of the PR's own work, not a change from the base.</param>
	public static Diff Restrict(
		Diff delta, Diff? cumulative, IEnumerable<string>? findingFiles = null, Diff? previous = null)
	{
		if (!Usable(cumulative) || (previous is not null && !Usable(previous)))
		{
			return delta;
		}

		var owned = new HashSet<string>(
			(findingFiles ?? []).Where(p => !string.IsNullOrEmpty(p)), StringComparer.Ordinal);
		AddPaths(owned, cumulative!);
		if (previous is not null)
		{
			AddPaths(owned, previous);
		}

		var kept = delta.Files
			.Where(f => owned.Contains(f.Path) || (f.RenamedFrom() is { } from && owned.Contains(from)))
			.ToList();

		if (kept.Count == delta.Files.Count)
		{
			return delta;
		}

		return kept.Count == 0
			? Diff.Empty
			: new Diff(string.Join("\n", kept.Select(k => k.Segment)), kept);
	}

	private static bool Usable(Diff? d) => d is not null && !d.IsEmpty && d.Files.Count > 0;

	private static void AddPaths(HashSet<string> set, Diff diff)
	{
		foreach (var f in diff.Files)
		{
			set.Add(f.Path);
			if (f.RenamedFrom() is { } from)
			{
				set.Add(from);
			}
		}
	}
}
