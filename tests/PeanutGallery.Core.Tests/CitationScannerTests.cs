using System.Linq;
using CsCheck;
using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

public class CitationScannerTests
{
	private static string[] Ids(string text) => [.. CitationScanner.ScanText(text).Select(i => i.ToString())];

	[Theory]
	[InlineData("x = 1; // [[pay-adr/D3]]")]
	[InlineData("/* [[pay-adr/D3]] */")]
	[InlineData("x = 1 # [[pay-adr/D3]]")]
	[InlineData("select 1 -- [[pay-adr/D3]]")]
	[InlineData("<!-- [[pay-adr/D3]] -->")]
	[InlineData("   * [[pay-adr/D3]]")]
	[InlineData("// see [[ pay-adr/D3 ]] for why")]
	public void A_decision_reference_after_a_comment_marker_is_a_citation(string line) =>
		Assert.Equal(["pay-adr/D3"], Ids(line));

	[Theory]
	[InlineData("var s = \"[[pay-adr/D3]]\";")] // no marker at all
	[InlineData("var s = \"// [[pay-adr/D3]]\";")] // the marker is quoted
	[InlineData("var s = '// [[pay-adr/D3]]';")]
	[InlineData("var s = `// [[pay-adr/D3]]`;")]
	[InlineData("var s = \"never closes // [[pay-adr/D3]]")] // an open quote hides the rest
	[InlineData("// [[pay-adr]]")] // a document reference, not a decision
	[InlineData("// [[Pay-Adr/D3]]")] // not kebab-case
	[InlineData("// [[pay-adr/D03]]")] // leading zero
	[InlineData("// [[pay-adr/D1234567]]")] // out of range
	[InlineData("// [[pay-adr/D3]")]
	public void Anything_else_is_not_a_citation(string line) => Assert.Empty(Ids(line));

	[Fact]
	public void A_quoted_url_does_not_start_the_comment_but_a_later_marker_does()
	{
		Assert.Equal(["a/D1"], Ids("var u = \"https://x\"; // [[a/D1]]"));
		Assert.Equal(["a/D1"], Ids("var s = \"a \\\" b\"; // [[a/D1]]"));
	}

	[Fact]
	public void The_innermost_bracket_pair_is_the_reference()
	{
		Assert.Equal(["a/D1"], Ids("// [[[a/D1]]"));
		Assert.Equal(["a/D1", "b/D2"], Ids("// [[a/D1]] and [[b/D2]]"));
	}

	[Fact]
	public void A_file_with_a_nul_byte_is_binary_and_cites_nothing() =>
		Assert.Empty(Ids("// [[a/D1]]\0"));

	private static Diff DiffOf(params (string Path, string Body)[] files) =>
		Diff.Parse(string.Concat(files.Select(f =>
			$"diff --git a/{f.Path} b/{f.Path}\n--- a/{f.Path}\n+++ b/{f.Path}\n@@ -1,2 +1,2 @@\n{f.Body}")));

	[Fact]
	public void Added_removed_and_context_lines_of_the_diff_are_all_read()
	{
		var diff = DiffOf(("Pay.cs", "-// [[pay-adr/D1]]\n+// [[pay-adr/D2]]\n // [[pay-adr/D3]]\n"));

		Assert.Equal(["pay-adr/D1", "pay-adr/D2", "pay-adr/D3"],
			CitationScanner.Scan(diff).Select(i => i.ToString()));
	}

	[Fact]
	public void Markdown_files_are_docs_and_are_not_scanned()
	{
		var diff = DiffOf(("docs/adr.md", "+<!-- [[pay-adr/D1]] -->\n"), ("README.MD", "+# [[pay-adr/D2]]\n"));
		var context = new ContextSelection([new FileContext("notes.md", "// [[pay-adr/D3]]")], []);

		Assert.Empty(CitationScanner.Scan(diff, context));
	}

	[Fact]
	public void Git_header_lines_are_not_content()
	{
		// A file named like a comment is not a comment in the file.
		var diff = Diff.Parse("diff --git a/x#[[a/D1]].cs b/x#[[a/D1]].cs\n--- a/x#[[a/D1]].cs\n+++ b/x#[[a/D1]].cs\n@@ -1 +1 @@\n+code\n");

		Assert.Empty(CitationScanner.Scan(diff));
	}

	[Fact]
	public void Kept_context_windows_are_scanned_and_omitted_files_are_not()
	{
		var context = new ContextSelection([new FileContext("Pay.cs", "class P {\n  // [[pay-adr/D4]]\n}")], ["Big.cs"]);

		Assert.Equal(["pay-adr/D4"], CitationScanner.Scan(Diff.Empty, context).Select(i => i.ToString()));
	}

