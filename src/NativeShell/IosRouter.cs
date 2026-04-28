using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Platform;
using MauiNativeShell.Navigation;
using UIKit;

namespace MauiNativeShell.Platforms.iOS.NativeShell;

/// <summary>
/// Platform-specific INavigationRouter for iOS. Drives NativeShellController instead
/// of MAUI Shell. Parses route strings via RouteParser, resolves pages via
/// Routing.GetOrCreateContent (re-using Routing.RegisterRoute registrations from AppShell),
/// applies [QueryProperty] bindings via QueryAttributeApplier, then pushes/pops on the
/// correct per-tab NativeNavController.
/// </summary>
internal sealed class IosRouter : INavigationRouter
{
    private readonly IServiceProvider _services;

    private static readonly List<(string route, IDictionary<string, object>? parameters, bool animate)> _pendingRoutes = new();
    private static readonly object _pendingLock = new();

    internal static bool HasPendingRoutes
    {
        get { lock (_pendingLock) return _pendingRoutes.Count > 0; }
    }

    public IosRouter(IServiceProvider services)
    {
        _services = services;
    }

    private NativeShellController? Shell => IosRootVcInstaller.NativeRootVc as NativeShellController;

    internal static void DrainPendingRoutes()
    {
        List<(string route, IDictionary<string, object>? parameters, bool animate)> queued;
        lock (_pendingLock)
        {
            if (_pendingRoutes.Count == 0) return;
            queued = new List<(string, IDictionary<string, object>?, bool)>(_pendingRoutes);
            _pendingRoutes.Clear();
        }

        var router = IPlatformApplication.Current?.Services?.GetService<INavigationRouter>();
        if (router == null) return;

        foreach (var (route, parameters, animate) in queued)
        {
            try
            {
                System.Diagnostics.Debug.WriteLine($"[IosRouter] Draining pending route: {route}");
                if (parameters != null) _ = router.GoToAsync(route, parameters, animate);
                else _ = router.GoToAsync(route, animate);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[IosRouter] Drain failed for '{route}': {ex.Message}");
            }
        }
    }

    public string CurrentLocation
    {
        get
        {
            var shell = Shell;
            if (shell?.CurrentNav is not NativeNavController nav) return string.Empty;
            var tabRoute = RouteForNav(shell, nav);
            var topPage = nav.CurrentPage;
            if (topPage == null || ReferenceEquals(topPage, nav.RootPage)) return $"//{tabRoute}";
            return $"//{tabRoute}/{topPage.GetType().Name}";
        }
    }

    public Page? CurrentPage => Shell?.CurrentNav?.CurrentPage;

    public Task GoToAsync(string route, bool animate = true)
        => GoToCoreAsync(route, parameters: null, animate);

    public Task GoToAsync(string route, IDictionary<string, object> parameters, bool animate = true)
        => GoToCoreAsync(route, parameters, animate);

    public Task GoBackAsync(bool animate = true) => GoToCoreAsync("..", null, animate);

