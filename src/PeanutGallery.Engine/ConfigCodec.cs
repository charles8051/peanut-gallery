using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using PeanutGallery.Core;

namespace PeanutGallery.Engine;

/// <summary>Raised when config JSON can't be parsed into a <see cref="PeanutConfig"/>.</summary>
public sealed class ConfigFormatException(string message) : Exception(message);

/// <summary>
/// Shared config (de)serialization. The core defines <see cref="PeanutConfig"/> as plain data
/// with no serialization concern; this shell-layer codec owns the JSON shape so every shell —
/// the CLI (from a file) and the desktop GUI (from bytes fetched over the GitHub API) — reads
/// the identical format. Reflection-based System.Text.Json today; a source-gen context is the
/// AOT swap later (the core stays untouched).
/// </summary>
public static class ConfigCodec
{
    // Private so the shared, mutable options object can't be reconfigured by a caller.
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Ahead of the general enum converter, so it wins for ReviewTier.
        Converters = { new RetiredTierConverter(), new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>
    /// The text, decoded, with the ids of the personas that set the retired agent tier: the decoded
    /// config reads them as diff, so the text is the only place left that says so.
    /// </summary>
    public static (PeanutConfig Config, IReadOnlyList<string> AgentTierPersonaIds) Decode(string json) =>
        (Parse(json), TierRetirement.AgentTierPersonaIds(json));

    public static PeanutConfig Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<PeanutConfig>(json, Options) ?? PeanutConfig.Empty;
        }
        catch (JsonException e)
        {
            throw new ConfigFormatException(e.Message);
        }
    }

    /// <summary>Deserialize any value from JSON using the shared config options (camelCase + enum names).</summary>
    public static T? Parse<T>(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (JsonException e)
        {
            throw new ConfigFormatException(e.Message);
        }
    }

    /// <summary>Pretty-print a config (or any value) as JSON using the shared config options.</summary>
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>
    /// Reads every <c>tier</c> the enum converter used to accept (<c>"diff"</c>, <c>"agent"</c>, any
    /// case, or their ordinals 0 and 1, bare or quoted) as <see cref="ReviewTier.Diff"/>, per
    /// <see cref="TierRetirement"/>; anything else is still malformed. Always writes "diff".
    /// </summary>
    private sealed class RetiredTierConverter : JsonConverter<ReviewTier>
    {
        public override ReviewTier Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var known = reader.TokenType switch
            {
                JsonTokenType.String => reader.GetString() is { } s
                    && (TierRetirement.IsAgent(s) || IsDiff(s.Trim())),
                JsonTokenType.Number => reader.TryGetInt32(out var n) && n is 0 or TierRetirement.AgentOrdinal,
                _ => false,
            };

            return known ? ReviewTier.Diff : throw new JsonException($"'{ReaderText(ref reader)}' is not a review tier (use \"diff\")");
        }

        // Always "diff": a persona built in code can still carry ReviewTier.Agent until release 2 removes
        // it, and writing that name back would persist the retired value the next read demotes silently.
        public override void Write(Utf8JsonWriter writer, ReviewTier value, JsonSerializerOptions options) =>
            writer.WriteStringValue("diff");

        private static bool IsDiff(string s) =>
            TierRetirement.OrdinalOf(s) == 0 || string.Equals(s, "diff", StringComparison.OrdinalIgnoreCase);

        private static string ReaderText(ref Utf8JsonReader reader) => reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString() ?? "",
            JsonTokenType.Number => reader.TryGetInt64(out var n) ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : "number",
            _ => reader.TokenType.ToString(),
        };
    }
}
