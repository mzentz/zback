using System.Text.RegularExpressions;

namespace ZBack.Core;

public sealed class GlobMatcher
{
    private readonly IReadOnlyList<Regex> _patterns;

    public GlobMatcher(IEnumerable<string> patterns) => _patterns = patterns
        .Where(pattern => !string.IsNullOrWhiteSpace(pattern))
        .Select(pattern => new Regex("^" + Regex.Escape(pattern.Replace('\\', '/')).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        .ToList();

    public bool IsMatch(string relativePath) => _patterns.Any(pattern => pattern.IsMatch(relativePath.Replace('\\', '/')) || pattern.IsMatch(Path.GetFileName(relativePath)));
}
