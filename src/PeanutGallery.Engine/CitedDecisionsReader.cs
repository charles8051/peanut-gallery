using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PeanutGallery.Core;

namespace PeanutGallery.Engine;

/// <summary>
/// Reads the decision documents a turn's citations need, given two probes: one lists the markdown
/// paths in the checkout, the other reads one path at a revision. The IO is the caller's - a
/// checkout and the GitHub contents API on the CLI - and which docs to read next is
/// <see cref="CitedDecisions.MissingDocIds"/>'s decision, so the shells cannot drift on it.
///
/// <para>The id-to-path index is built from the checkout, once per instance and only on the first
/// call that carries a citation: a run whose code cites nothing never lists a file. Each cited doc
/// is then read at <c>baseRevision</c> by the path the checkout gives it. A doc the pull request
/// moved is not at that path on the base, so its id stays indexed and its decisions come out as
/// not on the base revision. With no base revision (an offline run) the checkout is read instead,
/// and the library says so.</para>
///
/// <para>Shared by every persona in a run, which call it concurrently: the index and every read
/// of a cited doc are memoised, started on the run's token so one persona's deadline cannot cancel them for the
/// others, and awaited on the caller's.</para>
/// </summary>
public sealed class CitedDecisionsReader
{
	/// <summary>Lists the markdown files in the checkout, as repo-relative paths with '/' separators.</summary>
	private readonly Func<CancellationToken, Task<IReadOnlyList<string>>> _list;

	/// <summary>One path's text at a revision (null = the checkout), or null when it is missing,
	/// unreadable or over the shell's size cap.</summary>
	private readonly Func<string, string?, CancellationToken, Task<string?>> _read;

	private readonly string? _baseRevision;
	private readonly Action<string>? _log;
	private readonly CancellationToken _lifetime;
	private readonly Lazy<Task<IReadOnlyDictionary<string, IReadOnlyList<string>>?>> _index;
	private readonly ConcurrentDictionary<(string Path, string? Revision), Lazy<Task<string?>>> _reads = new();

	public CitedDecisionsReader(
		Func<CancellationToken, Task<IReadOnlyList<string>>> listMarkdown,
		Func<string, string?, CancellationToken, Task<string?>> read,
		string? baseRevision,
		Action<string>? log = null,
		CancellationToken lifetime = default)
	{
		ArgumentNullException.ThrowIfNull(listMarkdown);
		ArgumentNullException.ThrowIfNull(read);
		_list = listMarkdown;
		_read = read;
		_baseRevision = string.IsNullOrEmpty(baseRevision) ? null : baseRevision;
		_log = log;
		_lifetime = lifetime;
		// Off the caller's thread: a probe that completes synchronously would otherwise build the
		// whole index inside the first caller's call, before its WaitAsync could honour a deadline.
		_index = new Lazy<Task<IReadOnlyDictionary<string, IReadOnlyList<string>>?>>(
			() => Task.Run(BuildIndexAsync));
	}

	/// <summary>
	/// The library for <paramref name="cited"/>, or null when nothing is cited or the docs could
	/// not be listed or read. Null costs the block and never the review: the failure is logged
	/// here and the prompt is built as if no code cited anything.
	/// </summary>
	public async Task<DecisionLibrary?> ReadAsync(IReadOnlyList<DecisionId> cited, CancellationToken ct = default)
	{
		ArgumentNullException.ThrowIfNull(cited);
		if (cited.Count == 0)
		{
			return null;
		}

		try
		{
			var index = await _index.Value.WaitAsync(ct);
			if (index is null)
			{
				return null;
			}

			var docs = new SortedDictionary<string, DecisionDocument>(StringComparer.Ordinal);
			var asked = new HashSet<string>(StringComparer.Ordinal);
			while (true)
			{
				var library = Library(docs, index);

				// Each round asks only for ids not asked before, so a doc that cannot be read ends
				// the walk instead of being asked for forever.
				var missing = CitedDecisions.MissingDocIds(cited, library).Where(asked.Add).ToList();
				if (missing.Count == 0)
				{
					return library;
				}

				foreach (var docId in missing)
				{
					if (!index.TryGetValue(docId, out var paths))
					{
						continue;
					}

					// Every checkout path that declares the id, in order, until one declares it on the
					// base too. A path can hold a different doc on the base, or none: a pull request
					// that adds a file declaring an existing id must not hide the doc that has it.
					// A read that fails moves on to the next candidate; it fails the lookup only when no
					// candidate declares the id.
					Exception? failed = null;
					foreach (var path in paths)
					{
						ct.ThrowIfCancellationRequested();
						string? text;
						try
						{
							text = await ReadOnceAsync(path, _baseRevision).WaitAsync(ct);
						}
						catch (Exception e) when (!ct.IsCancellationRequested)
						{
							failed ??= e;
							continue;
						}

						if (text is null)
						{
							continue;
						}

						var doc = DecisionDocument.Parse(path, text);
						if (string.Equals(doc.Id, docId, StringComparison.Ordinal))
						{
							docs[docId] = doc;
							failed = null;
							break;
						}
					}

					if (failed is not null)
					{
						throw failed;
					}
				}
			}
		}
		catch (Exception e) when (!ct.IsCancellationRequested)
		{
			_log?.Invoke($"[decisions] could not read the cited decision documents ({e.Message}); " +
				"reviewing without them");
			return null;
		}
	}

