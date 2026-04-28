using CoreAnimation;
using Foundation;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Platform;
using UIKit;

namespace MauiNativeShell.Platforms.iOS.NativeShell;

/// <summary>
/// Implemented by pure-UIKit VCs registered with NativeNavController._nativeVcs.
/// Invoked when chrome needs to be re-asserted (e.g. interactive-pop cancel).
/// </summary>
internal interface INativeChromeProvider
{
    void ApplyChrome();
}

/// <summary>
/// Per-tab UINavigationController that hosts MAUI ContentPages as child UIViewControllers.
/// Owns its own delegate (self) to propagate MAUI page lifecycle events on push/pop.
///
/// Tab-level visibility (tab-switch) is handled by ViewWillAppear/ViewWillDisappear.
/// Push/pop within this nav stack is handled by DidShowViewController.
/// </summary>
internal sealed class NativeNavController : UINavigationController, IUINavigationControllerDelegate
{
    private readonly Dictionary<UIViewController, Page> _pageByVc = new();
    private readonly HashSet<Page> _protectedRootPages = new();
    private readonly HashSet<UIViewController> _nativeVcs = new();
    private Page? _lastShownPage;
    private UIViewController? _lastShownViewController;
    private bool _tabAppearedOnce;
    private bool _rootLifecycleFired;

    public NativeNavController(UIViewController rootViewController, Page rootPage)
        : base(rootViewController)
    {
        _pageByVc[rootViewController] = rootPage;
        _protectedRootPages.Add(rootPage);
        Delegate = this;

        // Set PrefersLargeTitles ONCE. Per Apple TN3106 + Forums #691257/#807331,
        // toggling per-VC breaks UIKit's iOS 26 large-title state machine.
        // Per-VC large/inline is controlled via NavigationItem.LargeTitleDisplayMode.
        NavigationBar.PrefersLargeTitles = true;

        var popGesture = InteractivePopGestureRecognizer;
        if (popGesture != null)
        {
            popGesture.Delegate = new PopGestureDelegate(this);
        }
    }

    private sealed class PopGestureDelegate : UIGestureRecognizerDelegate
    {
        private readonly WeakReference<NativeNavController> _owner;
        public PopGestureDelegate(NativeNavController owner)
        {
            _owner = new WeakReference<NativeNavController>(owner);
        }
        public override bool ShouldBegin(UIGestureRecognizer recognizer)
        {
            return _owner.TryGetTarget(out var nav) && (nav.ViewControllers?.Length ?? 0) > 1;
        }
    }

    internal IReadOnlyDictionary<UIViewController, Page> PageByVc => _pageByVc;
    internal void TrackPage(UIViewController vc, Page page) => _pageByVc[vc] = page;
    internal bool UntrackPage(UIViewController vc) => _pageByVc.Remove(vc);
    internal void TrackNative(UIViewController vc) => _nativeVcs.Add(vc);

    internal Page? RootPage
    {
        get
        {
            var vcs = ViewControllers;
            if (vcs == null || vcs.Length == 0) return null;
            return _pageByVc.TryGetValue(vcs[0], out var p) ? p : null;
        }
    }

    internal Page? CurrentPage
    {
        get
        {
            var top = TopViewController;
            if (top == null) return null;
            return _pageByVc.TryGetValue(top, out var p) ? p : null;
        }
    }

    // ------------- Async push/pop/modal -------------

    public Task PushPageAsync(Page page, IMauiContext context, bool animated)
    {
        LifecycleBridge.ParentPageToShell(page);
        var vc = page.ToUIViewController(context);
        _pageByVc[vc] = page;
        return RunWithCATransaction(() => PushViewController(vc, animated));
    }

    public Task PushNativeAsync(UIViewController vc, bool animated)
    {
        _nativeVcs.Add(vc);
        return RunWithCATransaction(() => PushViewController(vc, animated));
    }

    public Task PopAsync(bool animated)
        => RunWithCATransaction(() => PopViewController(animated));

    public Task PopToRootAsync(bool animated)
        => RunWithCATransaction(() => PopToRootViewController(animated));

    public Task PresentModalAsync(Page page, IMauiContext context, bool animated)
    {
        LifecycleBridge.ParentPageToShell(page);
        var vc = page.ToUIViewController(context);
        _pageByVc[vc] = page;
        var tcs = new TaskCompletionSource<bool>();
        PresentViewController(vc, animated, () => tcs.TrySetResult(true));
        return tcs.Task;
    }

    private static Task RunWithCATransaction(Action action)
    {
        var tcs = new TaskCompletionSource<bool>();
        CATransaction.Begin();
        CATransaction.CompletionBlock = () => tcs.TrySetResult(true);
        try { action(); }
        catch { CATransaction.Commit(); throw; }
        CATransaction.Commit();
        return tcs.Task;
    }

    // ------------- Tab-level visibility -------------

    public override UIStatusBarStyle PreferredStatusBarStyle() => UIStatusBarStyle.LightContent;
    public override UIViewController ChildViewControllerForStatusBarStyle() => null!;

