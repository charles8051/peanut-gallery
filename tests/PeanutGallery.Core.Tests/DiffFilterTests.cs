using System.Linq;
using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

public class DiffFilterTests
{
	private const string MixedDiff =
		"diff --git a/src/Real.cs b/src/Real.cs\n--- a/src/Real.cs\n+++ b/src/Real.cs\n@@ -1 +1 @@\n-a\n+b\n" +
		"diff --git a/package-lock.json b/package-lock.json\n@@ -1 +1 @@\n-x\n+y\n" +
		"diff --git a/Foo/obj/T.g.cs b/Foo/obj/T.g.cs\n@@ -0,0 +1 @@\n+gen\n" +
		"diff --git a/logo.png b/logo.png\nBinary files a/logo.png and b/logo.png differ\n" +
		"diff --git a/Old.cs b/New.cs\nsimilarity index 100%\nrename from Old.cs\nrename to New.cs\n";

	[Fact]
	public void Parse_flags_binary_and_rename_only_files()
	{
		var byPath = Diff.Parse(MixedDiff).Files.ToDictionary(f => f.Path);

		Assert.True(byPath["logo.png"].IsBinary);
		Assert.True(byPath["New.cs"].IsRenameOnly);
		Assert.False(byPath["src/Real.cs"].IsBinary);
		Assert.False(byPath["src/Real.cs"].IsRenameOnly);
		Assert.Contains("src/Real.cs", byPath["src/Real.cs"].Segment); // segment captured
	}

	[Fact]
	public void Drops_low_signal_files_and_keeps_substantive_ones()
	{
		var result = DiffFilter.Apply(Diff.Parse(MixedDiff), DiffFilterPolicy.Default);

		var keptFile = Assert.Single(result.Diff.Files);
		Assert.Equal("src/Real.cs", keptFile.Path);

		var reasons = result.Omitted.ToDictionary(o => o.Path, o => o.Reason);
		Assert.Equal("ignored", reasons["package-lock.json"]);
		Assert.Equal("ignored", reasons["Foo/obj/T.g.cs"]);
		Assert.Equal("binary", reasons["logo.png"]);
		Assert.Equal("rename-only", reasons["New.cs"]);

		// Rebuilt raw carries only the kept file.
		Assert.Contains("src/Real.cs", result.Diff.Raw);
		Assert.DoesNotContain("package-lock.json", result.Diff.Raw);
		Assert.DoesNotContain("logo.png", result.Diff.Raw);
	}

	[Fact]
	public void Size_cap_omits_the_largest_first_and_keeps_the_rest()
	{
		var raw =
			"diff --git a/small.cs b/small.cs\n@@ -0,0 +1 @@\n+x\n" +
			"diff --git a/big.cs b/big.cs\n@@ -0,0 +1 @@\n+" + new string('y', 400) + "\n";

		var result = DiffFilter.Apply(Diff.Parse(raw), new DiffFilterPolicy([], MaxBytes: 100));

		var kept = Assert.Single(result.Diff.Files);
		Assert.Equal("small.cs", kept.Path);
		var dropped = Assert.Single(result.Omitted);
		Assert.Equal("big.cs", dropped.Path);
		Assert.Equal("size budget", dropped.Reason);
	}

