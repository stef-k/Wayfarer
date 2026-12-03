using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;

namespace Wayfarer.Services.TripPhotos;

/// <summary>Named canonical provider roots, never paths that Wayfarer opens locally.</summary>
public sealed record PhotoFolderRoot(string Name, string Path);
/// <summary>Exact parent-directory component, optionally scoped to named roots.</summary>
public sealed record PhotoFolderRule(string Segment, string[]? Roots);
/// <summary>Owner publication policy. No rules is a valid, explicit deny-all state.</summary>
public sealed partial record PhotoFolderRules(PhotoFolderRoot[] Roots, PhotoFolderRule[] Rules)
{
    internal static readonly PhotoFolderRules Empty = new([], []);

    /// <summary>Validates an entire edit before it can replace the policy.</summary>
    internal bool IsValid()
    {
        if (Roots is not { Length: <= 16 } || Rules is not { Length: <= 32 } ||
            (Roots.Length == 0 && Rules.Length != 0)) return false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        var paths = new List<string>();
        foreach (var root in Roots)
        {
            if (root?.Name is not { } name || !RootName().IsMatch(name) || !names.Add(name) ||
                !CanonicalPath(root.Path) || paths.Any(path => root.Path == path ||
                    Under(root.Path, path) || Under(path, root.Path))) return false;
            paths.Add(root.Path);
        }
        var conventions = new HashSet<string>(StringComparer.Ordinal);
        return Rules.All(rule => rule != null && Segment(rule.Segment) && ValidScope(rule.Roots, names) &&
            conventions.Add(rule.Segment + "\0" + string.Join(",", (rule.Roots ?? []).Order(StringComparer.Ordinal))));
    }

    /// <summary>Uses the one matching root and only complete directory components above the basename.</summary>
    internal bool Allows(string? path)
    {
        if (!CanonicalPath(path) || path == null) return false;
        var matches = Roots.Where(root => Under(path, root.Path)).Take(2).ToArray();
        if (matches.Length != 1) return false;
        var root = matches[0];
        var directories = path[(root.Path.Length + 1)..].Split('/').SkipLast(1);
        return Rules.Any(rule => directories.Contains(rule.Segment, StringComparer.Ordinal) &&
            (rule.Roots == null || rule.Roots.Contains(root.Name, StringComparer.Ordinal)));
    }

    /// <summary>A supplied scope must contain distinct known roots; null means global.</summary>
    private static bool ValidScope(string[]? scope, HashSet<string> names) => scope == null ||
        scope is { Length: > 0 and <= 16 } && scope.All(names.Contains) &&
        scope.Distinct(StringComparer.Ordinal).Count() == scope.Length;

    /// <summary>Compares by component boundary rather than a raw string prefix.</summary>
    private static bool Under(string path, string root) => path.StartsWith(root + "/", StringComparison.Ordinal);

    /// <summary>Rejects repair, traversal, non-POSIX paths and invalid Unicode.</summary>
    private static bool CanonicalPath(string? path) => path is { Length: > 1 and <= 4096 } && path[0] == '/' &&
        path == path.Trim() && path[1..].Split('/').All(component => ValidComponent(component));

    /// <summary>A convention is one exact non-whitespace-padded path component.</summary>
    private static bool Segment(string? value) => value is { Length: <= 255 } &&
        value == value.Trim() && ValidComponent(value);

    /// <summary>Interior path spaces and valid Unicode are literal, not normalized.</summary>
    private static bool ValidComponent(string value)
    {
        if (value is "" or "." or "..") return false;
        var remaining = value.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out var rune, out var length) != OperationStatus.Done ||
                Rune.IsControl(rune) || rune.Value is '/' or '\\') return false;
            remaining = remaining[length..];
        }
        return true;
    }

    /// <summary>Gateway-compatible root names.</summary>
    [GeneratedRegex(@"\A[a-z0-9](?:[a-z0-9-]{0,62}[a-z0-9])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex RootName();
}
