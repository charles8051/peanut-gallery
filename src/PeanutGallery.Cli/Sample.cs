using PeanutGallery.Core;

namespace PeanutGallery.Cli;

/// <summary>
/// What `peanut-gallery init` needs beyond the config itself, which is
/// <see cref="PeanutGallery.Engine.DefaultPanel"/>: the same panel a repo gets with no config.
///
/// <para>It used to scaffold its own three-persona config with no <c>panel</c>, <c>comment</c> or
/// <c>conversation</c> keys. Those fall back to a fixed panel and one comment per persona, so
/// committing the scaffold to customise it lost the auto panel, split the review into three
/// comments, and turned the <c>commit-status</c> gate into an error asking for
/// <c>"comment": "panel"</c>. Writing the default means committing the scaffold unchanged
/// reviews exactly as having no config did.</para>
/// </summary>
internal static class Sample
{
	/// <summary>
	/// A config repo name derived from a directory: its leaf name, with anything that is not a
	/// letter, digit, dash, underscore, or dot folded to a dash. The name is not cosmetic - it is
	/// what every later command passes as <c>--repo</c> - so it has to survive a shell word
	/// without quoting. Falls back to <c>repo</c> for a directory with no usable leaf (a drive
	/// root, say), because an empty name would fail validation as an unknown repo target.
	/// </summary>
	public static string RepoNameFor(string directory)
	{
		var leaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)));
		var folded = new string(leaf
			.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-')
			.ToArray())
			.Trim('-', '.');
		return folded.Length == 0 ? "repo" : folded;
	}
}