	[Fact]
	public void The_result_is_ordered_by_doc_then_number_and_distinct()
	{
		var diff = DiffOf(("A.cs", "+// [[b/D10]] [[b/D2]] [[a/D7]] [[b/D2]]\n"));

		Assert.Equal(["a/D7", "b/D2", "b/D10"], CitationScanner.Scan(diff).Select(i => i.ToString()));
	}

	/// <summary>A file of <paramref name="lines"/> lines, a citation on <paramref name="citedLine"/>,
	/// and a diff whose only hunk is the one line <paramref name="hunkLine"/>.</summary>
	private static (Diff Diff, FileContext File) CitedAt(int lines, int citedLine, int hunkLine)
	{
		var text = string.Concat(Enumerable.Range(1, lines).Select(i =>
			i == citedLine ? "// [[far-adr/D1]]\n" : $"var x{i} = {i};\n"));
		var diff = Diff.Parse(
			$"diff --git a/F.cs b/F.cs\n--- a/F.cs\n+++ b/F.cs\n@@ -{hunkLine},1 +{hunkLine},1 @@\n-old\n+var x{hunkLine} = {hunkLine};\n");
		return (diff, new FileContext("F.cs", text));
	}

	[Fact]
	public void A_citation_in_a_file_sent_whole_counts_only_within_the_window_padding_of_a_hunk()
	{
		var pad = ContextBudget.WindowPadLines;
		var (diff, file) = CitedAt(400, 300, 10);
		var whole = ContextBudget.Fit([file], ContextBudget.DefaultBudgetBytes, diff);
		Assert.Equal(file.Text, Assert.Single(whole.Kept).Text); // sent whole, unwindowed

		Assert.Empty(CitationScanner.Scan(diff, whole));

		var (nearDiff, near) = CitedAt(400, 10 + pad, 10);
		Assert.Equal(["far-adr/D1"], CitationScanner.Scan(
			nearDiff, ContextBudget.Fit([near], ContextBudget.DefaultBudgetBytes, nearDiff)).Select(i => i.ToString()));
	}

	[Fact]
	public void An_excerpt_is_scanned_as_it_was_sent()
	{
		var (diff, file) = CitedAt(400, 12, 10);
		var sel = ContextBudget.Fit([file], 2000, diff);
		Assert.True(Assert.Single(sel.Kept).IsExcerpt);

		Assert.Equal(["far-adr/D1"], CitationScanner.Scan(diff, sel).Select(i => i.ToString()));
	}

	[Fact]
	public void A_context_citation_is_found_exactly_when_it_is_within_the_padding_of_the_hunk() =>
		Gen.Int[1, 200].SelectMany(n => Gen.Select(Gen.Int[1, n], Gen.Int[1, n], (c, h) => (n, c, h)))
			.Sample(t =>
			{
				var (diff, file) = CitedAt(t.n, t.c, t.h);
				var found = CitationScanner.Scan(diff, new ContextSelection([file], [])).Count == 1;
				return found == (System.Math.Abs(t.c - t.h) <= ContextBudget.WindowPadLines);
			});

	// ---- properties ----

	private static readonly Gen<string> DocId =
		Gen.Char["abcxyz019"].Array[1, 5].Select(c => new string(c)).Array[1, 3].Select(p => string.Join('-', p));

	private static readonly Gen<DecisionId> Id = Gen.Select(DocId, Gen.Int[0, 999999], (d, n) => new DecisionId(d, n));

	[Fact]
	public void Any_decision_id_round_trips_through_its_text() =>
		Id.Sample(id => DecisionId.TryParse(id.ToString()) == id);

	[Fact]
	public void A_citation_after_a_comment_marker_is_found_whatever_code_precedes_it()
	{
		// Code with no quote and no marker in it cannot hide or start a comment.
		var code = Gen.Char["abc =;(){}0123 "].Array[0, 20].Select(c => new string(c));
		var marker = Gen.OneOfConst("//", "/*", "#", "--", "<!--");
		Gen.Select(code, marker, Id).Sample((c, m, id) =>
			CitationScanner.ScanText($"{c}{m} [[{id}]]").SequenceEqual([id]));
	}

	[Fact]
	public void Scan_is_sorted_and_distinct_for_any_set_of_cited_lines()
	{
		Id.Array[0, 12].Sample(ids =>
		{
			var body = string.Concat(ids.Select(i => $"+// [[{i}]]\n"));
			var found = CitationScanner.Scan(DiffOf(("A.cs", body)));
			return found.SequenceEqual(ids.Distinct().Order());
		});
	}
}
