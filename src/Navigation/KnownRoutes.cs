using Microsoft.Maui.Controls;

namespace MauiNativeShell.Navigation;

/// <summary>
/// Canonical route-name → page-type map. Used in two places:
/// 1. AppShell constructor calls RegisterWithShell() for MAUI Shell platforms.
/// 2. IosRouter reads the map to resolve pages when driving the native shell.
///
/// Add your own routes here. Keep additions in sync or routes will silently
/// break on one platform.
/// </summary>
public static class KnownRoutes
{
    // EXAMPLE — replace with your own pages:
    public static readonly IReadOnlyDictionary<string, Type> Map = new Dictionary<string, Type>(StringComparer.Ordinal)
    {
        // ["DetailPage"] = typeof(DetailPage),
        // ["SettingsPage"] = typeof(SettingsPage),
    };

    public static void RegisterWithShell()
    {
        foreach (var (route, type) in Map)
        {
            Routing.RegisterRoute(route, type);
        }
    }
}
