using System.Linq;
using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

/// <summary>
/// Where a file's path comes from (#97). Git leaves spaces in the "diff --git" header unquoted, so
/// splitting that header on spaces truncated "src/My File.cs" to "File.cs" and let two different
/// files share a path. The marker and rename lines carry the whole path, quoted when it holds
/// unusual characters.
/// </summary>
public class DiffPathTests
{
	private static string Modified(string path) =>
		$"diff --git a/{path} b/{path}\n"
		+ "index 1111111..2222222 100644\n"
		+ $"--- a/{path}\t\n"
		+ $"+++ b/{path}\t\n"
		+ "@@ -1 +1 @@\n"
		+ "-old\n"
		+ "+new\n";

	[Fact]
	public void A_path_with_a_space_is_kept_whole()
	{
		var file = Assert.Single(Diff.Parse(Modified("src/My File.cs")).Files);

		Assert.Equal("src/My File.cs", file.Path);
		Assert.Equal(1, file.AddedLines);
		Assert.Equal(1, file.RemovedLines);
	}

	[Fact]
	public void Two_files_sharing_a_last_word_keep_distinct_paths()
	{
		var diff = Diff.Parse(Modified("src/My File.cs") + Modified("docs/Base File.cs"));

		Assert.Equal(["src/My File.cs", "docs/Base File.cs"], diff.Files.Select(f => f.Path));
	}

	[Fact]
	public void A_binary_file_with_a_space_and_no_markers_splits_the_header_exactly()
	{
		const string raw =
			"diff --git a/assets/Big Logo.png b/assets/Big Logo.png\n"
			+ "index 1111111..2222222 100644\n"
			+ "Binary files a/assets/Big Logo.png and b/assets/Big Logo.png differ\n";

		var file = Assert.Single(Diff.Parse(raw).Files);

		Assert.Equal("assets/Big Logo.png", file.Path);
		Assert.True(file.IsBinary);
	}

	[Fact]
	public void A_pure_rename_with_spaces_takes_the_rename_to_path()
	{
		const string raw =
			"diff --git a/old name.cs b/new name.cs\n"
			+ "similarity index 100%\n"
			+ "rename from old name.cs\n"
			+ "rename to new name.cs\n";

		var file = Assert.Single(Diff.Parse(raw).Files);

		Assert.Equal("new name.cs", file.Path);
		Assert.True(file.IsRenameOnly);
	}

	[Fact]
	public void A_quoted_rename_source_is_decoded()
	{
		const string raw =
			"diff --git \"a/old \\\"q\\\".cs\" \"b/new \\\"q\\\".cs\"\n"
			+ "similarity index 100%\n"
			+ "rename from \"old \\\"q\\\".cs\"\n"
			+ "rename to \"new \\\"q\\\".cs\"\n";

		var file = Assert.Single(Diff.Parse(raw).Files);

		Assert.Equal("new \"q\".cs", file.Path);
		Assert.Equal("old \"q\".cs", file.RenamedFrom());
	}

	[Fact]
	public void A_pure_copy_with_spaces_takes_the_copy_to_path()
	{
		const string raw =
			"diff --git a/old name.cs b/new name.cs\n"
			+ "similarity index 100%\n"
			+ "copy from old name.cs\n"
			+ "copy to new name.cs\n";

		var file = Assert.Single(Diff.Parse(raw).Files);

		Assert.Equal("new name.cs", file.Path);
	}

	[Fact]
	public void A_quoted_path_is_decoded_including_octal_utf8_and_escaped_quotes()
	{
		const string raw =
			"diff --git \"a/t\\303\\251st \\\"q\\\".cs\" \"b/t\\303\\251st \\\"q\\\".cs\"\n"
			+ "--- \"a/t\\303\\251st \\\"q\\\".cs\"\t\n"
			+ "+++ \"b/t\\303\\251st \\\"q\\\".cs\"\t\n"
			+ "@@ -1 +1 @@\n"
			+ "-a\n"
			+ "+b\n";

		var file = Assert.Single(Diff.Parse(raw).Files);

		// The trailing tab is git's: it follows a marker whose path holds a space, quoted or not.
		Assert.Equal("tést \"q\".cs", file.Path);
	}

	[Fact]
	public void A_quoted_path_keeps_a_literal_emoji_whole()
	{
		// With core.quotePath off, git leaves non-ASCII literal and still quotes the path for its
		// escaped quotes. The emoji is a surrogate pair and must not be split while decoding.
		const string raw =
			"diff --git \"a/docs/\U0001F600\\\"q\\\".cs\" \"b/docs/\U0001F600\\\"q\\\".cs\"\n"
			+ "--- \"a/docs/\U0001F600\\\"q\\\".cs\"\n"
			+ "+++ \"b/docs/\U0001F600\\\"q\\\".cs\"\n"
			+ "@@ -1 +1 @@\n"
			+ "-a\n"
			+ "+b\n";

		var file = Assert.Single(Diff.Parse(raw).Files);

		Assert.Equal("docs/\U0001F600\"q\".cs", file.Path);
	}

	[Fact]
	public void A_deleted_file_takes_its_path_from_the_old_side()
	{
		const string raw =
			"diff --git a/gone file.txt b/gone file.txt\n"
			+ "deleted file mode 100644\n"
			+ "--- a/gone file.txt\t\n"
			+ "+++ /dev/null\n"
			+ "@@ -1 +0,0 @@\n"
			+ "-bye\n";

		var file = Assert.Single(Diff.Parse(raw).Files);

		Assert.Equal("gone file.txt", file.Path);
		Assert.Equal(1, file.RemovedLines);
	}

	[Fact]
	public void A_removed_line_that_starts_with_dashes_is_content_not_a_marker()
	{
		// Removing the line "-- x" writes "--- x" inside the hunk. It is a removal, and it must not
		// replace the file's path.
		const string raw =
			"diff --git a/notes.md b/notes.md\n"
			+ "--- a/notes.md\n"
			+ "+++ b/notes.md\n"
			+ "@@ -1,2 +1 @@\n"
			+ "--- x\n"
			+ " kept\n";

		var file = Assert.Single(Diff.Parse(raw).Files);

		Assert.Equal("notes.md", file.Path);
		Assert.Equal(1, file.RemovedLines);
	}
}
