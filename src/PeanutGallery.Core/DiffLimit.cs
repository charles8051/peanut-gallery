using System;
using System.Text.Json;

namespace PeanutGallery.Core;

/// <summary>
/// Pure: GitHub's refusal to serve a diff that is too large, and what the run says on the PR when it
/// happens (issue #46).
///
/// <para>The diff media type is capped at 300 changed files. Past that GitHub answers 406 with an
/// error coded <c>too_large</c>, and no retry or fallback onto another diff endpoint gets past it, so
/// the run has nothing a reviewer could read. Saying so on the PR is the only useful outcome left.</para>
/// </summary>
public static class DiffLimit
{
	/// <summary>The upsert marker for the notice, so a re-run refreshes it instead of stacking copies.</summary>
	public const string Marker = "<!-- peanut-gallery:diff-too-large -->";

	/// <summary>
	/// True only for a 406 whose body carries an error coded <c>too_large</c>. Other 406s (a bad
	/// Accept header, say) are real faults and must still fail the run, so the status alone is not
	/// enough. Total: a body that is not the JSON GitHub documents is simply not this case.
	/// </summary>
	public static bool IsTooLarge(int statusCode, string? body)
	{
		if (statusCode != 406 || string.IsNullOrWhiteSpace(body))
		{
			return false;
		}

		try
		{
			using var doc = JsonDocument.Parse(body);
			if (doc.RootElement.ValueKind != JsonValueKind.Object
				|| !doc.RootElement.TryGetProperty("errors", out var errors)
				|| errors.ValueKind != JsonValueKind.Array)
			{
				return false;
			}

			foreach (var e in errors.EnumerateArray())
			{
				if (e.ValueKind == JsonValueKind.Object
					&& e.TryGetProperty("code", out var code)
					&& code.ValueKind == JsonValueKind.String
					&& string.Equals(code.GetString(), "too_large", StringComparison.Ordinal))
				{
					return true;
				}
			}

			return false;
		}
		catch (JsonException)
		{
			return false;
		}
	}

	/// <summary>The PR comment for a run that stopped because the diff was too large to fetch.</summary>
	public static string Notice(string headSha) =>
		$"{Marker}\n"
		+ $"**Peanut Gallery did not review this PR** at `{Sha.Short(headSha)}`. "
		+ "It changes more than 300 files, and GitHub will not serve a diff past that limit, "
		+ "so the panel had nothing to read.";
}
