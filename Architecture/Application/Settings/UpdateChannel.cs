using System;

namespace LibmpvIptvClient.Architecture.Application.Settings;

/// <summary>
/// Release track the update checker follows. Stable only ever looks at official releases,
/// Preview only ever looks at pre-releases; the two tracks never mix.
/// </summary>
public enum UpdateChannel
{
    Stable = 0,
    Preview = 1,
}

/// <summary>
/// String tags persisted in user_settings.json (<c>UpdateChannel</c>) and carried by release
/// metadata. Kept in one place so UI, checker and storage agree on the exact values.
/// </summary>
public static class UpdateChannelOptions
{
    public const string StableTag = "stable";
    public const string PreviewTag = "preview";

    /// <summary>Normalizes any stored value; unknown or missing values fall back to Stable.</summary>
    public static string Normalize(string? value)
    {
        var text = (value ?? "").Trim();
        return string.Equals(text, PreviewTag, StringComparison.OrdinalIgnoreCase) ? PreviewTag : StableTag;
    }

    public static UpdateChannel Parse(string? value)
        => Normalize(value) == PreviewTag ? UpdateChannel.Preview : UpdateChannel.Stable;

    public static string ToTag(UpdateChannel channel)
        => channel == UpdateChannel.Preview ? PreviewTag : StableTag;

    public static bool IsPreview(string? value) => Parse(value) == UpdateChannel.Preview;
}