    internal void ReapplyAppearance()
    {
        foreach (var vc in ViewControllers ?? Array.Empty<UIViewController>())
        {
            if (_pageByVc.TryGetValue(vc, out var page))
            {
                NavBarAppearanceApplier.Apply(vc, page);
            }
        }
    }

#pragma warning disable CA1422
    public override void TraitCollectionDidChange(UITraitCollection? previousTraitCollection)
    {
        base.TraitCollectionDidChange(previousTraitCollection);
        if (previousTraitCollection?.UserInterfaceStyle != TraitCollection?.UserInterfaceStyle)
        {
            ReapplyAppearance();
        }
    }
#pragma warning restore CA1422

    /// <summary>
    /// Fire lifecycle + apply appearance/toolbar on the current top VC. Used after
    /// SetViewControllers since iOS doesn't trigger DidShowViewController for VCs
    /// inserted that way.
    /// </summary>
    internal void FireLifecycleForTop()
    {
        var top = TopViewController;
        if (top == null) return;

        if (_nativeVcs.Contains(top))
        {
            if (NavigationBarHidden) SetNavigationBarHidden(false, false);
            if (top is INativeChromeProvider nativeProvider) nativeProvider.ApplyChrome();
            _lastShownViewController = top;
            _lastShownPage = null;
            return;
        }

        if (!_pageByVc.TryGetValue(top, out var page)) return;

        var navBarVisible = Microsoft.Maui.Controls.Shell.GetNavBarIsVisible(page);
        if (NavigationBarHidden != !navBarVisible)
            SetNavigationBarHidden(!navBarVisible, false);
        NavBarAppearanceApplier.Apply(top, page);
        ToolbarItemHelper.Apply(top, page);
        WireContentScrollView(top);

        if (ReferenceEquals(top, _lastShownViewController)) return;
        var previous = _lastShownPage;
        _lastShownViewController = top;
        _lastShownPage = page;
        page.SendAppearing();
        LifecycleBridge.SendNavigatedTo(page, previous);

        var currentVcs = new HashSet<UIViewController>(ViewControllers ?? Array.Empty<UIViewController>());
        var keysToRemove = _pageByVc.Keys.Where(vc => !currentVcs.Contains(vc)).ToList();
        foreach (var vc in keysToRemove)
        {
            var popped = _pageByVc[vc];
            popped.SendDisappearing();
            LifecycleBridge.SendNavigatedFrom(popped, page, isPopped: true);
            if (!_protectedRootPages.Contains(popped))
            {
                try { popped.Handler?.DisconnectHandler(); } catch { }
            }
            LargeTitleInlineFaderRegistry.Release(vc);
            _pageByVc.Remove(vc);
        }
    }

    public override void ViewWillAppear(bool animated)
    {
        base.ViewWillAppear(animated);
        if (TopViewController != null && _pageByVc.TryGetValue(TopViewController, out var page))
        {
            if (!_tabAppearedOnce)
            {
                _tabAppearedOnce = true;
                var navBarVisible = Microsoft.Maui.Controls.Shell.GetNavBarIsVisible(page);
                if (NavigationBarHidden != !navBarVisible)
                    SetNavigationBarHidden(!navBarVisible, false);
                NavBarAppearanceApplier.Apply(TopViewController, page);
                ToolbarItemHelper.Apply(TopViewController, page);
                WireContentScrollView(TopViewController);
            }
            _lastShownPage = page;
        }
    }

