using System.Net;

namespace MauiNativeShell.Platforms.iOS.NativeShell;

internal abstract record RouteOp;
internal sealed record SelectTab(string TabRoute) : RouteOp;
internal sealed record PopToRoot : RouteOp;
internal sealed record Pop(int Count) : RouteOp;
internal sealed record Push(string Route, IReadOnlyDictionary<string, string> Query) : RouteOp;
internal sealed record ApplyQueryToStackTop(IReadOnlyDictionary<string, string> Query) : RouteOp;

/// <summary>
/// Parses MAUI Shell-style route strings into a sequence of navigation operations.
/// Supports:
///   - //TabRoute/Seg1/Seg2?k=v  → select tab + pop to root + push Seg1, push Seg2
///   - SomePage?k=v              → push SomePage onto current nav stack
///   - .. / ../..                → pop N times
///   - ..?k=v                    → pop 1, then apply query to stack top
///   - Seg1/Seg2                 → push Seg1, push Seg2
/// </summary>
internal static class RouteParser
{
    public static IReadOnlyList<RouteOp> Parse(string route)
    {
        if (string.IsNullOrWhiteSpace(route)) return Array.Empty<RouteOp>();

        var qIdx = route.IndexOf('?');
        var pathPart = qIdx >= 0 ? route[..qIdx] : route;
        var queryPart = qIdx >= 0 ? route[(qIdx + 1)..] : string.Empty;
        var query = ParseQuery(queryPart);

        var ops = new List<RouteOp>();

        var isAbsolute = pathPart.StartsWith("//", StringComparison.Ordinal);
        var trimmed = isAbsolute ? pathPart[2..] : pathPart;
        var segments = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (isAbsolute)
        {
            if (segments.Length == 0) return ops;
            ops.Add(new SelectTab(segments[0]));
            ops.Add(new PopToRoot());
            for (int i = 1; i < segments.Length; i++)
            {
                var segQuery = (i == segments.Length - 1) ? query : EmptyQuery;
                ops.Add(new Push(segments[i], segQuery));
            }
            if (segments.Length == 1 && query.Count > 0)
            {
                ops.Add(new ApplyQueryToStackTop(query));
            }
            return ops;
        }

        int popCount = 0;
        int i2 = 0;
        while (i2 < segments.Length && segments[i2] == "..")
        {
            popCount++;
            i2++;
        }
        if (popCount > 0) ops.Add(new Pop(popCount));

        for (int j = i2; j < segments.Length; j++)
        {
            var segQuery = (j == segments.Length - 1) ? query : EmptyQuery;
            ops.Add(new Push(segments[j], segQuery));
        }

        if (popCount > 0 && i2 == segments.Length && query.Count > 0)
        {
            ops.Add(new ApplyQueryToStackTop(query));
        }

        return ops;
    }

    private static readonly IReadOnlyDictionary<string, string> EmptyQuery
        = new Dictionary<string, string>();

    private static IReadOnlyDictionary<string, string> ParseQuery(string query)
    {
        if (string.IsNullOrEmpty(query)) return EmptyQuery;
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq < 0)
            {
                result[pair] = string.Empty;
            }
            else
            {
                var key = pair[..eq];
                var val = pair[(eq + 1)..];
                result[key] = WebUtility.UrlDecode(val);
            }
        }
        return result;
    }
}