    private async Task GoToCoreAsync(string route, IDictionary<string, object>? parameters, bool animate)
    {
        var ops = RouteParser.Parse(route);
        if (ops.Count == 0) return;

        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var shell = Shell;
            if (shell == null || shell.View?.Window == null || !shell.IsViewLoaded)
            {
                System.Diagnostics.Debug.WriteLine("[IosRouter] Shell not laid out; queueing: " + route);
                lock (_pendingLock) _pendingRoutes.Add((route, parameters, animate));
                return;
            }

            if (ops.Count >= 2 && ops[0] is SelectTab selectTab && ops[1] is PopToRoot)
            {
                var targetNav = shell.NavForRoute(selectTab.TabRoute);
                if (targetNav == null || targetNav.View?.Window == null || !targetNav.IsViewLoaded)
                {
                    System.Diagnostics.Debug.WriteLine($"[IosRouter] Target nav '{selectTab.TabRoute}' not laid out; queueing");
                    lock (_pendingLock) _pendingRoutes.Add((route, parameters, animate));
                    var idxKick = shell.IndexForRoute(selectTab.TabRoute);
                    if (idxKick.HasValue) shell.SelectedIndex = (nint)idxKick.Value;
                    return;
                }

                await ExecuteAbsoluteRoute(shell, selectTab, ops, parameters, animate);
                return;
            }

            foreach (var op in ops)
            {
                switch (op)
                {
                    case SelectTab s:
                        var idx = shell.IndexForRoute(s.TabRoute);
                        if (idx.HasValue) shell.SelectedIndex = (nint)idx.Value;
                        break;

                    case PopToRoot:
                        if (shell.CurrentNav is { } nav1) await nav1.PopToRootAsync(animate);
                        break;

                    case Pop p:
                        if (shell.CurrentNav is { } nav2)
                            for (int i = 0; i < p.Count; i++) await nav2.PopAsync(animate);
                        break;

                    case Push push:
                        await ExecutePush(shell, push, parameters, animate);
                        break;

                    case ApplyQueryToStackTop q:
                        if (shell.CurrentNav?.CurrentPage is { } topPage)
                            QueryAttributeApplier.Apply(topPage, q.Query, parameters);
                        break;
                }
            }
        });
    }

    private async Task ExecuteAbsoluteRoute(NativeShellController shell,
                                             SelectTab selectTab,
                                             IReadOnlyList<RouteOp> ops,
                                             IDictionary<string, object>? parameters,
                                             bool animate)
    {
        var targetNav = shell.NavForRoute(selectTab.TabRoute);
        if (targetNav == null) return;

        var idx = shell.IndexForRoute(selectTab.TabRoute);
        if (idx.HasValue) shell.SelectedIndex = (nint)idx.Value;

        var mauiContext = IosRootVcInstaller.MauiContext ?? _services.GetService<IMauiContext>();
        if (mauiContext == null) return;

        var finalStack = new List<UIViewController>();
        var rootVc = targetNav.ViewControllers?.FirstOrDefault();
        if (rootVc != null) finalStack.Add(rootVc);

        foreach (var op in ops)
        {
            if (op is not Push push) continue;
            try
            {
                // ADD YOUR OWN DI SHORTCUTS HERE for pages that don't work via
                // Routing.GetOrCreateContent (BindingContext not populated):
                //
                // if (string.Equals(push.Route, "YourPage", StringComparison.Ordinal))
                // {
                //     var diPage = _services.GetRequiredService<YourPage>();
                //     QueryAttributeApplier.Apply(diPage, push.Query, parameters);
                //     LifecycleBridge.ParentPageToShell(diPage);
                //     var diVc = diPage.ToUIViewController(mauiContext);
                //     _ = diVc.View; // Force viewDidLoad
                //     targetNav.TrackPage(diVc, diPage);
                //     finalStack.Add(diVc);
                //     continue;
                // }

                var element = Routing.GetOrCreateContent(push.Route, _services);
                if (element is not Page page) continue;
                QueryAttributeApplier.Apply(page, push.Query, parameters);
                LifecycleBridge.ParentPageToShell(page);
                var vc = page.ToUIViewController(mauiContext);
                targetNav.TrackPage(vc, page);
                finalStack.Add(vc);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[IosRouter] Failed to build VC for '{push.Route}': {ex.Message}");
            }
        }

        var currentTop = targetNav.TopViewController;
        var desiredTop = finalStack.LastOrDefault();
        var skipAnimation = ReferenceEquals(currentTop, desiredTop) || !animate;

        // Detect "simple push" case — use PushViewController instead of
        // SetViewControllers to avoid the iOS 26 zero-frame regression.
        var existingVcs = targetNav.ViewControllers ?? Array.Empty<UIViewController>();
        bool canUsePush = finalStack.Count == existingVcs.Length + 1
            && finalStack.Take(existingVcs.Length).SequenceEqual(existingVcs);

        if (canUsePush && desiredTop != null)
        {
            targetNav.PushViewController(desiredTop, !skipAnimation);

            // Escape iOS 26's animation context for the layout pass
            var coord = desiredTop.GetTransitionCoordinator();
            if (coord != null)
            {
                coord.AnimateAlongsideTransition(_ =>
                {
                    UIView.PerformWithoutAnimation(() =>
                    {
                        try { desiredTop.View?.SetNeedsLayout(); } catch { }
                        try { desiredTop.View?.LayoutIfNeeded(); } catch { }
                    });
                }, completion: null);
            }
            else
            {
                try { desiredTop.View?.SetNeedsLayout(); } catch { }
                try { desiredTop.View?.LayoutIfNeeded(); } catch { }
            }
        }
        else
        {
            targetNav.SetViewControllers(finalStack.ToArray(), !skipAnimation);
        }

        if (desiredTop != null)
        {
            try { targetNav.View?.LayoutIfNeeded(); } catch { }
            try { targetNav.NavigationBar?.SetNeedsLayout(); } catch { }
            await Task.Yield();
            targetNav.FireLifecycleForTop();
        }
    }

    private async Task ExecutePush(NativeShellController shell,
                                    Push push,
                                    IDictionary<string, object>? parameters,
                                    bool animate)
    {
        // ADD YOUR OWN DI SHORTCUTS HERE (same pattern as ExecuteAbsoluteRoute)

        Element? element;
        try
        {
            element = Routing.GetOrCreateContent(push.Route, _services);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[IosRouter] Routing.GetOrCreateContent('{push.Route}') threw: {ex.Message}");
            return;
        }
        if (element is not Page page) return;

        QueryAttributeApplier.Apply(page, push.Query, parameters);

        PresentationMode presentation = PresentationMode.Animated;
        try
        {
            presentation = (PresentationMode)page.GetValue(Microsoft.Maui.Controls.Shell.PresentationModeProperty);
        }
        catch { }
        var modal = presentation.HasFlag(PresentationMode.Modal);
        var wantAnimate = animate && !presentation.HasFlag(PresentationMode.NotAnimated);

        var mauiContext = IosRootVcInstaller.MauiContext ?? _services.GetService<IMauiContext>();
        if (mauiContext == null) return;

        var nav = shell.CurrentNav;
        if (nav == null) return;

        try
        {
            if (modal) await nav.PresentModalAsync(page, mauiContext, wantAnimate);
            else await nav.PushPageAsync(page, mauiContext, wantAnimate);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[IosRouter] Push threw: {ex}");
        }
    }

    private static string RouteForNav(NativeShellController shell, NativeNavController nav)
    {
        if (ReferenceEquals(nav, shell.NavForRoute(NativeShellController.HomeRoute))) return NativeShellController.HomeRoute;
        if (ReferenceEquals(nav, shell.NavForRoute(NativeShellController.LiveRoute))) return NativeShellController.LiveRoute;
        if (ReferenceEquals(nav, shell.NavForRoute(NativeShellController.AccountRoute))) return NativeShellController.AccountRoute;
        return string.Empty;
    }
}