    private bool _firstViewDidAppearFired;

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);

        if (!_firstViewDidAppearFired)
        {
            _firstViewDidAppearFired = true;
            _ = Task.Delay(TimeSpan.FromMilliseconds(300)).ContinueWith(_ =>
            {
                MainThread.BeginInvokeOnMainThread(IosRouter.DrainPendingRoutes);
            }, TaskScheduler.Default);
        }

        if (TopViewController == null) return;
        if (!_pageByVc.TryGetValue(TopViewController, out var page)) return;

        page.SendAppearing();

        if (!_rootLifecycleFired)
        {
            _rootLifecycleFired = true;
            LifecycleBridge.SendNavigatedTo(page, previous: null);
        }
    }

    public override void ViewWillDisappear(bool animated)
    {
        base.ViewWillDisappear(animated);
        if (TopViewController != null && _pageByVc.TryGetValue(TopViewController, out var page))
        {
            page.SendDisappearing();
        }
    }

    // ------------- Push/pop delegate (UINavigationControllerDelegate) -------------

    [Export("navigationController:willShowViewController:animated:")]
    public void WillShowViewController(UINavigationController navigationController,
                                        UIViewController viewController,
                                        bool animated)
    {
        var tc = viewController.GetTransitionCoordinator();

        // INTERACTIVE pop gestures: defer chrome until transition COMMITS.
        // Cancel = no change needed (UIKit snaps back). Commit = apply destination chrome.
        if (tc != null && tc.InitiallyInteractive)
        {
            var capturedDest = viewController;
            tc.NotifyWhenInteractionChanges(ctx =>
            {
                if (!ctx.IsCancelled) ApplyChromeFor(capturedDest, animated: false);
            });
            return;
        }

        // Non-interactive: apply immediately
        ApplyChromeFor(viewController, animated);
    }

    private void ApplyChromeFor(UIViewController vc, bool animated)
    {
        if (_nativeVcs.Contains(vc))
        {
            if (NavigationBarHidden) SetNavigationBarHidden(false, animated);
            if (vc is INativeChromeProvider nativeProvider) nativeProvider.ApplyChrome();
            return;
        }
        if (!_pageByVc.TryGetValue(vc, out var page)) return;

        var navBarVisible = Microsoft.Maui.Controls.Shell.GetNavBarIsVisible(page);
        if (NavigationBarHidden != !navBarVisible)
            SetNavigationBarHidden(!navBarVisible, animated);

        NavBarAppearanceApplier.Apply(vc, page);
        ToolbarItemHelper.Apply(vc, page);
        WireContentScrollView(vc);
    }

    /// <summary>
    /// Tells UIKit which UIScrollView to track for large-title collapse,
    /// contentInsetAdjustmentBehavior, and scrollEdgeAppearance crossfade.
    /// </summary>
    private static void WireContentScrollView(UIViewController vc)
    {
        if (!OperatingSystem.IsIOSVersionAtLeast(15)) return;
        if (vc.View == null) return;

        var sv = FindFirstScrollView(vc.View);
        if (sv != null)
        {
            TryApplyContentScrollView(vc, sv);
            return;
        }

        NSOperationQueue.MainQueue.AddOperation(() =>
        {
            var late = FindFirstScrollView(vc.View);
            if (late != null) TryApplyContentScrollView(vc, late);
        });
    }

    private static void TryApplyContentScrollView(UIViewController vc, UIScrollView sv)
    {
        try
        {
            vc.SetContentScrollView(sv, NSDirectionalRectEdge.Top);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[NativeNavController] SetContentScrollView failed: {ex.Message}");
        }
        LargeTitleInlineFaderRegistry.AttachFader(vc, sv);
    }

    private static UIScrollView? FindFirstScrollView(UIView? root)
    {
        if (root == null) return null;
        foreach (var sub in root.Subviews)
        {
            if (sub is UIScrollView sv) return sv;
            var nested = FindFirstScrollView(sub);
            if (nested != null) return nested;
        }
        return null;
    }

    [Export("navigationController:didShowViewController:animated:")]
    public void DidShowViewController(UINavigationController navigationController,
                                       UIViewController viewController,
                                       bool animated)
    {
        // Belt-and-suspenders: re-apply chrome
        ApplyChromeFor(viewController, animated: false);

        if (_nativeVcs.Contains(viewController))
        {
            _lastShownViewController = viewController;
            _lastShownPage = null;
            var stack = new HashSet<UIViewController>(navigationController.ViewControllers ?? Array.Empty<UIViewController>());
            var poppedNative = _nativeVcs.Where(vc => !stack.Contains(vc)).ToList();
            foreach (var vc in poppedNative) _nativeVcs.Remove(vc);
            return;
        }

        {
            var stack = new HashSet<UIViewController>(navigationController.ViewControllers ?? Array.Empty<UIViewController>());
            foreach (var vc in _nativeVcs.Where(v => !stack.Contains(v)).ToList())
                _nativeVcs.Remove(vc);
        }

        if (!_pageByVc.TryGetValue(viewController, out var page)) return;

        // Guard by VC reference (not page reference) — singleton pages reuse the same
        // Page instance; ToUIViewController always produces a fresh VC.
        if (ReferenceEquals(viewController, _lastShownViewController)) return;

        var previous = _lastShownPage;
        _lastShownViewController = viewController;
        _lastShownPage = page;

        page.SendAppearing();
        LifecycleBridge.SendNavigatedTo(page, previous);

        // Clean up popped pages
        var currentVcs = new HashSet<UIViewController>(navigationController.ViewControllers ?? Array.Empty<UIViewController>());
        var keysToRemove = _pageByVc.Keys.Where(vc => !currentVcs.Contains(vc)).ToList();
        foreach (var vc in keysToRemove)
        {
            var popped = _pageByVc[vc];
            popped.SendDisappearing();
            LifecycleBridge.SendNavigatedFrom(popped, page, isPopped: true);
            if (!_protectedRootPages.Contains(popped))
            {
                try { popped.Handler?.DisconnectHandler(); } catch { }
            }
            LargeTitleInlineFaderRegistry.Release(vc);
            _pageByVc.Remove(vc);
        }

        if (previous != null && currentVcs.Any(vc => _pageByVc.TryGetValue(vc, out var p) && ReferenceEquals(p, previous)))
        {
            previous.SendDisappearing();
            LifecycleBridge.SendNavigatedFrom(previous, page, isPopped: false);
        }
    }
}
