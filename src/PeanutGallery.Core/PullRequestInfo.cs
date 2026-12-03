using System.Collections.Generic;
using System.Text.Json;

namespace PeanutGallery.Core;

/// <summary>
/// The pull request fields review-pr needs: refs, head repo (fork check), and opt-out signals.
///
/// <para><paramref name="BaseRef"/> is the branch the pull request merges into, and moves as that
/// branch takes commits. <paramref name="BaseSha"/> is the base commit GitHub reported with the
/// same response, so everything read at it during one run comes from one tree.</para>
/// </summary>
public sealed record PullRequestInfo(
	string HeadSha, string BaseRef, string BaseSha, string HeadRepo,
	IReadOnlyList<string> Labels, string Title, string Body, bool IsDraft)
{
	/// <summary>Reads a <c>GET /repos/{owner}/{repo}/pulls/{n}</c> response. Pure.</summary>
	public static PullRequestInfo Parse(string json)
	{
		using var doc = JsonDocument.Parse(json);
		var root = doc.RootElement;
		var headEl = root.GetProperty("head");
		var baseEl = root.GetProperty("base");
		var head = headEl.GetProperty("sha").GetString() ?? string.Empty;
		var baseRef = baseEl.GetProperty("ref").GetString() ?? string.Empty;
		var baseSha = Text(baseEl, "sha");
		var headRepo = headEl.TryGetProperty("repo", out var hr) && hr.ValueKind == JsonValueKind.Object
			? Text(hr, "full_name")
			: string.Empty;
		var isDraft = root.TryGetProperty("draft", out var dr) && dr.ValueKind == JsonValueKind.True;

		var labels = new List<string>();
		if (root.TryGetProperty("labels", out var ls) && ls.ValueKind == JsonValueKind.Array)
		{
			foreach (var le in ls.EnumerateArray())
			{
				if (le.TryGetProperty("name", out var ln) && ln.ValueKind == JsonValueKind.String)
				{
					labels.Add(ln.GetString() ?? string.Empty);
				}
			}
		}

		return new PullRequestInfo(
			head, baseRef, baseSha, headRepo, labels, Text(root, "title"), Text(root, "body"), isDraft);

		static string Text(JsonElement e, string name) =>
			e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
	}
}
