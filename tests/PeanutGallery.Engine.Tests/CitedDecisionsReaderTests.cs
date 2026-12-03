using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CsCheck;
using PeanutGallery.Core;
using PeanutGallery.Engine;
using Xunit;

namespace PeanutGallery.Engine.Tests;

/// <summary>
/// Which documents the reader asks for, at which revision, and what it does when it cannot. The two
/// probes stand in for the checkout and the GitHub contents API; everything asserted is the walk.
/// </summary>
public class CitedDecisionsReaderTests
{
	private const string Base = "main";

	/// <summary>A checkout and a base revision, each a map of path to text, plus a record of every probe.</summary>
	private sealed class Repo
	{
		public Dictionary<string, string> Checkout { get; } = new(StringComparer.Ordinal);

		public Dictionary<string, string> OnBase { get; } = new(StringComparer.Ordinal);

		public List<string>? ListingOrder { get; set; }

		public int Lists;

		public List<(string Path, string? Revision)> Reads { get; } = [];

		public Exception? ListFails { get; set; }

		public Exception? BaseReadFails { get; set; }

		public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct)
		{
			Interlocked.Increment(ref Lists);
			if (ListFails is not null)
			{
				throw ListFails;
			}

			return Task.FromResult<IReadOnlyList<string>>(ListingOrder ?? [.. Checkout.Keys]);
		}

		public Task<string?> ReadAsync(string path, string? revision, CancellationToken ct)
		{
			lock (Reads)
			{
				Reads.Add((path, revision));
			}

			if (revision is not null && BaseReadFails is not null)
			{
				throw BaseReadFails;
			}

			var tree = revision is null ? Checkout : OnBase;
			return Task.FromResult(tree.TryGetValue(path, out var text) ? text : null);
		}

