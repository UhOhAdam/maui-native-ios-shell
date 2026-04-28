using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Controls;

namespace MauiNativeShell.Navigation;

/// <summary>
/// Static navigation facade. Callers use Nav.GoToAsync("...") instead of
/// Shell.Current.GoToAsync("...") so non-Shell hosts can plug in their own
/// INavigationRouter. On iOS, routes through IosRouter (custom native shell).
/// On Android / Windows / MacCatalyst, falls through to Shell.Current.
/// </summary>
public static class Nav
{
#if IOS
    private static INavigationRouter? _router;
    private static INavigationRouter Router =>
        _router ??= IPlatformApplication.Current!.Services.GetRequiredService<INavigationRouter>();
#endif

    public static Task GoToAsync(string route, bool animate = true)
    {
#if IOS
        System.Diagnostics.Debug.WriteLine($"[Nav] GoToAsync(\"{route}\", animate={animate})");
        return Router.GoToAsync(route, animate);
#else
        return Shell.Current.GoToAsync(route, animate);
#endif
    }

    public static Task GoToAsync(string route, IDictionary<string, object> parameters, bool animate = true)
    {
#if IOS
        System.Diagnostics.Debug.WriteLine($"[Nav] GoToAsync(\"{route}\", params, animate={animate})");
        return Router.GoToAsync(route, parameters, animate);
#else
        return Shell.Current.GoToAsync(route, animate, parameters);
#endif
    }

    public static Task GoBackAsync(bool animate = true)
    {
#if IOS
        System.Diagnostics.Debug.WriteLine($"[Nav] GoBackAsync(animate={animate})");
        return Router.GoBackAsync(animate);
#else
        return Shell.Current.GoToAsync("..", animate);
#endif
    }

    public static string CurrentLocation
#if IOS
        => Router.CurrentLocation;
#else
        => Shell.Current?.CurrentState?.Location?.OriginalString ?? string.Empty;
#endif

    public static Page? CurrentPage
#if IOS
        => Router.CurrentPage;
#else
        => Shell.Current?.CurrentPage;
#endif
}
