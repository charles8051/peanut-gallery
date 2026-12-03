using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PeanutGallery.Core;

/// <summary>
/// Policy for trimming a diff before review: drop low-signal files matching
/// <see cref="IgnoreGlobs"/> (plus binary + rename-only files, handled intrinsically),
/// then keep the rest within <see cref="MaxBytes"/>. Lives in config; defaults below.
/// </summary>
public sealed record DiffFilterPolicy(IReadOnlyList<string>? IgnoreGlobs, int? MaxBytes)
{
	/// <summary>The byte budget a config inherits when it does not name one.</summary>
	public const int DefaultMaxBytes = 128 * 1024;

	/// <summary>
	/// The byte budget this filter actually enforces: the configured one if a config authored it -
	/// including a deliberate <c>0</c> - else <see cref="DefaultMaxBytes"/>.
	///
	/// <para><b>The single resolution point.</b> Every consumer calls this rather than reading
	/// <see cref="MaxBytes"/>, exactly as they call <see cref="Persona.SamplingTemperature"/>
	/// rather than reading <see cref="Persona.Temperature"/>. <see cref="MaxBytes"/> has to be
	/// nullable for the same reason that one is: a non-nullable <c>int</c> cannot tell an omitted
	/// JSON key from a deliberate <c>0</c>, so <c>{"filter": {"ignoreGlobs": ["*.log"]}}</c>
	/// decoded to a budget of zero bytes, <see cref="DiffFilter.Apply"/> omitted every file, and
	/// the panel reviewed an empty diff - which renders as a clean review rather than as the
	/// config error it is.</para>
	/// </summary>
	public int ByteBudget() => MaxBytes ?? DefaultMaxBytes;

	/// <summary>
	/// This policy with its budget lowered to <paramref name="cap"/>, never raised. A shrink retry
	/// filters with it so it sends a subset of the first request's files: a cap above the configured
	/// budget would keep files the first request left out, whose citations were never read.
	/// </summary>
	public DiffFilterPolicy CappedAt(int cap) => this with { MaxBytes = Math.Min(cap, ByteBudget()) };

	/// <summary>
	/// The globs to drop; empty when the config's <c>filter</c> block named none. Never null: a
	/// partial block such as <c>{"maxBytes": 200000}</c> reaches this constructor with a null
	/// list from any reflection-based codec, and the filter fold would then take down the review
	/// rather than report a config problem (#194). Note that an omitted <c>ignoreGlobs</c> means
	/// exactly what it says - ignore nothing - it does not inherit <see cref="Default"/>'s list.
	/// </summary>
	public IReadOnlyList<string> IgnoreGlobs { get; init; } = IgnoreGlobs ?? [];

	public static DiffFilterPolicy Default { get; } = new(
		[
			"*.lock", "package-lock.json", "yarn.lock", "pnpm-lock.yaml", "Cargo.lock", "packages.lock.json",
			"**/obj/**", "**/bin/**", "**/node_modules/**", "**/dist/**", "**/vendor/**",
			"*.min.js", "*.min.css", "*.Designer.cs", "*.g.cs", "*.generated.cs",
		],
		DefaultMaxBytes);
}

/// <summary>A file left out of the reviewed diff, with why.</summary>
public sealed record OmittedFile(string Path, string Reason)
{
	/// <summary>The reason for a file the byte budget cut, as opposed to one the filter dropped.</summary>
	public const string SizeBudget = "size budget";
}

/// <summary>The trimmed diff plus the files it left out (so the prompt can disclose them).</summary>
/// <param name="CutBytes">Bytes the byte budget cut, summed as each segment is cut rather than
/// re-derived from <paramref name="Omitted"/> afterwards: paths are not unique keys (see #97).</param>
public sealed record FilteredDiff(Diff Diff, IReadOnlyList<OmittedFile> Omitted, int CutBytes = 0);

