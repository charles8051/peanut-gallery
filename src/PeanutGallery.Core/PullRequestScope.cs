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
/// <para>File-level only. A file both the PR and the base changed keeps the base's hunks too; an
/// interdiff of the cumulative diff at the two heads would remove them, at the cost of a second
/// cumulative fetch per persona.</para>
/// </summary>
public static class PullRequestScope
{
	/// <summary>
	/// <paramref name="delta"/> without the files <paramref name="cumulative"/> does not touch,
	/// matching a renamed file on either of its paths.
	///
	/// <para>A missing or unusable cumulative diff returns the delta unchanged. That is the safe
	/// direction: a parse that yielded no files is indistinguishable from "this PR changes nothing",
	/// and believing it would drop every file the PR did change.</para>
	/// </summary>
	/// <param name="findingFiles">Files the reviewer's open findings point at, always kept. A file
	/// the PR added and then deleted, or restored to the base's version, is absent from the
	/// cumulative diff at the new head, yet the delta's change to it is exactly what should
	/// resolve a finding there. A PR file with no finding on it that is reverted this way drops
	/// out, which costs nothing: there is no finding for the reversal to settle.</param>
	public static Diff Restrict(Diff delta, Diff? cumulative, IEnumerable<string>? findingFiles = null)
	{
		if (cumulative is null || cumulative.IsEmpty || cumulative.Files.Count == 0)
		{
			return delta;
		}

		var touched = new HashSet<string>(
			(findingFiles ?? []).Where(p => !string.IsNullOrEmpty(p)), StringComparer.Ordinal);
		foreach (var f in cumulative.Files)
		{
			touched.Add(f.Path);
			if (f.RenamedFrom() is { } from)
			{
				touched.Add(from);
			}
		}

		var kept = delta.Files
			.Where(f => touched.Contains(f.Path) || (f.RenamedFrom() is { } from && touched.Contains(from)))
			.ToList();

		if (kept.Count == delta.Files.Count)
		{
			return delta;
		}

		return kept.Count == 0
			? Diff.Empty
			: new Diff(string.Join("\n", kept.Select(k => k.Segment)), kept);
	}
}
