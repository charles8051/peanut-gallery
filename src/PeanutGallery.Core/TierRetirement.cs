using System;
using System.Collections.Generic;
using System.Text.Json;

namespace PeanutGallery.Core;

/// <summary>
/// The first release of retiring <see cref="ReviewTier.Agent"/>: a persona that still says
/// <c>"tier": "agent"</c> decodes to <see cref="ReviewTier.Diff"/>, and the shells say so by name.
/// A silent change of meaning would leave an operator looking at a cheaper review with no reason
/// given, so every decoder reads any <c>tier</c> as <see cref="ReviewTier.Diff"/> and every shell that loads a
/// config reports the personas <see cref="AgentTierPersonaIds"/> finds.
///
/// <para>The scan reads the raw JSON because the decoded value can no longer tell an authored
/// <c>"agent"</c> from <c>"diff"</c>. Pure: text in, ids out; the shell decides where the notice goes.</para>
/// </summary>
public static class TierRetirement
{
	/// <summary>The retired tier's name as config spells it.</summary>
	public const string AgentName = "agent";

	/// <summary>The tier's ordinal as a number-valued <c>tier</c> spells it (the enum converter accepts both).</summary>
	public const int AgentOrdinal = 1;

	/// <summary>
	/// True when a <c>tier</c> string names the retired agent tier: its name in any case, or its
	/// ordinal quoted (<c>"1"</c>), which the enum converter also accepted. Padding is ignored.
	/// </summary>
	public static bool IsAgent(string? value) =>
		value?.Trim() is { } v
			&& (string.Equals(v, AgentName, StringComparison.OrdinalIgnoreCase) || OrdinalOf(v) == AgentOrdinal);

	/// <summary>
	/// The tier ordinal a numeric string spells, or null. Accepts what the enum converter this
	/// replaced accepted for a number: an optional sign, leading zeros, surrounding white space.
	/// </summary>
	public static int? OrdinalOf(string? value) =>
		int.TryParse(
			value,
			System.Globalization.NumberStyles.AllowLeadingSign
				| System.Globalization.NumberStyles.AllowLeadingWhite
				| System.Globalization.NumberStyles.AllowTrailingWhite,
			System.Globalization.CultureInfo.InvariantCulture,
			out var n)
			? n
			: null;

	/// <summary>
	/// Ids of the personas in a config document whose <c>tier</c> is the retired agent tier, in
	/// document order, each once. Property names match case-insensitively, as the config codec reads
	/// them. Total: text that is not a JSON object, or has no persona list, yields none.
	/// </summary>
	public static IReadOnlyList<string> AgentTierPersonaIds(string configJson)
	{
		var ids = new List<string>();
		JsonDocument doc;
		try
		{
			doc = JsonDocument.Parse(configJson);
		}
		catch (JsonException)
		{
			return ids;
		}

		using (doc)
		{
			if (doc.RootElement.ValueKind != JsonValueKind.Object
				|| Property(doc.RootElement, "personas") is not { ValueKind: JsonValueKind.Array } personas)
			{
				return ids;
			}

			var seen = new HashSet<string>(StringComparer.Ordinal);
			foreach (var persona in personas.EnumerateArray())
			{
				if (AgentTierId(persona) is { } value && seen.Add(value))
				{
					ids.Add(value);
				}
			}
		}

		return ids;
	}

	/// <summary>
	/// The id of a single persona document (one persona object, as a persona-library file holds it)
	/// when its <c>tier</c> is the retired agent tier; null otherwise. Total, like
	/// <see cref="AgentTierPersonaIds"/>: text that is not a persona object with a string id yields null.
	/// </summary>
	public static string? AgentTierPersonaId(string personaJson)
	{
		JsonDocument doc;
		try
		{
			doc = JsonDocument.Parse(personaJson);
		}
		catch (JsonException)
		{
			return null;
		}

		using (doc)
		{
			return AgentTierId(doc.RootElement);
		}
	}

	/// <summary>The validation warning for one persona that set the retired tier.</summary>
	public static ConfigProblem Warning(string personaId) => new(
		$"persona:{personaId}",
		"\"tier\": \"agent\" is retired and this persona reviews at the diff tier; "
			+ "set \"tier\": \"diff\" (a later release rejects \"agent\")",
		ConfigSeverity.Warning);

	/// <summary>
	/// A one-line notice naming the personas that set the retired tier, for a shell to print where
	/// it logs its other config decisions (the pattern of <see cref="Persona.UnsetTemperatureNotice"/>);
	/// null when none did.
	/// </summary>
	public static string? Notice(IReadOnlyList<string> agentTierPersonaIds) =>
		agentTierPersonaIds.Count == 0
			? null
			: $"tier \"agent\" is retired; persona(s) {string.Join(", ", agentTierPersonaIds)} "
				+ "review at the diff tier (set \"tier\": \"diff\"; a later release rejects \"agent\")";

	private static string? AgentTierId(JsonElement persona) =>
		persona.ValueKind == JsonValueKind.Object
			&& Property(persona, "id") is { ValueKind: JsonValueKind.String } id
			&& Property(persona, "tier") is { } tier
			&& NamesAgent(tier)
				? id.GetString()
				: null;

	private static bool NamesAgent(JsonElement tier) => tier.ValueKind switch
	{
		JsonValueKind.String => IsAgent(tier.GetString()),
		JsonValueKind.Number => tier.TryGetInt32(out var n) && n == AgentOrdinal,
		_ => false,
	};

	private static JsonElement? Property(JsonElement obj, string name)
	{
		// The last match, as System.Text.Json keeps the last of duplicate keys.
		JsonElement? found = null;
		foreach (var p in obj.EnumerateObject())
		{
			if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
			{
				found = p.Value;
			}
		}

		return found;
	}
}
