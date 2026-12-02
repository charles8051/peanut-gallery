using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PeanutGallery.Core;

/// <summary>The PR facts a per-PR opt-out decision is made from.</summary>
public sealed record PullRequestMeta(IReadOnlyList<string> Labels, string Title, string Body, bool IsDraft);

/// <summary>
/// Per-PR opt-out policy: skip the review when the PR carries a skip <see cref="Labels"/>
/// label, a <see cref="Markers"/> marker (in the title outside a code span, or alone on a body
/// line outside a fenced code block), or (when <see cref="Drafts"/> is set) is a draft.
/// Pure + total; lives in config so it can't be misconfigured per-repo.
/// </summary>
public sealed record SkipPolicy(
	IReadOnlyList<string>? Labels,
	IReadOnlyList<string>? Markers,
	bool Drafts)
{
	/// <summary>Skip labels; empty when none were configured. Never null - see <see cref="Markers"/>.</summary>
	public IReadOnlyList<string> Labels { get; init; } = Labels ?? [];

	/// <summary>
	/// Title/body skip markers; empty when none were configured. Never null: a partial block such
	/// as <c>{"drafts": true}</c> reaches this constructor with two null lists from any
	/// reflection-based codec, and <see cref="Evaluate"/> would then throw on a PR that carries no
	/// skip signal at all (#194).
	/// </summary>
	public IReadOnlyList<string> Markers { get; init; } = Markers ?? [];

	public static SkipPolicy Default { get; } = new(
		["peanut-gallery: skip", "no-review"],
		["[skip-review]", "[no-peanut-gallery]"],
		false);

	/// <summary>(true, reason) when the PR opts out of review; (false, null) otherwise.</summary>
	public (bool Skip, string? Reason) Evaluate(PullRequestMeta pr)
	{
		if (Drafts && pr.IsDraft)
		{
			return (true, "draft PR");
		}

		foreach (var label in pr.Labels)
		{
			if (Labels.Any(l => string.Equals(l, label, StringComparison.OrdinalIgnoreCase)))
			{
				return (true, $"label '{label}'");
			}
		}

		foreach (var marker in Markers)
		{
			if (string.IsNullOrEmpty(marker))
			{
				continue;
			}

			if (TitleHasMarker(pr.Title, marker))
			{
				return (true, $"marker '{marker}' in title");
			}

			if (BodyHasMarker(pr.Body, marker))
			{
				return (true, $"marker '{marker}' on its own line in body");
			}
		}

		return (false, null);
	}

	// A title is one line and the conventional place for a "[skip ci]"-style tag, so the marker
	// may sit anywhere in it, but not inside a code span: that is how a title names the marker
	// rather than uses it (#20).
	private static bool TitleHasMarker(string? title, string marker)
		=> WithoutCodeSpans(title ?? "").Contains(marker, StringComparison.OrdinalIgnoreCase);

	// Prose that explains the opt-out quotes the marker mid-sentence, in a code span or in a
	// fenced example, and a substring match turned every such explanation into an opt-out (#20).
	// Only a line holding nothing but the marker, outside any fence, is a deliberate request.
	private static bool BodyHasMarker(string? body, string marker)
	{
		var fenceChar = '\0';
		var fenceLength = 0;
		foreach (var rawLine in (body ?? "").Split('\n'))
		{
			var line = rawLine.Trim();
			var (runChar, runLength) = FenceRun(line);
			if (fenceLength == 0)
			{
				if (runLength >= 3)
				{
					fenceChar = runChar;
					fenceLength = runLength;
					continue;
				}

				if (string.Equals(line, marker, StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
			}
			else if (runChar == fenceChar && runLength >= fenceLength && runLength == line.Length)
			{
				// CommonMark closes a fence only with the same character, at least as many of
				// them, and nothing else on the line; an unclosed fence runs to the end.
				fenceLength = 0;
			}
		}

		return false;
	}

	private static (char Char, int Length) FenceRun(string line)
	{
		if (line.Length == 0 || (line[0] != '`' && line[0] != '~'))
		{
			return ('\0', 0);
		}

		var n = 0;
		while (n < line.Length && line[n] == line[0])
		{
			n++;
		}

		return (line[0], n);
	}

	// CommonMark code span: a backtick run closed by the next run of exactly the same length.
	// An unmatched run is literal text, so it stays in the result.
	private static string WithoutCodeSpans(string text)
	{
		var sb = new StringBuilder(text.Length);
		var i = 0;
		while (i < text.Length)
		{
			if (text[i] != '`')
			{
				sb.Append(text[i++]);
				continue;
			}

			var open = BacktickRun(text, i);
			var close = FindBacktickRun(text, i + open, open);
			if (close < 0)
			{
				sb.Append('`', open);
				i += open;
				continue;
			}

			sb.Append(' ');
			i = close + open;
		}

		return sb.ToString();
	}

	private static int BacktickRun(string text, int start)
	{
		var n = 0;
		while (start + n < text.Length && text[start + n] == '`')
		{
			n++;
		}

		return n;
	}

	private static int FindBacktickRun(string text, int from, int length)
	{
		var i = from;
		while (i < text.Length)
		{
			if (text[i] != '`')
			{
				i++;
				continue;
			}

			var n = BacktickRun(text, i);
			if (n == length)
			{
				return i;
			}

			i += n;
		}

		return -1;
	}
}
