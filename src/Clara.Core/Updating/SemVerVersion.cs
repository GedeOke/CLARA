namespace Clara.Core.Updating;

public readonly record struct SemVerVersion(int Major, int Minor, int Patch) : IComparable<SemVerVersion>
{
    public static bool TryParse(string? raw, out SemVerVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        var metaCut = trimmed.IndexOfAny(['+', '-']);
        if (metaCut > 0)
        {
            trimmed = trimmed[..metaCut];
        }

        var parts = trimmed.Split('.');
        if (parts.Length != 3 ||
            !int.TryParse(parts[0], out var major) ||
            !int.TryParse(parts[1], out var minor) ||
            !int.TryParse(parts[2], out var patch) ||
            major < 0 || minor < 0 || patch < 0)
        {
            return false;
        }

        version = new SemVerVersion(major, minor, patch);
        return true;
    }

    public int CompareTo(SemVerVersion other)
    {
        var majorCmp = Major.CompareTo(other.Major);
        if (majorCmp != 0)
        {
            return majorCmp;
        }

        var minorCmp = Minor.CompareTo(other.Minor);
        return minorCmp != 0 ? minorCmp : Patch.CompareTo(other.Patch);
    }

    public static bool operator >(SemVerVersion left, SemVerVersion right) => left.CompareTo(right) > 0;
    public static bool operator <(SemVerVersion left, SemVerVersion right) => left.CompareTo(right) < 0;
    public static bool operator >=(SemVerVersion left, SemVerVersion right) => left.CompareTo(right) >= 0;
    public static bool operator <=(SemVerVersion left, SemVerVersion right) => left.CompareTo(right) <= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}