/// <summary>
/// Pure relevance filter + size cap. Drops binary, rename-only, and ignore-glob files,
/// then enforces the byte budget by omitting the largest remaining files first (so the
/// most files possible are reviewed). Rebuilds <see cref="Diff.Raw"/> from the kept
/// segments in original order. Never throws; an all-omitted result is valid (the caller
/// discloses it).
/// </summary>
public static class DiffFilter
{
	public static FilteredDiff Apply(Diff diff, DiffFilterPolicy policy)
	{
		var omitted = new List<OmittedFile>();
		var candidates = new List<DiffFile>();

		foreach (var f in diff.Files)
		{
			if (f.IsBinary)
			{
				omitted.Add(new OmittedFile(f.Path, "binary"));
			}
			else if (f.IsRenameOnly)
			{
				omitted.Add(new OmittedFile(f.Path, "rename-only"));
			}
			else if (policy.IgnoreGlobs.Any(g => Glob.IsMatch(g, f.Path)))
			{
				omitted.Add(new OmittedFile(f.Path, "ignored"));
			}
			else
			{
				candidates.Add(f);
			}
		}

		List<DiffFile> kept;
		var cutBytes = 0;
		if (candidates.Sum(Bytes) <= policy.ByteBudget())
		{
			kept = candidates;
		}
		else
		{
			// Drop the largest first until under budget; keep the survivors in original order.
			var keep = new HashSet<DiffFile>();
			var budget = policy.ByteBudget();
			foreach (var f in candidates.OrderBy(Bytes))
			{
				if (budget - Bytes(f) >= 0)
				{
					budget -= Bytes(f);
					keep.Add(f);
				}
				else
				{
					omitted.Add(new OmittedFile(f.Path, OmittedFile.SizeBudget));
					cutBytes += Bytes(f);
				}
			}

			kept = candidates.Where(keep.Contains).ToList();
		}

		var rebuilt = string.Join("\n", kept.Select(k => k.Segment));
		return new FilteredDiff(new Diff(rebuilt, kept), omitted, cutBytes);
	}

	private static int Bytes(DiffFile f) => Encoding.UTF8.GetByteCount(f.Segment);
}

/// <summary>
/// What <see cref="DiffFilter"/> took out of one diff, as the three numbers the metrics ledger keeps
/// (#35): files the relevance filter dropped (binary, rename-only, ignore-glob), bytes the byte
/// budget cut, and bytes left to send. Recorded so whether the cap needs chunking behind it is a
/// question the ledger can answer, rather than one argued from a single large PR.
/// </summary>
public sealed record DiffTrim(int Dropped, int CutBytes, int SentBytes)
{
	/// <summary>True when the byte budget cut anything, which is the case chunking would serve.
	/// Filter drops alone do not count: those files are low-signal by design.</summary>
	public bool HitBudget => CutBytes > 0;

	/// <summary>
	/// The trim to record for a run, or null for unknown. An unresolved diff (null) and the
	/// <see cref="Diff.Empty"/> sentinel a run without a base ref resolves to are both unknown, not
	/// an untrimmed run of zero bytes. Total: this runs after the review, between the engine and the
	/// final PR write, so a fault in a metric must cost the metric and never the review.
	/// </summary>
	public static DiffTrim? Measure(Diff? cumulative, DiffFilterPolicy policy)
	{
		if (cumulative is null || cumulative.IsEmpty)
		{
			return null;
		}

		try
		{
			return Of(cumulative, policy);
		}
		catch (Exception)
		{
			return null;
		}
	}

	public static DiffTrim Of(Diff diff, DiffFilterPolicy policy)
	{
		var filtered = DiffFilter.Apply(diff, policy);
		return new DiffTrim(
			filtered.Omitted.Count(o => o.Reason != OmittedFile.SizeBudget),
			filtered.CutBytes,
			Encoding.UTF8.GetByteCount(filtered.Diff.Raw));
	}
}