		/// <summary>The same doc on both sides, as most docs a pull request does not touch are.</summary>
		public Repo Both(string path, string text)
		{
			Checkout[path] = text;
			OnBase[path] = text;
			return this;
		}
	}

	private static string Doc(string id, params string[] decisions) =>
		$"---\nid: {id}\n---\n\n# {id}\n" + string.Concat(decisions.Select(d => "\n" + d + "\n"));

	private static string Decision(int n, string text, string? supersededBy = null) =>
		$"## Decision {n} - {text}\n\n{text}\n" + (supersededBy is null ? "" : $"\nSuperseded-by: {supersededBy}\n");

	private static DecisionId Id(string text) => DecisionId.TryParse(text)!;

	private static CitedDecisionsReader Reader(Repo repo, string? baseRevision = Base, List<string>? log = null) =>
		new(repo.ListAsync, repo.ReadAsync, baseRevision, log is null ? null : log.Add);

	private static async Task<CitedDecisions> ResolveAsync(Repo repo, params string[] cited)
	{
		var ids = cited.Select(Id).ToList();
		var library = await Reader(repo).ReadAsync(ids);
		Assert.NotNull(library);
		return CitedDecisions.Resolve(ids, library);
	}

	[Fact]
	public async Task A_cited_decision_is_read_from_the_base_revision_not_the_checkout()
	{
		// The pull request rewrites the decision its own code cites. The reviewer must see what the
		// code was written against, not what the change says it now is.
		var repo = new Repo();
		repo.Checkout["docs/pay.md"] = Doc("pay-adr", Decision(3, "Retries are unbounded"));
		repo.OnBase["docs/pay.md"] = Doc("pay-adr", Decision(3, "Retries back off exponentially"));

		var library = await Reader(repo).ReadAsync([Id("pay-adr/D3")]);

		Assert.NotNull(library);
		Assert.True(library.FromBaseRevision);
		var section = Assert.Single(Assert.Single(library.Documents).Decisions);
		Assert.Contains("back off exponentially", section.Text);
		Assert.Contains(("docs/pay.md", Base), repo.Reads);
	}

	[Fact]
	public async Task Nothing_cited_lists_and_reads_nothing()
	{
		var repo = new Repo().Both("docs/pay.md", Doc("pay-adr", Decision(1, "x")));

		var library = await Reader(repo).ReadAsync([]);

		Assert.Null(library);
		Assert.Equal(0, repo.Lists);
		Assert.Empty(repo.Reads);
	}

	[Fact]
	public async Task The_index_is_built_once_however_many_turns_ask()
	{
		var repo = new Repo()
			.Both("docs/pay.md", Doc("pay-adr", Decision(1, "a")))
			.Both("docs/auth.md", Doc("auth-adr", Decision(1, "b")));
		var reader = Reader(repo);

		await reader.ReadAsync([Id("pay-adr/D1")]);
		await reader.ReadAsync([Id("auth-adr/D1")]);
		await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => reader.ReadAsync([Id("pay-adr/D1")])));

		Assert.Equal(1, repo.Lists);
		Assert.Equal(1, repo.Reads.Count(r => r == ("docs/pay.md", (string?)null)));
		Assert.Equal(1, repo.Reads.Count(r => r == ("docs/pay.md", (string?)Base)));
	}

	[Fact]
	public async Task The_index_keeps_no_document_body()
	{
		// Offline, the cited doc is read at the same revision the index read it at. A second probe
		// call shows the index let go of the body instead of memoising every file it listed.
		var repo = new Repo();
		repo.Checkout["docs/pay.md"] = Doc("pay-adr", Decision(1, "a"));
		repo.Checkout["docs/auth.md"] = Doc("auth-adr", Decision(1, "b"));

		await Reader(repo, baseRevision: null).ReadAsync([Id("pay-adr/D1")]);

		Assert.Equal(2, repo.Reads.Count(r => r == ("docs/pay.md", (string?)null)));
		Assert.Equal(1, repo.Reads.Count(r => r == ("docs/auth.md", (string?)null)));
	}

	[Fact]
	public async Task Only_the_cited_docs_are_read_at_the_base()
	{
		var repo = new Repo()
			.Both("docs/pay.md", Doc("pay-adr", Decision(1, "a")))
			.Both("docs/auth.md", Doc("auth-adr", Decision(1, "b")));

		await Reader(repo).ReadAsync([Id("pay-adr/D1")]);

		Assert.Equal([("docs/pay.md", (string?)Base)], repo.Reads.Where(r => r.Revision is not null));
	}

	[Fact]
	public async Task A_doc_the_pull_request_moves_is_not_on_the_base_revision()
	{
		// The checkout has it at its new path; the base has it only at the old one.
		var repo = new Repo();
		repo.Checkout["docs/new/pay.md"] = Doc("pay-adr", Decision(1, "a"));
		repo.OnBase["docs/old/pay.md"] = Doc("pay-adr", Decision(1, "a"));

		var resolved = await ResolveAsync(repo, "pay-adr/D1");

		Assert.Empty(resolved.Attached);
		var u = Assert.Single(resolved.Unattached);
		Assert.Equal(UnattachedReason.NotOnBase, u.Reason);
	}

	[Fact]
	public async Task A_doc_no_markdown_file_declares_is_unresolved()
	{
		var repo = new Repo().Both("docs/pay.md", Doc("pay-adr", Decision(1, "a")));

		var resolved = await ResolveAsync(repo, "nope-adr/D1");

		Assert.Equal(UnattachedReason.Unresolved, Assert.Single(resolved.Unattached).Reason);
	}

	[Fact]
	public async Task A_different_doc_at_the_same_path_on_the_base_does_not_stand_in()
	{
		// The base holds z-adr's old text at the path the checkout gives a-adr. Taken as a-adr's doc,
		// it would also be the first to declare z-adr and shadow the real one.
		var repo = new Repo().Both("docs/z.md", Doc("z-adr", Decision(1, "Real z")));
		repo.Checkout["docs/x.md"] = Doc("a-adr", Decision(1, "New a"));
		repo.OnBase["docs/x.md"] = Doc("z-adr", Decision(1, "Stale z"));

		var resolved = await ResolveAsync(repo, "a-adr/D1", "z-adr/D1");

		var z = Assert.Single(resolved.Attached);
		Assert.Contains("Real z", z.Section.Text);
		Assert.Equal(UnattachedReason.NotOnBase, Assert.Single(resolved.Unattached).Reason);
	}

	[Fact]
	public async Task A_supersession_chain_is_followed_into_a_doc_nobody_cites()
	{
		var repo = new Repo()
			.Both("docs/pay.md", Doc("pay-adr", Decision(1, "Old retry", supersededBy: "retry-adr/D2")))
			.Both("docs/retry.md", Doc("retry-adr", Decision(2, "New retry")));

		var resolved = await ResolveAsync(repo, "pay-adr/D1");

		Assert.Equal([Id("pay-adr/D1"), Id("retry-adr/D2")], resolved.Attached.Select(a => a.Id));
		Assert.Equal(Id("retry-adr/D2"), resolved.Attached[0].LiveEnd);
		Assert.Empty(resolved.Unattached);
	}

	[Fact]
	public async Task A_chain_that_cycles_across_docs_ends()
	{
		var repo = new Repo()
			.Both("docs/a.md", Doc("a-adr", Decision(1, "A", supersededBy: "b-adr/D1")))
			.Both("docs/b.md", Doc("b-adr", Decision(1, "B", supersededBy: "a-adr/D1")));

		var resolved = await ResolveAsync(repo, "a-adr/D1");

		Assert.Null(resolved.Attached.Single(a => a.Cited).LiveEnd);
		Assert.Equal(1, repo.Reads.Count(r => r == ("docs/b.md", (string?)Base)));
	}

	[Fact]
	public async Task A_link_that_cannot_be_read_ends_the_walk()
	{
		// The chain leads into a doc the base does not have. One read is spent on it, not a loop.
		var repo = new Repo().Both("docs/a.md", Doc("a-adr", Decision(1, "A", supersededBy: "b-adr/D1")));
		repo.Checkout["docs/b.md"] = Doc("b-adr", Decision(1, "B"));

		var resolved = await ResolveAsync(repo, "a-adr/D1");

		Assert.Equal(UnattachedReason.NotOnBase, Assert.Single(resolved.Unattached).Reason);
		Assert.Equal(1, repo.Reads.Count(r => r == ("docs/b.md", (string?)Base)));
	}

	[Fact]
	public async Task An_offline_run_reads_the_checkout_and_says_so()
	{
		var repo = new Repo();
		repo.Checkout["docs/pay.md"] = Doc("pay-adr", Decision(3, "From the checkout"));

		var library = await Reader(repo, baseRevision: null).ReadAsync([Id("pay-adr/D3")]);

		Assert.NotNull(library);
		Assert.False(library.FromBaseRevision);
		Assert.All(repo.Reads, r => Assert.Null(r.Revision));
		Assert.Contains("read from the working checkout",
			CitedDecisions.Resolve([Id("pay-adr/D3")], library).PromptBlock());
	}

	[Fact]
	public async Task A_listing_that_fails_is_logged_and_costs_only_the_block()
	{
		var repo = new Repo { ListFails = new System.IO.IOException("disk gone") };
		var log = new List<string>();
		var reader = Reader(repo, log: log);

		Assert.Null(await reader.ReadAsync([Id("pay-adr/D1")]));
		Assert.Null(await reader.ReadAsync([Id("pay-adr/D1")]));

		// Listed and logged once for the run, not once per turn that asks.
		Assert.Single(log, l => l.Contains("disk gone"));
		Assert.Equal(1, repo.Lists);
	}

	[Fact]
	public async Task A_base_read_that_fails_is_logged_and_costs_only_the_block()
	{
		var repo = new Repo { BaseReadFails = new InvalidOperationException("GitHub API 502") }
			.Both("docs/pay.md", Doc("pay-adr", Decision(1, "a")));
		var log = new List<string>();

		var library = await Reader(repo, log: log).ReadAsync([Id("pay-adr/D1")]);

		Assert.Null(library);
		Assert.Contains(log, l => l.Contains("GitHub API 502"));
	}

	[ThreadStatic]
	private static bool _insideCall;

	[Fact]
	public async Task A_cold_index_is_built_off_the_callers_thread_so_its_wait_stays_cancellable()
	{
		// The CLI's probes complete synchronously. If the index were built inline, the listing would
		// run inside the caller's ReadAsync call, before the caller could honour any deadline.
		var ranInline = false;
		using var release = new ManualResetEventSlim();
		var reader = new CitedDecisionsReader(
			_ =>
			{
				if (_insideCall)
				{
					ranInline = true;
					return Task.FromResult<IReadOnlyList<string>>([]);
				}

				release.Wait();
				return Task.FromResult<IReadOnlyList<string>>([]);
			},
			(_, _, _) => Task.FromResult<string?>(null),
			Base);
		using var cts = new CancellationTokenSource();

		_insideCall = true;
		Task<DecisionLibrary?> reading;
		try
		{
			reading = reader.ReadAsync([Id("pay-adr/D1")], cts.Token);
		}
		finally
		{
			_insideCall = false;
		}

		Assert.False(ranInline);
		cts.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
		release.Set();
	}

	[Fact]
	public async Task The_callers_cancellation_is_not_swallowed()
	{
		var repo = new Repo().Both("docs/pay.md", Doc("pay-adr", Decision(1, "a")));
		using var cts = new CancellationTokenSource();
		cts.Cancel();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(
			() => Reader(repo).ReadAsync([Id("pay-adr/D1")], cts.Token));
	}

	[Fact]
	public async Task A_file_the_pull_request_adds_with_an_existing_id_does_not_hide_the_doc_on_the_base()
	{
		// The pull request adds docs/a.md declaring pay-adr, which sorts before the real docs/pay.md.
		// docs/a.md is not on the base; docs/pay.md is, and holds the cited decision.
		var repo = new Repo().Both("docs/pay.md", Doc("pay-adr", Decision(1, "On the base")));
		repo.Checkout["docs/a.md"] = Doc("pay-adr", Decision(1, "Added by the change"));

		var resolved = await ResolveAsync(repo, "pay-adr/D1");

		var attached = Assert.Single(resolved.Attached);
		Assert.Contains("On the base", attached.Section.Text);
		Assert.Empty(resolved.Unattached);
	}

	/// <summary>A reader over a checkout map whose base reads go through <paramref name="atBase"/>.</summary>
	private static CitedDecisionsReader ReaderOver(
		Dictionary<string, string> checkout, Func<string, Task<string?>> atBase) =>
		new(
			_ => Task.FromResult<IReadOnlyList<string>>([.. checkout.Keys]),
			(path, revision, _) => revision is null
				? Task.FromResult(checkout.TryGetValue(path, out var t) ? t : null)
				: atBase(path),
			Base);

	[Fact]
	public async Task A_candidate_whose_base_read_fails_does_not_stop_the_next_one()
	{
		var pay = Doc("pay-adr", Decision(1, "On the base"));
		var checkout = new Dictionary<string, string> { ["docs/a.md"] = pay, ["docs/pay.md"] = pay };
		var reader = ReaderOver(checkout, path => path == "docs/a.md"
			? Task.FromException<string?>(new InvalidOperationException("GitHub API 502"))
			: Task.FromResult<string?>(pay));

		var library = await reader.ReadAsync([Id("pay-adr/D1")]);

		Assert.NotNull(library);
		var section = Assert.Single(Assert.Single(library.Documents).Decisions);
		Assert.Contains("On the base", section.Text);
	}

	[Fact]
	public async Task A_read_that_failed_is_asked_again_by_a_later_turn()
	{
		var pay = Doc("pay-adr", Decision(1, "On the base"));
		var checkout = new Dictionary<string, string> { ["docs/pay.md"] = pay };
		var calls = 0;
		var reader = ReaderOver(checkout, _ => ++calls == 1
			? Task.FromException<string?>(new InvalidOperationException("GitHub API 502"))
			: Task.FromResult<string?>(pay));

		Assert.Null(await reader.ReadAsync([Id("pay-adr/D1")]));
		var second = await reader.ReadAsync([Id("pay-adr/D1")]);

		Assert.NotNull(second);
		Assert.Single(second.Documents);
		Assert.Equal(2, calls);
	}

	[Fact]
	public async Task A_read_that_threw_before_returning_is_asked_again_by_a_later_turn()
	{
		var pay = Doc("pay-adr", Decision(1, "On the base"));
		var checkout = new Dictionary<string, string> { ["docs/pay.md"] = pay };
		var calls = 0;
		var reader = ReaderOver(checkout, _ => ++calls == 1
			? throw new InvalidOperationException("thrown before any task")
			: Task.FromResult<string?>(pay));

		Assert.Null(await reader.ReadAsync([Id("pay-adr/D1")]));
		var second = await reader.ReadAsync([Id("pay-adr/D1")]);

		Assert.NotNull(second);
		Assert.Single(second.Documents);
		Assert.Equal(2, calls);
	}

	[Fact]
	public async Task A_read_that_ended_cancelled_is_asked_again_by_a_later_turn()
	{
		var pay = Doc("pay-adr", Decision(1, "On the base"));
		var checkout = new Dictionary<string, string> { ["docs/pay.md"] = pay };
		var calls = 0;
		var reader = ReaderOver(checkout, _ => ++calls == 1
			? Task.FromCanceled<string?>(new CancellationToken(canceled: true))
			: Task.FromResult<string?>(pay));

		Assert.Null(await reader.ReadAsync([Id("pay-adr/D1")]));
		var second = await reader.ReadAsync([Id("pay-adr/D1")]);

		Assert.NotNull(second);
		Assert.Single(second.Documents);
		Assert.Equal(2, calls);
	}

	[Fact]
	public void A_capped_listing_keeps_docs_first_whatever_else_sorts_before_them()
	{
		var paths = Enumerable.Range(0, 20).Select(i => $"a/{i:00}.md").Append("docs/pay.md").ToList();

		var kept = CitedDecisionsReader.CapListing(paths, 5, out var dropped);

		Assert.Equal(["docs/pay.md", "a/00.md", "a/01.md", "a/02.md", "a/03.md"], kept);
		Assert.Equal(16, dropped);
	}

	[Fact]
	public void A_capped_listing_does_not_depend_on_listing_order() =>
		Gen.String[Gen.Char['a', 'e'], 1, 3].Select(s => s + ".md").List[0, 30].Select(Gen.Int[0, 10])
			.Sample((paths, max) =>
			{
				var reversed = Enumerable.Reverse(paths).ToList();
				return CitedDecisionsReader.CapListing(paths, max, out var d1)
					.SequenceEqual(CitedDecisionsReader.CapListing(reversed, max, out var d2)) && d1 == d2;
			});

	[Fact]
	public async Task Two_files_declaring_one_id_resolve_to_the_first_path_in_ordinal_order()
	{
		var repo = new Repo()
			.Both("docs/b.md", Doc("pay-adr", Decision(1, "from b")))
			.Both("docs/a.md", Doc("pay-adr", Decision(1, "from a")));
		repo.ListingOrder = ["docs/b.md", "docs/a.md"];

		var library = await Reader(repo).ReadAsync([Id("pay-adr/D1")]);

		Assert.Equal("docs/a.md", Assert.Single(library!.Documents).Path);
	}

	/// <summary>
	/// Whatever order the filesystem lists the files in, the reader hands the core the same library,
	/// and so the block renders the same bytes. Every persona in a run shares that message, and the
	/// provider's prefix cache only fires on an identical one.
	/// </summary>
	[Fact]
	public void The_block_does_not_depend_on_listing_order()
	{
		var files = new (string Path, string Text)[]
		{
			("docs/pay.md", Doc("pay-adr", Decision(1, "P1", supersededBy: "retry-adr/D2"), Decision(2, "P2"))),
			("docs/retry.md", Doc("retry-adr", Decision(2, "R2"))),
			("docs/auth.md", Doc("auth-adr", Decision(1, "A1"))),
			("docs/dup.md", Doc("auth-adr", Decision(1, "duplicate A1"))),
			("README.md", "# no frontmatter\n"),
		};
		var cited = new[] { Id("pay-adr/D1"), Id("pay-adr/D2"), Id("auth-adr/D1"), Id("gone-adr/D4") };

		string Render(IEnumerable<string> order)
		{
			var repo = new Repo { ListingOrder = [.. order] };
			foreach (var (path, text) in files)
			{
				repo.Both(path, text);
			}

			var library = Reader(repo).ReadAsync(cited).GetAwaiter().GetResult()!;
			return CitedDecisions.Resolve(cited, library).PromptBlock();
		}

		var expected = Render(files.Select(f => f.Path));
		Assert.Contains("R2", expected);
		Assert.DoesNotContain("duplicate", expected);

		Gen.Shuffle(files.Select(f => f.Path).ToArray()).Sample(order => Render(order) == expected);
	}
}
