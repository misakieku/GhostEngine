using System.Text.RegularExpressions;

namespace Ghost.Editor.Core.Services;

/// <summary>
/// Matches search queries against asset/entity names using case-insensitive substring matching
/// or regular expressions (either when <paramref name="forceRegex"/> is enabled or when wrapped in <c>/pattern/</c>).
/// </summary>
public readonly struct SearchQueryMatcher
{
    private readonly string _literal;
    private readonly Regex? _regex;

    public bool IsEmpty { get; }
    public bool IsRegexMode { get; }
    public bool IsInvalidRegex { get; }

    private SearchQueryMatcher(string literal, Regex? regex, bool isEmpty, bool isRegexMode, bool isInvalidRegex)
    {
        _literal = literal;
        _regex = regex;
        IsEmpty = isEmpty;
        IsRegexMode = isRegexMode;
        IsInvalidRegex = isInvalidRegex;
    }

    public static SearchQueryMatcher Create(string? rawQuery, bool forceRegex = false)
    {
        var query = rawQuery?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(query))
        {
            return new SearchQueryMatcher(string.Empty, null, isEmpty: true, isRegexMode: forceRegex, isInvalidRegex: false);
        }

        var pattern = query;
        var useRegex = forceRegex;

        if (!useRegex && query.Length >= 2 && query.StartsWith('/'))
        {
            var lastSlash = query.LastIndexOf('/');
            if (lastSlash > 0)
            {
                var suffix = query[(lastSlash + 1)..];
                if (suffix.Length == 0 || string.Equals(suffix, "i", StringComparison.OrdinalIgnoreCase))
                {
                    pattern = query[1..lastSlash];
                    useRegex = true;
                }
            }
        }

        if (!useRegex)
        {
            return new SearchQueryMatcher(query, null, isEmpty: false, isRegexMode: false, isInvalidRegex: false);
        }

        if (string.IsNullOrEmpty(pattern))
        {
            return new SearchQueryMatcher(string.Empty, null, isEmpty: true, isRegexMode: true, isInvalidRegex: false);
        }

        try
        {
            var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
            return new SearchQueryMatcher(pattern, regex, isEmpty: false, isRegexMode: true, isInvalidRegex: false);
        }
        catch (ArgumentException)
        {
            return new SearchQueryMatcher(pattern, null, isEmpty: false, isRegexMode: true, isInvalidRegex: true);
        }
    }

    public bool IsMatch(string? candidate)
    {
        if (IsEmpty)
        {
            return true;
        }

        if (string.IsNullOrEmpty(candidate))
        {
            return false;
        }

        if (_regex != null)
        {
            try
            {
                return _regex.IsMatch(candidate);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        if (IsInvalidRegex)
        {
            return false;
        }

        return candidate.Contains(_literal, StringComparison.OrdinalIgnoreCase);
    }
}
