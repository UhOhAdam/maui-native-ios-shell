using Microsoft.Maui.Controls;

namespace MauiNativeShell.Navigation;

public interface INavigationRouter
{
    Task GoToAsync(string route, bool animate = true);
    Task GoToAsync(string route, IDictionary<string, object> parameters, bool animate = true);
    Task GoBackAsync(bool animate = true);
    string CurrentLocation { get; }
    Page? CurrentPage { get; }
}
