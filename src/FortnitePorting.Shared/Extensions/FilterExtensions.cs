using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace FortnitePorting.Shared.Extensions;

public static class FilterExtensions
{
    private static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly ConcurrentDictionary<string, Regex?> RegexCache = new(StringComparer.Ordinal);

    public static bool RegexFilter(string input, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return true;

        var regex = RegexCache.GetOrAdd(pattern, static p =>
        {
            try
            {
                if (RegexCache.Count > 256)
                    RegexCache.Clear();
                return new Regex(p, RegexOptions.Compiled, RegexMatchTimeout);
            }
            catch (ArgumentException)
            {
                return null;
            }
        });

        if (regex is null)
            return true;

        try
        {
            return regex.IsMatch(input);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    public static bool Filter(string input, string filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return true;

        var inputSpan = input.AsSpan();
        var span = filter.AsSpan().Trim();
        var pos = 0;
        var len = span.Length;
        while (pos < len)
        {
            while (pos < len && span[pos] == ' ') pos++;
            if (pos >= len) break;
            var end = pos;
            while (end < len && span[end] != ' ') end++;
            var token = span.Slice(pos, end - pos);
            if (!inputSpan.Contains(token, StringComparison.OrdinalIgnoreCase))
                return false;
            pos = end + 1;
        }
        return true;
    }

    public static bool FilterAll(string input, IEnumerable<string> filters)
    {
        return filters.All(x => input.Contains(x, StringComparison.OrdinalIgnoreCase));
    }

    public static bool FilterAny(string input, IEnumerable<string> filters)
    {
        return filters.Any(x => input.Contains(x, StringComparison.OrdinalIgnoreCase));
    }
}
