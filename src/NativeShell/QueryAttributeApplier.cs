using System.Globalization;
using System.Reflection;
using Microsoft.Maui.Controls;

namespace MauiNativeShell.Platforms.iOS.NativeShell;

/// <summary>
/// Applies route query parameters to a resolved page. Mirrors MAUI Shell's
/// ShellContent.ApplyQueryAttributes behavior:
///  - [QueryProperty] on the page or its BindingContext → set property by name
///  - IQueryAttributable on page or BindingContext → pass full dict
/// </summary>
internal static class QueryAttributeApplier
{
    public static void Apply(Page page,
                              IReadOnlyDictionary<string, string> routeQuery,
                              IDictionary<string, object>? explicitParams)
    {
        Dictionary<string, object>? merged = null;
        if (routeQuery.Count > 0 || (explicitParams != null && explicitParams.Count > 0))
        {
            merged = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var kv in routeQuery) merged[kv.Key] = kv.Value;
            if (explicitParams != null)
                foreach (var kv in explicitParams) merged[kv.Key] = kv.Value;
        }

        ApplyToTarget(page, routeQuery, explicitParams, merged);
        if (page.BindingContext is { } bc && !ReferenceEquals(bc, page))
        {
            ApplyToTarget(bc, routeQuery, explicitParams, merged);
        }
    }

    private static void ApplyToTarget(object target,
                                       IReadOnlyDictionary<string, string> routeQuery,
                                       IDictionary<string, object>? explicitParams,
                                       Dictionary<string, object>? merged)
    {
        var type = target.GetType();

        foreach (var attr in type.GetCustomAttributes<QueryPropertyAttribute>(inherit: true))
        {
            var propName = attr.Name;
            var queryKey = attr.QueryId;
            var prop = type.GetProperty(propName);
            if (prop == null || !prop.CanWrite) continue;

            object? raw = null;
            if (explicitParams != null && explicitParams.TryGetValue(queryKey, out var explicitVal))
            {
                raw = explicitVal;
            }
            else if (routeQuery.TryGetValue(queryKey, out var rawStr))
            {
                raw = rawStr;
            }
            if (raw == null) continue;

            try
            {
                var targetType = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
                object? converted;
                if (targetType == typeof(string))
                    converted = raw.ToString();
                else if (targetType.IsInstanceOfType(raw))
                    converted = raw;
                else
                    converted = Convert.ChangeType(raw, targetType, CultureInfo.InvariantCulture);
                prop.SetValue(target, converted);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[NativeShell] QueryAttributeApplier failed to set {type.Name}.{propName}: {ex.Message}");
            }
        }

        if (merged != null && target is IQueryAttributable queryAttributable)
        {
            try
            {
                queryAttributable.ApplyQueryAttributes(merged);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[NativeShell] IQueryAttributable.ApplyQueryAttributes failed on {type.Name}: {ex.Message}");
            }
        }
    }
}
