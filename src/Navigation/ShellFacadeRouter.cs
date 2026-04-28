using Microsoft.Maui.Controls;

namespace MauiNativeShell.Navigation;

/// <summary>
/// Default INavigationRouter that forwards to Shell.Current.
/// Used on Android, Windows, and MacCatalyst.
/// </summary>
internal sealed class ShellFacadeRouter : INavigationRouter
{
    public Task GoToAsync(string route, bool animate = true)
        => Shell.Current.GoToAsync(route, animate);

    public Task GoToAsync(string route, IDictionary<string, object> parameters, bool animate = true)
        => Shell.Current.GoToAsync(route, animate, parameters);

    public Task GoBackAsync(bool animate = true)
        => Shell.Current.GoToAsync("..", animate);

    public string CurrentLocation
        => Shell.Current?.CurrentState?.Location?.OriginalString ?? string.Empty;

    public Page? CurrentPage
        => Shell.Current?.CurrentPage;
}
