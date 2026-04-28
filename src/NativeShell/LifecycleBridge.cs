using System.Reflection;
using Microsoft.Maui.Controls;

namespace MauiNativeShell.Platforms.iOS.NativeShell;

/// <summary>
/// Bridges the native iOS shell to MAUI's internal page lifecycle APIs.
///
/// Page.SendAppearing and Page.SendDisappearing are public and called directly.
/// But SendNavigatedTo, SendNavigatedFrom, and SendNavigatingFrom are internal —
/// as are the constructors for NavigatedToEventArgs, NavigatedFromEventArgs, and
/// NavigatingFromEventArgs. We resolve them via cached reflection.
///
/// Failure mode: if a future MAUI SR changes signatures, reflection returns null,
/// we log once, and silently no-op. Pages still receive OnAppearing/OnDisappearing
/// via the public methods — only OnNavigatedTo/OnNavigatedFrom would be skipped.
/// </summary>
internal static class LifecycleBridge
{
    private static readonly MethodInfo? _sendNavTo;
    private static readonly MethodInfo? _sendNavFrom;
    private static readonly MethodInfo? _sendNavingFrom;
    private static readonly ConstructorInfo? _ctorNavTo;
    private static readonly ConstructorInfo? _ctorNavFrom;
    private static readonly ConstructorInfo? _ctorNavingFrom;
    private static readonly PropertyInfo? _elementParent;
    private static bool _loggedError;
    private static bool _loggedParentError;

    static LifecycleBridge()
    {
        try
        {
            _sendNavTo = typeof(Page).GetMethod("SendNavigatedTo",
                BindingFlags.NonPublic | BindingFlags.Instance);
            _sendNavFrom = typeof(Page).GetMethod("SendNavigatedFrom",
                BindingFlags.NonPublic | BindingFlags.Instance);
            _sendNavingFrom = typeof(Page).GetMethod("SendNavigatingFrom",
                BindingFlags.NonPublic | BindingFlags.Instance);

            _ctorNavTo = typeof(NavigatedToEventArgs)
                .GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault();
            _ctorNavFrom = typeof(NavigatedFromEventArgs)
                .GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault();
            _ctorNavingFrom = typeof(NavigatingFromEventArgs)
                .GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault();

            _elementParent = typeof(Element).GetProperty(
                "Parent",
                BindingFlags.Public | BindingFlags.Instance);
        }
        catch (Exception ex)
        {
            LogOnce(ex);
        }
    }

    /// <summary>
    /// Parent a hosted Page into the managed MAUI tree by pointing its
    /// Element.Parent at Shell.Current. Must be called before page.ToUIViewController().
    ///
    /// Without the parent chain, Page.SendAppearing silently no-ops at its
    /// FindParentOfType&lt;IWindow&gt;() == null guard, breaking OnAppearing and
    /// internal layout invalidation.
    /// </summary>
    public static void ParentPageToShell(Page page)
    {
        if (page == null) return;
        if (page.Parent != null) return;
        var shell = Shell.Current;
        if (shell == null) return;
        if (_elementParent == null) { LogParentOnce("Element.Parent setter not found"); return; }
        try
        {
            _elementParent.SetValue(page, shell);
        }
        catch (Exception ex)
        {
            LogParentOnce(ex.Message);
        }
    }

    private static void LogParentOnce(string message)
    {
        if (_loggedParentError) return;
        _loggedParentError = true;
        System.Diagnostics.Debug.WriteLine(
            $"[NativeShell.LifecycleBridge] ParentPageToShell disabled: {message}");
    }

    public static void SendNavigatedTo(Page page, Page? previous)
    {
        if (_sendNavTo == null || _ctorNavTo == null) return;
        try
        {
            var args = BuildEventArgs(_ctorNavTo, previous);
            if (args == null) return;
            InvokeSendMethod(_sendNavTo, page, args, isPopped: null);
        }
        catch (Exception ex) { LogOnce(ex); }
    }

    public static void SendNavigatedFrom(Page page, Page? destination, bool isPopped)
    {
        if (_sendNavFrom == null || _ctorNavFrom == null) return;
        try
        {
            var args = BuildEventArgs(_ctorNavFrom, destination);
            if (args == null) return;
            InvokeSendMethod(_sendNavFrom, page, args, isPopped);
        }
        catch (Exception ex) { LogOnce(ex); }
    }

    public static void SendNavigatingFrom(Page page, Page? destination)
    {
        if (_sendNavingFrom == null || _ctorNavingFrom == null) return;
        try
        {
            var args = BuildEventArgs(_ctorNavingFrom, destination);
            if (args == null) return;
            InvokeSendMethod(_sendNavingFrom, page, args, isPopped: null);
        }
        catch (Exception ex) { LogOnce(ex); }
    }

    private static object? BuildEventArgs(ConstructorInfo ctor, Page? relatedPage)
    {
        var parameters = ctor.GetParameters();
        var args = new object?[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            var pt = parameters[i].ParameterType;
            if (typeof(Page).IsAssignableFrom(pt))
                args[i] = relatedPage;
            else if (pt.IsEnum)
                args[i] = Enum.ToObject(pt, 0);
            else if (pt.IsValueType)
                args[i] = Activator.CreateInstance(pt);
            else
                args[i] = null;
        }
        return ctor.Invoke(args);
    }

    private static void InvokeSendMethod(MethodInfo method, Page page, object args, bool? isPopped)
    {
        var parameters = method.GetParameters();
        if (parameters.Length == 1)
        {
            method.Invoke(page, new[] { args });
        }
        else if (parameters.Length == 2)
        {
            var second = parameters[1].ParameterType == typeof(bool)
                ? (object)(isPopped ?? false)
                : parameters[1].ParameterType.IsValueType
                    ? Activator.CreateInstance(parameters[1].ParameterType)!
                    : null!;
            method.Invoke(page, new[] { args, second });
        }
    }

    private static void LogOnce(Exception ex)
    {
        if (_loggedError) return;
        _loggedError = true;
        System.Diagnostics.Debug.WriteLine(
            $"[NativeShell.LifecycleBridge] Reflection bridge disabled: {ex.GetType().Name}: {ex.Message}");
    }
}