	private DecisionLibrary Library(
		SortedDictionary<string, DecisionDocument> docs, IReadOnlyDictionary<string, IReadOnlyList<string>> index) =>
		new([.. docs.Values], [.. index.Keys], FromBaseRevision: _baseRevision is not null);

	/// <summary>
	/// Every doc id the checkout declares in frontmatter, to every path that declares it, in ordinal
	/// order so the index does not depend on the order the filesystem lists them in. Null when the listing fails, which is logged once
	/// and then answers every turn of the run.
	/// </summary>
	private async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>?> BuildIndexAsync()
	{
		try
		{
			var paths = await _list(_lifetime);
			var index = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
			foreach (var path in paths.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
			{
				// Read at the checkout, whatever the base: the index is what the pull request's own
				// tree declares, which is what lets a moved doc read as not on the base revision.
				// Not memoised: the index keeps each id and path, and every markdown body in the
				// repository would otherwise stay in memory for the run.
				var text = await _read(path, null, _lifetime);
				if (text is not null && DecisionDocument.Parse(path, text).Id is { } id)
				{
					index[id] = index.TryGetValue(id, out var earlier) ? [.. earlier, path] : [path];
				}
			}

			return index;
		}
		catch (Exception e) when (!_lifetime.IsCancellationRequested)
		{
			_log?.Invoke($"[decisions] could not list the repository's decision documents ({e.Message}); " +
				"reviewing without them");
			return null;
		}
	}

	/// <summary>One read per path and revision, shared by every caller. A read that does not succeed
	/// - it throws, faults or is cancelled - is forgotten once it has ended, so a later turn asks
	/// again instead of inheriting the failure. A read still running stays shared: a caller that
	/// stops waiting does not end it.</summary>
	private Task<string?> ReadOnceAsync(string path, string? revision)
	{
		var key = (path, revision);
		var entry = _reads.GetOrAdd(key, k => new Lazy<Task<string?>>(() => _read(k.Path, k.Revision, _lifetime)));
		var forget = new KeyValuePair<(string, string?), Lazy<Task<string?>>>(key, entry);
		Task<string?> task;
		try
		{
			task = entry.Value;
		}
		catch
		{
			// The probe threw before returning a task, and Lazy keeps that exception.
			_reads.TryRemove(forget);
			throw;
		}

		_ = task.ContinueWith(
			_ => _reads.TryRemove(forget),
			CancellationToken.None,
			TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
			TaskScheduler.Default);
		return task;
	}

	/// <summary>
	/// The markdown paths to index from a listing, at most <paramref name="max"/>: paths under
	/// <c>docs/</c> first, then the rest, each in ordinal order. The cut does not depend on the
	/// order the filesystem listed them in, and files a change adds elsewhere cannot push a doc
	/// under <c>docs/</c> out. <paramref name="dropped"/> counts what was left out. Pure.
	/// </summary>
	public static IReadOnlyList<string> CapListing(IEnumerable<string> paths, int max, out int dropped)
	{
		ArgumentNullException.ThrowIfNull(paths);
		var all = paths.Distinct(StringComparer.Ordinal)
			.OrderBy(p => p.StartsWith("docs/", StringComparison.Ordinal) ? 0 : 1)
			.ThenBy(p => p, StringComparer.Ordinal)
			.ToList();
		dropped = Math.Max(0, all.Count - max);
		return dropped == 0 ? all : all.GetRange(0, max);
	}
}
