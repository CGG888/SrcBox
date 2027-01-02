using System;
using System.Globalization;

namespace LibmpvIptvClient.Architecture.Application.Settings;

/// <summary>
/// Minimal SemVer 2.0 comparison used by the update checker. Supports the version shapes this project
/// publishes (<c>1.1.33</c>, <c>1.1.33-beta.3</c>, legacy four-part <c>1.1.15.0</c>, optional <c>v</c>
/// prefix and <c>+build</c> metadata). Build metadata is ignored, pre-release identifiers are ordered
/// per the specification: numeric identifiers numerically, numeric before alphanumeric, and a release
/// sorts after any of its pre-releases (<c>1.1.33 &gt; 1.1.33-beta.3</c>).
/// </summary>
public readonly struct SemanticVersion : IComparable<SemanticVersion>
{
    private readonly int _major;
    private readonly int _minor;
    private readonly int _patch;
    private readonly int _revision;
    private readonly string[]? _prerelease;

    private SemanticVersion(int major, int minor, int patch, int revision, string[]? prerelease)
    {
        _major = major;
        _minor = minor;
        _patch = patch;
        _revision = revision;
        _prerelease = prerelease;
    }

    public bool IsPrerelease => _prerelease is { Length: > 0 };

    public static bool TryParse(string? text, out SemanticVersion version)
    {
        version = default;
        var value = (text ?? "").Trim();
        if (value.StartsWith("v", StringComparison.OrdinalIgnoreCase)) value = value.Substring(1);
        if (value.Length == 0) return false;

        // Build metadata never participates in precedence.
        var plus = value.IndexOf('+');
        if (plus >= 0) value = value.Substring(0, plus);

        var core = value;
        string? pre = null;
        var dash = value.IndexOf('-');
        if (dash >= 0)
        {
            core = value.Substring(0, dash);
            pre = value.Substring(dash + 1);
        }

        var parts = core.Split('.');
        if (parts.Length < 2 || parts.Length > 4) return false;

        var numbers = new int[4];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 0)
                return false;
            numbers[i] = n;
        }

        string[]? identifiers = null;
        if (pre != null)
        {
            if (pre.Length == 0) return false;
            identifiers = pre.Split('.');
            foreach (var id in identifiers)
            {
                if (id.Length == 0) return false;
                foreach (var c in id)
                {
                    if (!char.IsLetterOrDigit(c) && c != '-') return false;
                }
            }
        }

        version = new SemanticVersion(numbers[0], numbers[1], numbers[2], numbers[3], identifiers);
        return true;
    }

    public int CompareTo(SemanticVersion other)
    {
        var c = _major.CompareTo(other._major);
        if (c != 0) return Math.Sign(c);
        c = _minor.CompareTo(other._minor);
        if (c != 0) return Math.Sign(c);
        c = _patch.CompareTo(other._patch);
        if (c != 0) return Math.Sign(c);
        c = _revision.CompareTo(other._revision);
        if (c != 0) return Math.Sign(c);

        var a = _prerelease;
        var b = other._prerelease;
        var aPre = a is { Length: > 0 };
        var bPre = b is { Length: > 0 };
        if (!aPre && !bPre) return 0;
        if (!aPre) return 1;
        if (!bPre) return -1;

        var count = Math.Max(a!.Length, b!.Length);
        for (var i = 0; i < count; i++)
        {
            if (i >= a.Length) return -1;
            if (i >= b.Length) return 1;

            var x = a[i];
            var y = b[i];
            var xNumeric = IsNumeric(x);
            var yNumeric = IsNumeric(y);
            if (xNumeric && yNumeric)
            {
                c = CompareNumeric(x, y);
            }
            else if (xNumeric)
            {
                c = -1;
            }
            else if (yNumeric)
            {
                c = 1;
            }
            else
            {
                c = string.CompareOrdinal(x, y);
            }

            if (c != 0) return c < 0 ? -1 : 1;
        }
        return 0;
    }

    /// <summary>True only when both values parse and <paramref name="remote"/> is strictly newer.</summary>
    public static bool IsNewer(string? remote, string? local)
    {
        return TryParse(remote, out var r) && TryParse(local, out var l) && r.CompareTo(l) > 0;
    }

    /// <summary>Sorting helper: unparsable values sort below every valid version.</summary>
    public static int Compare(string? first, string? second)
    {
        var firstOk = TryParse(first, out var a);
        var secondOk = TryParse(second, out var b);
        if (firstOk && secondOk) return Math.Sign(a.CompareTo(b));
        if (firstOk) return 1;
        if (secondOk) return -1;
        return 0;
    }

    private static bool IsNumeric(string value)
    {
        if (value.Length == 0) return false;
        foreach (var c in value)
        {
            if (c < '0' || c > '9') return false;
        }
        return true;
    }

    private static int CompareNumeric(string left, string right)
    {
        // Pre-release numeric identifiers may be arbitrarily long; compare as normalized digit strings.
        var a = left.TrimStart('0');
        var b = right.TrimStart('0');
        if (a.Length == 0) a = "0";
        if (b.Length == 0) b = "0";
        if (a.Length != b.Length) return a.Length < b.Length ? -1 : 1;
        return string.CompareOrdinal(a, b);
    }
}