	[Fact]
	public void Trim_separates_filter_drops_from_budget_cuts_and_counts_the_bytes()
	{
		var big = "diff --git a/big.cs b/big.cs\n@@ -0,0 +1 @@\n+" + new string('y', 400) + "\n";
		var small = "diff --git a/small.cs b/small.cs\n@@ -0,0 +1 @@\n+x\n";
		var raw = small + big + "diff --git a/logo.png b/logo.png\nBinary files a/logo.png and b/logo.png differ\n";

		var trim = DiffTrim.Of(Diff.Parse(raw), new DiffFilterPolicy([], MaxBytes: 100));

		Assert.Equal(1, trim.Dropped);                                  // the binary, not the cut file
		Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(big.TrimEnd('\n')), trim.CutBytes);
		Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(small.TrimEnd('\n')), trim.SentBytes);
		Assert.True(trim.HitBudget);
	}

	[Fact]
	public void Trim_counts_only_the_cut_segment_when_two_files_share_a_parsed_path()
	{
		// Two segments naming the same path, so matching cuts by path would count the kept file as
		// cut too. The parser no longer truncates paths (#97); a diff can still name one twice.
		var small = "diff --git a/Notes.md b/Notes.md\n@@ -0,0 +1 @@\n+x\n";
		var big = "diff --git a/Notes.md b/Notes.md\n@@ -0,0 +1 @@\n+" + new string('y', 400) + "\n";
		var diff = Diff.Parse(big + small); // big first: the last segment keeps its trailing newline
		Assert.Equal(diff.Files[0].Path, diff.Files[1].Path);

		var trim = DiffTrim.Of(diff, new DiffFilterPolicy([], MaxBytes: 100));

		Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(big.TrimEnd('\n')), trim.CutBytes);
	}

	[Fact]
	public void An_unresolved_or_sentinel_diff_measures_as_unknown_not_as_zero()
	{
		Assert.Null(DiffTrim.Measure(null, DiffFilterPolicy.Default));
		Assert.Null(DiffTrim.Measure(Diff.Empty, DiffFilterPolicy.Default)); // no base ref
		Assert.NotNull(DiffTrim.Measure(
			Diff.Parse("diff --git a/a.cs b/a.cs\n@@ -1 +1 @@\n-1\n+2\n"), DiffFilterPolicy.Default));
	}

	[Fact]
	public void Trim_of_a_diff_under_budget_cuts_nothing()
	{
		var trim = DiffTrim.Of(Diff.Parse("diff --git a/a.cs b/a.cs\n@@ -1 +1 @@\n-1\n+2\n"), DiffFilterPolicy.Default);
		Assert.Equal(0, trim.CutBytes);
		Assert.False(trim.HitBudget);
		Assert.True(trim.SentBytes > 0);
	}

	[Fact]
	public void Under_budget_with_no_low_signal_files_keeps_everything()
	{
		var raw = "diff --git a/a.cs b/a.cs\n@@ -1 +1 @@\n-1\n+2\n";
		var result = DiffFilter.Apply(Diff.Parse(raw), DiffFilterPolicy.Default);

		Assert.Single(result.Diff.Files);
		Assert.Empty(result.Omitted);
	}

	[Theory]
	[InlineData("*.lock", "Cargo.lock", true)]
	[InlineData("*.lock", "src/deps.lock", true)]   // no slash in pattern -> basename match
	[InlineData("**/obj/**", "A/obj/x.cs", true)]
	[InlineData("**/obj/**", "src/A.cs", false)]
	[InlineData("*.min.js", "app.js", false)]
	public void Glob_matches_gitignore_style(string pattern, string path, bool expected)
	{
		Assert.Equal(expected, Glob.IsMatch(pattern, path));
	}

	[Fact]
	public void A_shrink_retry_sends_a_subset_of_the_first_requests_files()
	{
		// 500 files of 120 bytes under a 48960-byte budget: the first request keeps 408 of them, but
		// the newlines joining them put its raw diff over the ladder's 48 KiB cap, so that cap is
		// tried - and, uncapped, would keep 409.
		var segments = Enumerable.Range(0, 500).Select(i =>
		{
			var head = $"diff --git a/f{i:000}.cs b/f{i:000}.cs\n@@ -0,0 +1 @@\n+";
			return head + new string('x', 120 - head.Length);
		});
		var diff = Diff.Parse(string.Join("\n", segments));
		Assert.All(diff.Files, f => Assert.Equal(120, System.Text.Encoding.UTF8.GetByteCount(f.Segment)));
		var policy = new DiffFilterPolicy([], 48960);

		var first = DiffFilter.Apply(diff, policy);
		var shapes = PromptReduction.Ladder(false, first.Diff.Raw.Length);
		Assert.Contains(shapes, s => s.DiffMaxBytes == 48 * 1024);

		var firstFiles = first.Diff.Files.Select(f => f.Path).ToHashSet();
		foreach (var cap in shapes.Select(s => s.DiffMaxBytes).OfType<int>())
		{
			var retry = DiffFilter.Apply(diff, policy.CappedAt(cap));
			Assert.Subset(firstFiles, retry.Diff.Files.Select(f => f.Path).ToHashSet());
		}
	}

	[Theory]
	[InlineData(200_000, 48 * 1024, 48 * 1024)]
	[InlineData(48 * 1024, 48 * 1024, 48 * 1024)]
	[InlineData(48960, 48 * 1024, 48960)]
	[InlineData(null, 24 * 1024, 24 * 1024)]
	public void A_cap_lowers_the_budget_and_never_raises_it(int? maxBytes, int cap, int expected) =>
		Assert.Equal(expected, new DiffFilterPolicy([], maxBytes).CappedAt(cap).ByteBudget());
}
