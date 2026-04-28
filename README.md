# Replacing .NET MAUI Shell on iOS with a Native UIKit Shell

A production-tested approach to replacing MAUI Shell on iOS with a hand-built `UITabBarController` + `UINavigationController` stack — while keeping Android / Windows / MacCatalyst on MAUI Shell unchanged.

> **iOS version compatibility:** This code has been tested and polished on **iOS 26** where it works correctly. On **iOS 18 and below**, there are unfixed issues with nav bar/tab bar appearance and toolbar item overflow — see [iOS 18 and Below: Unfixed Issues](#ios-18-and-below-unfixed-issues) for what's broken and how to fix it.

This code was extracted from a shipping .NET MAUI 10 app and has been through 5+ rounds of on-device polish. It fixes two unfixable MAUI Shell bugs on iOS:

1. **Transparent nav bar + large title + scroll-to-inline collapse** — 13 approaches exhausted within MAUI Shell (documented below). Root cause: MAUI Shell's `Translucent=true` + async content loading triggers an iOS UIKit-level content-offset jump.
2. **iOS 26 Liquid Glass tab bar morph animation** — MAUI's `SafeShellTabBarAppearanceTracker` calls `configureWithDefaultBackground()` + explicit `BackgroundColor`, which WWDC25 Session 284 explicitly forbids. MAUI PRs #32172/#32173 remain unmerged.

## Table of Contents

- [Architecture Overview](#architecture-overview)
- [File Reference](#file-reference)
- [Setup Guide](#setup-guide)
- [Navigation Facade (`Nav.GoToAsync`)](#navigation-facade)
- [Nav Bar Appearance: 3 Modes](#nav-bar-appearance-3-modes)
- [Large Title / Inline Title Seamless Switching](#large-title--inline-title-seamless-switching)
- [iOS 26 Liquid Glass Tab Bar](#ios-26-liquid-glass-tab-bar)
- [MAUI Page Lifecycle Events](#maui-page-lifecycle-events)
- [Push Notification Deep Linking](#push-notification-deep-linking)
- [Notification Service Extension Action Buttons](#notification-service-extension-action-buttons)
- [Cold Start Deep Link Issues and Fixes](#cold-start-deep-link-issues-and-fixes)
- [Interactive Pop Gesture Safety](#interactive-pop-gesture-safety)
- [Theme Propagation](#theme-propagation)
- [Toolbar Items (MAUI → Native UIBarButtonItem)](#toolbar-items)
- [iOS 18 and Below: Unfixed Issues](#ios-18-and-below-unfixed-issues)
- [Known Issues and Workarounds](#known-issues-and-workarounds)
- [Bugs Fixed (35+)](#bugs-fixed)
- [References](#references)

---

## Architecture Overview

```
.NET MAUI Window (all platforms)
 └ Window.Page = AppShell            (ghost on iOS — not rendered; routes + DI only)
        │
        ▼
      iOS: UIApplication KeyWindow
        └ RootViewController = NativeShellController : UITabBarController
             └ NativeNavController[0..N] : UINavigationController (one per tab)
                  ├─ PageViewController hosting a MAUI ContentPage
                  │    (obtained via page.ToUIViewController(mauiContext))
                  └─ (optionally) pure native UIViewControllers
                       (for pages where MAUI's view tree defeats UIKit heuristics)

      Android / Windows / MacCatalyst: unchanged — MAUI Shell renders AppShell
```

**Key insight: AppShell stays as `Window.Page` on iOS** but its `ShellRenderer` UIViewController is never visible. We keep it because:
- `Shell.Current` resolves (required by code that reads `Shell.Current.CurrentPage`)
- `Routing.RegisterRoute(...)` registrations remain the single source of truth for route → page mapping
- XAML hot reload still finds pages via the managed visual tree rooted at `Window.Page`

The `UIWindow.RootViewController` is replaced with our `NativeShellController` (`UITabBarController`) via the `FinishedLaunching` lifecycle event. A `WindowHandler.Mapper` override ensures subsequent `_window.Page = appShell` assignments in `App.OnStart` don't reset `RootViewController` back to AppShell's renderer.

---

## File Reference

### Cross-Platform (all platforms)

| File | Purpose |
|------|---------|
| `Navigation/Nav.cs` | Static `Nav.GoToAsync()` dispatcher — routes through `IosRouter` on iOS, `Shell.Current` elsewhere |
| `Navigation/INavigationRouter.cs` | Platform-abstracted navigation interface |
| `Navigation/ShellFacadeRouter.cs` | Default impl forwarding to `Shell.Current` (Android/Windows/Mac) |
| `Navigation/KnownRoutes.cs` | Canonical route-name → page-type map, registered with MAUI Shell |
| `PageInterfaces/ILargeTitlePage.cs` | Marker interface for pages wanting native large titles |
| `PageInterfaces/ITransparentNavBarPage.cs` | Marker interface for transparent nav bar pages |

### iOS-Only (`NativeShell/`)

| File | Purpose |
|------|---------|
| `NativeShellController.cs` | `UITabBarController` hosting tab roots; owns tab bar appearance + theme propagation |
| `NativeNavController.cs` | Per-tab `UINavigationController`; self-delegate for lifecycle + appearance; handles interactive-pop gesture safety |
| `IosRouter.cs` | Implements `INavigationRouter` for iOS — drives `NativeShellController` |
| `NativeShellDelegate.cs` | `UITabBarControllerDelegate` — haptics, same-tab-tap scroll-to-top, tab-switch lifecycle |
| `RouteParser.cs` | Pure parser: `//Tab/Seg?k=v` / `..` / `..?k=v` → `RouteOp[]` |
| `NavBarAppearanceApplier.cs` | Per-VC nav bar config — 3 modes × iOS 15–25 / iOS 26 Liquid Glass |
| `QueryAttributeApplier.cs` | Reflection loop for `[QueryProperty]` + `IQueryAttributable` |
| `LifecycleBridge.cs` | Cached reflection for internal `Page.SendNavigatedTo/From`; page parenting via reflection |
| `ToolbarItemHelper.cs` | MAUI `ToolbarItem` → native `UIBarButtonItem` (with glyph font resolution) |
| `IosRootVcInstaller.cs` | Lifecycle hook that plants `NativeShellController` as `UIWindow.RootViewController` |
| `NativeShellFeatureFlag.cs` | Runtime toggle for A/B fallback to MAUI Shell |
| `LargeTitleInlineFader.cs` | Scroll-driven custom TitleView for left-aligned inline title |
| `LargeTitleInlineFaderRegistry.cs` | VC ↔ fader pairing with `ConditionalWeakTable` |

---

## Setup Guide

### 1. Register the window content override (before any handlers)

In `MauiProgram.CreateMauiApp()`, at the very top:

```csharp
#if IOS
using YourApp.Platforms.iOS.NativeShell;
using Microsoft.Maui.LifecycleEvents;

public static MauiApp CreateMauiApp()
{
    // Must be called before any handlers run — appends to WindowHandler.Mapper
    // so that when App.OnStart assigns _window.Page = appShell, we immediately
    // re-assert our NativeShellController instead of letting MAUI reset
    // RootViewController back to AppShell's Shell renderer.
    IosRootVcInstaller.RegisterWindowContentOverride();
#endif

    var builder = MauiApp.CreateBuilder();
    // ... your builder config ...
```

### 2. Install the native shell on FinishedLaunching

```csharp
#if IOS
builder.ConfigureLifecycleEvents(events =>
{
    events.AddiOS(ios => ios.FinishedLaunching((app, launchOptions) =>
    {
        var uiWindow = app.ConnectedScenes
            .OfType<UIKit.UIWindowScene>()
            .FirstOrDefault()?.KeyWindow;
        if (uiWindow != null)
        {
            IosRootVcInstaller.Install(uiWindow);
        }
        return true;
    }));
});
#endif
```

### 3. Register the navigation router per-platform

```csharp
#if IOS
builder.Services.AddSingleton<INavigationRouter, IosRouter>();
#else
builder.Services.AddSingleton<INavigationRouter, ShellFacadeRouter>();
#endif
```

### 4. Guard MAUI's TitleView mapper on iOS

MAUI's default `PageHandler` mapper for the "Title" property sets a custom TitleView that blocks native large titles. Guard it:

```csharp
Microsoft.Maui.Handlers.PageHandler.Mapper.AppendToMapping("Title", (handler, view) =>
{
#if IOS
    if (NativeShellFeatureFlag.Enabled) return;
#endif
    // Your existing TitleView logic (if any)
});
```

### 5. Replace all `Shell.Current.GoToAsync` calls

Codemod every navigation call from:
```csharp
await Shell.Current.GoToAsync("StationPage?Name=...");
```
to:
```csharp
await Nav.GoToAsync("StationPage?Name=...");
```

`Nav.GoToAsync` is a drop-in replacement that routes through `IosRouter` on iOS and `Shell.Current` on all other platforms.

### 6. Create your `KnownRoutes` map

Register all routes in a shared map so both MAUI Shell and the iOS router can resolve them:

```csharp
public static class KnownRoutes
{
    public static readonly IReadOnlyDictionary<string, Type> Map = new Dictionary<string, Type>
    {
        ["SettingsPage"] = typeof(SettingsPage),
        ["DetailPage"] = typeof(DetailPage),
        // ... all your routes
    };

    public static void RegisterWithShell()
    {
        foreach (var (route, type) in Map)
            Routing.RegisterRoute(route, type);
    }
}
```

Call `KnownRoutes.RegisterWithShell()` from your `AppShell` constructor.

---

## Navigation Facade

The `Nav` class is a static facade that branches per-platform:

```csharp
public static class Nav
{
#if IOS
    private static INavigationRouter? _router;
    private static INavigationRouter Router =>
        _router ??= IPlatformApplication.Current!.Services
            .GetRequiredService<INavigationRouter>();
#endif

    public static Task GoToAsync(string route, bool animate = true)
    {
#if IOS
        return Router.GoToAsync(route, animate);
#else
        return Shell.Current.GoToAsync(route, animate);
#endif
    }

    // Also: GoToAsync with parameters, GoBackAsync, CurrentLocation, CurrentPage
}
```

On iOS, `IosRouter` parses the route string using `RouteParser`, resolves pages via `Routing.GetOrCreateContent` (re-using every `Routing.RegisterRoute` registration from AppShell), applies `[QueryProperty]` bindings via `QueryAttributeApplier`, then pushes/pops on the correct per-tab `NativeNavController`.

### Route parsing

`RouteParser` handles the subset of MAUI Shell route semantics:

| Route | Operations |
|-------|-----------|
| `//LiveTab/DetailPage?id=42` | SelectTab → PopToRoot → Push(DetailPage, {id=42}) |
| `SettingsPage?theme=dark` | Push(SettingsPage, {theme=dark}) |
| `..` / `../..` | Pop(1) / Pop(2) |
| `..?refresh=true` | Pop(1) → ApplyQueryToStackTop({refresh=true}) |

### Absolute routes — atomic SetViewControllers

Absolute routes (`//Tab/A/B`) are detected as `[SelectTab, PopToRoot, Push(A), Push(B)]`. Running them sequentially would cause a visible flicker (pop animates, then push animates). Instead, we build the final stack atomically and apply via `SetViewControllers` or `PushViewController` (see [Cold Start fixes](#cold-start-deep-link-issues-and-fixes) for why the choice matters).

---

## Nav Bar Appearance: 3 Modes

`NavBarAppearanceApplier` dispatches by page marker interface:

| Marker Interface | Mode | Visual |
|---|---|---|
| `ILargeTitlePage` | `TransparentLarge` | Transparent bar, Product Sans Bold 34pt large title, native UIKit collapse-on-scroll |
| `ITransparentNavBarPage` | `TransparentSmall` | Transparent bar, small inline title, Product Sans Bold 17pt |
| (none) | `Standard` | Opaque branded background, small inline title, Product Sans Bold 17pt |

### iOS version split

- **iOS 15–25:** explicit `ConfigureWithDefaultBackground()` / `ConfigureWithTransparentBackground()` + `BackgroundColor` to override the system defaults
- **iOS 26+:** clean-slate `new UINavigationBarAppearance()` — **NO** `ConfigureWith*` call. Per WWDC25 Session 284, avoid customization so Liquid Glass renders correctly. Only title attributes are set.

**Exception:** `TransparentSmall` mode uses `ConfigureWithTransparentBackground()` on ALL iOS versions (including 26). Without it, a default-initialized appearance on iOS 26 reports a system material background, causing `edgesForExtendedLayout` to refuse extending the VC's view under the bar.

Applied in `NativeNavController.WillShowViewController` before each push animation.

---

## Large Title / Inline Title Seamless Switching

This was the original motivation for the rewrite. MAUI Shell on iOS could not achieve:
1. Large title at rest (34pt, left-aligned)
2. Smooth scroll-driven collapse to inline title
3. No content offset jump when data loads asynchronously

### Why MAUI Shell fails

UIKit walks at most 2 levels deep inside the hosted VC's view hierarchy to find a trackable scroll view:
```
view → view.subviews[0] → subviews[0].subviews[0]
```

MAUI's wrapping structure is:
```
PageViewController.View
 └─ Microsoft.Maui.Platform.ContentView   (UIView)
      └─ MAUI layout root (StackLayout/RefreshView)
           └─ UICollectionView (MauiCollectionView2)
```

The scroll view is 3 levels deep — UIKit's tracker gives up and large-title collapse never works.

### How we fixed it

**Option 1 (for MAUI-hosted pages):**

Set `PrefersLargeTitles = true` **ONCE** in `NativeNavController`'s constructor. Never toggle it per-VC — this breaks UIKit's iOS 26 large-title state machine (the "title locked inline after backgrounding" bug, confirmed via Apple TN3106 + Forums #691257, #807331).

Per-page large/inline display is controlled via `NavigationItem.LargeTitleDisplayMode`:
- `Always` for `ILargeTitlePage` pages
- `Never` for everything else

**Option 2 (for pages where MAUI's wrapper nesting defeats UIKit):**

Build the page as a **fully native `UICollectionViewController`** subclass. Since `UICollectionViewController.view` IS the scroll view, every UIKit heuristic works out of the box — large title, transparent nav bar, and scroll-driven collapse all work natively.

### Left-aligned inline title (scroll-driven fade)

UIKit's default inline title is hardcoded centered. For a left-aligned inline title that cross-fades from invisible (large title showing) to opaque (collapsed):

1. `NavBarAppearanceApplier` installs a custom `TitleView` with a left-aligned `UILabel` (via `LargeTitleInlineFader.BuildTitleView`)
2. `LargeTitleInlineFaderRegistry` pairs the label with the scroll view once `WireContentScrollView` locates it
3. `LargeTitleInlineFader` observes `contentOffset` via KVO and drives the label's alpha: `progress = (y - threshold) / fadeDistance`

### Critical: PrefersLargeTitles ONCE, not per-VC

```csharp
// In NativeNavController constructor — set ONCE for the lifetime of the bar
NavigationBar.PrefersLargeTitles = true;

// In NavBarAppearanceApplier.Apply — control per-page via LargeTitleDisplayMode
vc.NavigationItem.LargeTitleDisplayMode = page is ILargeTitlePage
    ? UINavigationItemLargeTitleDisplayMode.Always
    : UINavigationItemLargeTitleDisplayMode.Never;
```

The `NativeStationViewController` (our native page example) uses per-`NavigationItem` appearance instead of per-bar:

```csharp
// Per Apple TN3106 iOS 15+ pattern — assigns to NavigationItem, not NavigationBar.
// UIKit consults the topmost item's appearance first, falling back to the bar's.
// This isolates the native VC from any leftover bar-level state from MAUI pages.
NavigationItem.StandardAppearance = transparent;
NavigationItem.ScrollEdgeAppearance = transparent;
NavigationItem.CompactAppearance = transparent;
```

---

## iOS 26 Liquid Glass Tab Bar

MAUI Shell's `SafeShellTabBarAppearanceTracker` explicitly violates WWDC25 Session 284 guidance by calling `configureWithDefaultBackground()` + setting explicit `BackgroundColor`. This causes an unwanted morph/expand animation on tab switches.

### The fix

In `NativeShellController.ApplyTabBarGlassAppearance()`:

```csharp
private void ApplyTabBarGlassAppearance()
{
    // Brand colour for selected tab tint
    TabBar.TintColor = UIColor.FromRGB(0xFF, 0x66, 0x63);

    if (!OperatingSystem.IsIOSVersionAtLeast(26)) return;

    var appearance = new UITabBarAppearance();
    // Do NOT call ConfigureWith* — per WWDC25 Session 284, a clean-slate appearance
    // lets Liquid Glass render without UIKit overlaying its own opaque background.
    appearance.BackgroundColor = UIColor.Clear;
    TabBar.StandardAppearance = appearance;
    TabBar.ScrollEdgeAppearance = appearance;
}
```

### Tab bar icons: Font glyphs, not PNGs

PNGs decode asynchronously, causing intermediate pixel changes behind the tab bar that trigger the glass compositor's morph animation. **Font glyphs render synchronously in one pass**, eliminating the morph entirely.

```csharp
private static UIImage RenderTabGlyph(string fontFamily, string glyph)
{
    var font = ResolveFontByAlias(fontFamily, size);
    var attrs = new UIStringAttributes { Font = font, ForegroundColor = UIColor.White };
    var ns = new NSString(glyph);
    using var renderer = new UIGraphicsImageRenderer(canvas);
    var image = renderer.CreateImage(_ => ns.DrawString(CGPoint.Empty, attrs));
    return image.ImageWithRenderingMode(UIImageRenderingMode.AlwaysTemplate);
}
```

### Minimize-on-scroll (iOS 26+)

For specific tabs (e.g., a fleet dashboard with lots of scrolling):

```csharp
internal void SetFleetMinimiseBehaviour(bool minimise)
{
    if (!OperatingSystem.IsIOSVersionAtLeast(26)) return;
    TabBarMinimizeBehavior = minimise
        ? UITabBarMinimizeBehavior.OnScrollDown
        : UITabBarMinimizeBehavior.Never;
}
```

---

## MAUI Page Lifecycle Events

When you replace MAUI Shell, lifecycle events stop firing automatically. You must fire them manually:

| MAUI Event | Accessibility | How to fire |
|---|---|---|
| `OnAppearing()` | `Page.SendAppearing()` — **public** | Call from `NativeNavController.ViewDidAppear` (tab switch) and `DidShowViewController` (push/pop) |
| `OnDisappearing()` | `Page.SendDisappearing()` — **public** | Same hooks as above |
| `OnNavigatedTo(args)` | `Page.SendNavigatedTo` — **internal** | Cached reflection via `LifecycleBridge.SendNavigatedTo` |
| `OnNavigatedFrom(args)` | `Page.SendNavigatedFrom` — **internal** | Cached reflection via `LifecycleBridge.SendNavigatedFrom` |

### Critical: Page Parenting

MAUI-hosted pages **must be parented to `Shell.Current`** before `page.ToUIViewController(mauiContext)` is called. Without this, `Page.SendAppearing()` silently early-returns at its `FindParentOfType<IWindow>() == null` guard — `_hasAppeared` stays false, internal layout invalidation never fires, and CollectionView bindings show empty until pull-to-refresh.

```csharp
// LifecycleBridge.ParentPageToShell uses reflection on the internal Element.Parent setter
public static void ParentPageToShell(Page page)
{
    if (page.Parent != null) return;  // already parented
    var shell = Shell.Current;
    if (shell == null) return;
    // _elementParent is a cached PropertyInfo for Element.Parent
    _elementParent.SetValue(page, shell);
}
```

Called from:
- `NativeShellController.BuildTab` (tab roots)
- `NativeNavController.PushPageAsync` / `PresentModalAsync` (normal push + modal)
- `IosRouter.ExecuteAbsoluteRoute` (atomic SetViewControllers path)

### Guard by VC reference, not Page reference

Singleton-registered pages (tabs) reuse the same `Page` instance across pushes. `ToUIViewController` always produces a fresh `UIViewController`. Track `_lastShownViewController` (VC reference) to detect "did the visible thing change" — using `_lastShownPage` (Page reference) would silently skip lifecycle on revisit.

---

## Push Notification Deep Linking

Notification taps → route extraction → `Nav.GoToAsync`:

```csharp
// In AppDelegate.DidReceiveNotificationResponse:
[Export("userNotificationCenter:didReceiveNotificationResponse:withCompletionHandler:")]
public void DidReceiveNotificationResponse(UNUserNotificationCenter center,
    UNNotificationResponse response, Action completionHandler)
{
    var userInfo = response.Notification.Request.Content.UserInfo;
    var data = ExtractDataFromUserInfo(userInfo);

    data.TryGetValue("type", out var notificationType);

    if (notificationType == "detail" && data.TryGetValue("id", out var id))
    {
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            await Nav.GoToAsync($"//LiveTab/DetailPage?Id={Uri.EscapeDataString(id)}");
        });
    }
    else if (notificationType == "alert")
    {
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            await Nav.GoToAsync("//LiveTab/AlertPage");
        });
    }
    // ... other notification types

    completionHandler();
}
```

The `IosRouter` handles these absolute routes atomically — selecting the tab, building the final nav stack, and applying it in one operation. See [Cold Start fixes](#cold-start-deep-link-issues-and-fixes) for the complications.

---

## Notification Service Extension Action Buttons

iOS Notification Service Extensions can add dynamic action buttons. When the user taps one, `AppDelegate.DidReceiveNotificationResponse` receives a custom `actionIdentifier`:

```csharp
// In the Notification Service Extension (Swift):
// NotificationService.swift parses the push payload and creates per-item actions:
//   UNNotificationAction(identifier: "view_item_\(itemName)", title: "View \(itemName)")

// In AppDelegate:
var actionIdentifier = response.ActionIdentifier?.ToString() ?? string.Empty;
if (actionIdentifier.StartsWith("view_item_", StringComparison.Ordinal))
{
    var itemName = actionIdentifier.Substring("view_item_".Length);
    MainThread.BeginInvokeOnMainThread(async () =>
    {
        await Nav.GoToAsync(
            $"//LiveTab/DetailPage?Name={Uri.EscapeDataString(itemName)}");
    });
    completionHandler();
    return;
}
```

The same `Nav.GoToAsync` path handles this — whether it's a MAUI page or a native `UIViewController`, the `IosRouter` resolves it from the `KnownRoutes` map (or short-circuits to a native VC for specific routes).

---

## Cold Start Deep Link Issues and Fixes

Cold-launch notification deep linking was the hardest problem. Here's what we learned:

### Problem 1: Shell not ready when notification fires

`AppDelegate.DidReceiveNotificationResponse` can fire before `App.OnStart` finishes assigning AppShell as `Window.Page`. The native shell may not be installed yet.

**Fix: Pending route queue**

```csharp
// In IosRouter.GoToCoreAsync:
if (shell == null || shell.View?.Window == null || !shell.IsViewLoaded)
{
    lock (_pendingLock)
        _pendingRoutes.Add((route, parameters, animate));
    return;
}
```

Drained from `NativeShellController.ViewDidAppear` (first-time only) with a 300ms delay to let the UIKit cascade settle.

### Problem 2: Target tab not laid out

Even when the shell is laid out, the target tab's `NativeNavController` may not be window-attached — only the selected tab gets its first layout pass immediately.

**Fix: Per-tab readiness gate + per-tab drain**

```csharp
// In IosRouter — also check target nav
var targetNav = shell.NavForRoute(selectTab.TabRoute);
if (targetNav?.View?.Window == null || !targetNav.IsViewLoaded)
{
    lock (_pendingLock) _pendingRoutes.Add((route, parameters, animate));
    // Kick the tab to trigger its ViewDidAppear → drain
    shell.SelectedIndex = (nint)shell.IndexForRoute(selectTab.TabRoute);
    return;
}
```

Each `NativeNavController.ViewDidAppear` (first-time) also drains pending routes.

### Problem 3: iOS 26 SetViewControllers zero-frame regression

On iOS 26, `SetViewControllers(_:animated:true)` during the cold-launch UIKit cascade bakes a `CGRect.zero` frame into the push animation's CATransaction snapshot, leaving the new top VC's content view permanently zero-sized.

**Fix: Use `PushViewController` for simple pushes**

```csharp
// Detect "simple push" case: existing stack is a prefix and we're adding one VC
bool canUsePush = finalStack.Count == existingVcs.Length + 1
    && finalStack.Take(existingVcs.Length).SequenceEqual(existingVcs);

if (canUsePush && desiredTop != null)
{
    targetNav.PushViewController(desiredTop, animate);

    // Escape iOS 26's animation context for the layout pass
    var coord = desiredTop.GetTransitionCoordinator();
    if (coord != null)
    {
        coord.AnimateAlongsideTransition(_ =>
        {
            UIView.PerformWithoutAnimation(() =>
            {
                desiredTop.View?.SetNeedsLayout();
                desiredTop.View?.LayoutIfNeeded();
            });
        }, completion: null);
    }
}
```

`PushViewController` goes through a different UIKit internal path that doesn't trigger the zero-frame regression. `PerformWithoutAnimation { LayoutIfNeeded }` inside the coordinator's animate block runs the layout outside the CATransaction so the view gets real bounds.

### Problem 4: Navigation bar not loading on cold-launch pages

Even after the page renders, `FireLifecycleForTop` (called after `SetViewControllers`/`PushViewController`) must handle both MAUI pages and native VCs:

```csharp
internal void FireLifecycleForTop()
{
    var top = TopViewController;
    if (top == null) return;

    // Native-VC path — re-apply chrome since SetViewControllers doesn't trigger
    // DidShowViewController for VCs added via that path
    if (_nativeVcs.Contains(top))
    {
        if (NavigationBarHidden) SetNavigationBarHidden(false, false);
        if (top is INativeChromeProvider provider) provider.ApplyChrome();
        return;
    }

    // MAUI page path — apply nav bar + toolbar + fire lifecycle
    if (!_pageByVc.TryGetValue(top, out var page)) return;
    NavBarAppearanceApplier.Apply(top, page);
    ToolbarItemHelper.Apply(top, page);
    page.SendAppearing();
    LifecycleBridge.SendNavigatedTo(page, previous: null);
}
```

### Problem 5: DI-resolved pages blank via `Routing.GetOrCreateContent`

`Routing.GetOrCreateContent("RouteName", services)` does NOT reliably populate the page's DI-injected BindingContext in all paths. Pages rendered blank when navigated to via notification deep link.

**Fix: DI shortcuts for problematic pages**

```csharp
if (string.Equals(push.Route, "DetailPage", StringComparison.Ordinal))
{
    var diPage = _services.GetRequiredService<DetailPage>();
    QueryAttributeApplier.Apply(diPage, push.Query, parameters);
    LifecycleBridge.ParentPageToShell(diPage);
    var diVc = diPage.ToUIViewController(mauiContext);
    _ = diVc.View; // Force viewDidLoad BEFORE SetViewControllers
    targetNav.TrackPage(diVc, diPage);
    finalStack.Add(diVc);
}
```

The `_ = diVc.View` is critical — UIKit defers `viewDidLoad` until `.view` is first accessed. Forcing it before navigation ensures MAUI's `PageHandler` has populated `NavigationItem.Title`, `RightBarButtonItems`, etc.

### Problem 6: MAUI `IsVisible` binding first-measure bug (dotnet/maui#27935)

On iOS, controls whose `IsVisible` binding evaluates `false` at the first layout pass are permanently zero-sized, even after the binding flips to `true`. This affects pages that start with a loading state (content panel hidden).

**Fix: Force measure invalidation after data arrives**

```csharp
private static void ForceMeasureInvalidation(Page page)
{
    ((IView)page).InvalidateMeasure();

    if (page is IVisualTreeElement vte)
    {
        foreach (var descendant in vte.GetVisualTreeDescendants())
        {
            if (descendant is VisualElement ve)
                ((IView)ve).InvalidateMeasure();
        }
    }

    if (page.Handler is IPlatformViewHandler pvh)
    {
        pvh.PlatformView?.SetNeedsLayout();
        pvh.PlatformView?.LayoutIfNeeded();
    }
}
```

---

## Interactive Pop Gesture Safety

UIKit fires `WillShowViewController(target)` at interactive-pop gesture-begin but NOT a second fire on cancel. Previously: target's chrome stuck to the still-current page.

**Fix: Defer-until-commit pattern**

```csharp
public void WillShowViewController(UINavigationController nc,
    UIViewController vc, bool animated)
{
    var tc = vc.GetTransitionCoordinator();

    // For INTERACTIVE gestures, defer chrome application until commit
    if (tc != null && tc.InitiallyInteractive)
    {
        var capturedDest = vc;
        tc.NotifyWhenInteractionChanges(ctx =>
        {
            if (!ctx.IsCancelled)
                ApplyChromeFor(capturedDest, animated: false);
            // Cancel = no change needed; UIKit snaps back naturally
        });
        return;
    }

    // Non-interactive: apply immediately (programmatic push/pop, back-button tap)
    ApplyChromeFor(vc, animated);
}
```

Also:
- `InteractivePopGestureRecognizer.Delegate` blocks the gesture at root (`ShouldBegin => ViewControllers.Length > 1`) to prevent gesture-state-machine desync
- `DidShowViewController` unconditionally re-applies chrome as belt-and-suspenders

---

## Theme Propagation

MAUI's `AppThemeBinding` only re-evaluates when `IApplication.ThemeChanged()` is called. MAUI's default `PageViewController` calls this in its `TraitCollectionDidChange` — our custom shell replaces that hierarchy, so we must call it ourselves.

```csharp
// In NativeShellController:
private void ApplyThemeChangeAcrossTabs()
{
    if (Application.Current is IApplication app)
    {
        app.UpdateUserInterfaceStyle();
        app.ThemeChanged();
    }

    // Re-apply nav bar appearances — iOS caches UIColor.FromDynamicProvider
    // values inside UINavigationBarAppearance at assignment time
    foreach (var vc in ViewControllers ?? Array.Empty<UIViewController>())
    {
        if (vc is NativeNavController nav)
            nav.ReapplyAppearance();
    }
}
```

Triggered from:
- `RequestedThemeChanged` event (programmatic toggle)
- `TraitCollectionDidChange` override (system Settings → Display toggle)

### Dynamic brand colors

Use `UIColor.FromDynamicProvider` so colors auto-adapt:

```csharp
public static readonly UIColor BrandBackground =
    UIColor.FromDynamicProvider(trait =>
        trait.UserInterfaceStyle == UIUserInterfaceStyle.Dark
            ? UIColor.Black
            : UIColor.FromRGB(4, 27, 58));
```

---

## Toolbar Items

MAUI's `PageHandler` on iOS does NOT translate `ContentPage.ToolbarItems` into native `UIBarButtonItem`s — only `NavigationRenderer.ParentingViewController.UpdateToolbarItems()` handles it, and we bypass that path.

`ToolbarItemHelper.Apply` translates:
- `FileImageSource` → `UIImage.FromBundle`
- `FontImageSource` → rendered glyph via `UIGraphicsImageRenderer`
- Dynamic updates via `PropertyChanged` observer on each `ToolbarItem`

### Font alias resolution

MAUI registers fonts under aliases like `"FluentUI"` but `UIFont.FromName` needs the iOS PostScript name (`"FluentSystemIcons-Regular"`). `ToolbarItemHelper.ResolveUIFont` tries MAUI's `IFontManager.GetFont` first, then falls back to a hardcoded switch:

```csharp
var postScriptName = fontFamily switch
{
    "FluentUI" => "FluentSystemIcons-Regular",
    "FluentUIFilled" => "FluentSystemIcons-Filled",
    "AppIcons" => "MaterialSymbolsFill",
    _ => fontFamily,
};
```

### iOS 26: Split glass capsules

On iOS 26, adjacent bar button items merge into one shared Liquid Glass capsule. To keep them separate:

```csharp
if (OperatingSystem.IsIOSVersionAtLeast(26))
{
    // Try HidesSharedBackground (newer bindings) or SharesBackground (older)
    var hides = item.GetType().GetProperty("HidesSharedBackground");
    if (hides != null) hides.SetValue(item, true);
}
```

---

## iOS 18 and Below: Unfixed Issues

These issues have been identified on iOS 18 but haven't been fixed yet (only tested and polished on iOS 26 so far). The fixes are outlined below — they're straightforward, just not implemented yet:

### 1. Secondary toolbar items rendered as inline text (not overflow menu)

On MAUI Shell, `ToolbarItem` entries with `Order="Secondary"` are grouped into a three-dot overflow menu (`UIMenu`). Our `ToolbarItemHelper` currently puts **all** toolbar items — primary and secondary — directly into `UINavigationItem.RightBarButtonItems`. On pages with multiple secondary items, this produces a row of truncated text labels crammed into the nav bar:

![iOS 18 toolbar overflow broken](https://github.com/user-attachments/assets/placeholder)
*Secondary items "Pause tracking", "Notification history", "Status" all rendered as text*

**What needs fixing:** In `ToolbarItemHelper.Apply`, filter `page.ToolbarItems` by `Order`. Primary items become `UIBarButtonItem`s as today. Secondary items should be collected into a `UIMenu` attached to a single ellipsis (`...`) `UIBarButtonItem`:

```csharp
// Sketch of the fix:
var primary = toolbarItems.Where(t => t.Order == ToolbarItemOrder.Primary).ToList();
var secondary = toolbarItems.Where(t => t.Order == ToolbarItemOrder.Secondary).ToList();

// Build primary items as UIBarButtonItems (existing logic)
// ...

// Build secondary items as a UIMenu on a single "more" button
if (secondary.Count > 0)
{
    var actions = secondary.Select(t => UIAction.Create(t.Text, null, _ => Activate(t))).ToArray();
    var menu = UIMenu.Create(actions);
    var moreButton = new UIBarButtonItem(UIImage.GetSystemImage("ellipsis.circle"), menu);
    barButtons.Add(moreButton);
}
```

### 2. Nav bar fully transparent on Standard-mode pages

On iOS 18, some pages that should have an **opaque branded nav bar** (the `Standard` appearance mode) render with a fully transparent nav bar instead. This makes white nav bar button text invisible when scrolling over light page content.

**Likely cause:** The `NavBarAppearanceApplier.Standard` case uses `ConfigureWithDefaultBackground()` on iOS 15–25 plus `BrandBackground`, which should produce an opaque bar. However, if a previous page set a transparent appearance and the appearance assignment didn't fully propagate (iOS 18's appearance caching is more aggressive than iOS 26's), the bar stays transparent. Possible fixes:
- Force `nav.Translucent = false` in Standard mode on iOS < 26
- Explicitly call `nav.SetNeedsLayout()` after appearance assignment
- Use per-`NavigationItem` appearance slots instead of per-bar slots (the Apple TN3106 pattern already used for `TransparentLarge`)

### 3. Tab bar inconsistently transparent/translucent

On iOS 18, the tab bar alternates between transparent, translucent, and opaque states across tab switches. The `ApplyTabBarGlassAppearance` method targets iOS 26's Liquid Glass — on iOS 18, the clean-slate appearance (no `ConfigureWith*`) produces unpredictable results because pre-iOS-26 UIKit expects one of the `ConfigureWith*` calls to set up its internal blur/tint state.

**Likely fix:** In `ApplyTabBarGlassAppearance`, use `ConfigureWithDefaultBackground()` (or `ConfigureWithOpaqueBackground()`) on iOS < 26:

```csharp
private void ApplyTabBarGlassAppearance()
{
    TabBar.TintColor = UIColor.FromRGB(0xFF, 0x66, 0x63);

    var appearance = new UITabBarAppearance();
    if (OperatingSystem.IsIOSVersionAtLeast(26))
    {
        // Clean-slate for Liquid Glass
        appearance.BackgroundColor = UIColor.Clear;
    }
    else
    {
        // Pre-iOS 26 needs explicit configuration
        appearance.ConfigureWithDefaultBackground();
        appearance.BackgroundColor = NavBarAppearanceApplier.BrandBackground;
    }
    TabBar.StandardAppearance = appearance;
    TabBar.ScrollEdgeAppearance = appearance;
}
```

### Summary

| Issue | iOS 26 | iOS 18 | Effort to fix |
|-------|--------|--------|---------------|
| Secondary toolbar items as inline text | Works (glass capsules) | Broken (text row) | Medium — build UIMenu for secondary items |
| Nav bar transparent on opaque pages | Works | Broken intermittently | Low–Medium — force appearance or use per-item slots |
| Tab bar inconsistent appearance | Works (Liquid Glass) | Broken (random transparency) | Low — add ConfigureWith* for pre-26 |

These are all fixable — they just haven't been done yet since the app currently targets iOS 26. If you need pre-26 support, the fixes above should get you there.

---

## Known Issues and Workarounds

| Issue | Workaround |
|-------|-----------|
| `SendNavigatedTo`/`SendNavigatedFrom` are internal | `LifecycleBridge` uses cached reflection — graceful fallback to no-op on signature change |
| AOT trimming may strip `NavigatedToEventArgs` | Keep `UseInterpreter=True` in Release builds |
| `Routing.GetOrCreateContent` doesn't always populate BindingContext | DI shortcuts for affected pages |
| iOS 26 `SetViewControllers` zero-frame regression | Use `PushViewController` for simple pushes |
| UIKit's TitleView suppresses large title when always installed | Only install TitleView after scroll threshold (via `LargeTitleInlineFader`) |
| `UIView.AnimateNotify` with `Repeat` no-ops when view isn't window-attached | Use `CABasicAnimation` on `Layer.Opacity` instead |
| `PrefersLargeTitles` toggling per-VC breaks iOS 26 state machine | Set it ONCE in constructor; use `LargeTitleDisplayMode` per-page |

---

## Bugs Fixed

Over 35 distinct bugs were identified and fixed across 5 rounds of on-device testing:

### Infrastructure
1. Shell replacement not firing MAUI lifecycle → `LifecycleBridge` reflection
2. Pages show empty until force-refresh → `ParentPageToShell` page parenting
3. System theme toggle doesn't propagate → `IApplication.ThemeChanged()` in `TraitCollectionDidChange`
4. Toolbar icons render as `?` → `IFontManager` + PostScript fallback
5. Revisit skips `SendAppearing` → Track by VC reference, not Page reference
6. Cross-VC handler leak → `_protectedRootPages` set
7. Interactive swipe-back corruption (3 variants) → Defer-until-commit pattern

### Navigation
8. Cold-launch routes dropped → Pending route queue + per-tab drain
9. Target tab not window-attached → Per-tab readiness gate
10. iOS 26 SetViewControllers zero-frame → PushViewController + PerformWithoutAnimation
11. DI-resolved pages blank → DI shortcuts bypassing `Routing.GetOrCreateContent`
12. `viewDidLoad` deferred → `_ = diVc.View` force-load
13. Auth not ready on cold launch → Pre-init poll loop

### Appearance
14. Large title locked inline after background → `PrefersLargeTitles` once, not per-VC
15. Nav bar black after returning from detail page → `BuildNavBar` in every `ViewWillAppear`
16. LIVE pulse animation not ticking → `CABasicAnimation` instead of `UIView.AnimateNotify`
17. Inline title under back button → Positioning offset
18. iOS 26 Liquid Glass tab bar morph → Clean-slate appearance, font glyph icons

### Content
19. Formation images compressed → Horizontal `UIScrollView` wrapping `UIStackView`
20. Card text wrapping → Font tier reduction (MAUI Border renders stroke half-outside vs native inside)
21. Cancellation/delay text overlap → Vertical `UIStackView` with hidden-subview auto-collapse
22. Duplicate-identifier crash → Composite identity + `GetHashCode` fallback
23. Empty state stuck at top → Center anchor on `SafeAreaLayoutGuide`

---

## References

- [WWDC25 Session 284](https://developer.apple.com/wwdc25/284) — Build a UIKit app with the new design (Liquid Glass guidance)
- [WWDC25 Session 219](https://developer.apple.com/wwdc25/219) — Meet Liquid Glass
- [Apple TN3106](https://developer.apple.com/technotes/tn3106) — Customizing UINavigationBar appearance (per-item vs per-bar)
- [Apple Dev Forums #691257](https://developer.apple.com/forums/thread/691257) — iOS 15 nav appearance + per-NavigationItem recommendation
- [Apple Dev Forums #807331](https://developer.apple.com/forums/thread/807331) — iOS 26.1 largeTitle disappears with backgroundColor
- [darjeelingsteve.com](https://darjeelingsteve.com) — Fixing UINavigationController Push Animation Layout Issues on iOS 26
- [Donny Wals](https://donnywals.com) — Opting your app out of Liquid Glass with Xcode 26
- [dotnet/maui#9053](https://github.com/dotnet/maui/issues/9053) — iOS large titles behave incorrectly
- [dotnet/maui#32838](https://github.com/dotnet/maui/issues/32838) — Big Titles + Translucent Shell
- [dotnet/maui#27935](https://github.com/dotnet/maui/issues/27935) — iOS IsVisible first-measure permanent zero-size
- [dotnet/maui#32506](https://github.com/dotnet/maui/issues/32506) — iOS 26 Liquid Glass tab bar morph
- [dotnet/maui#11281](https://github.com/dotnet/maui/issues/11281) — SendAppearing not fired in native embedding

## License

MIT — use this however you like. If it helps you ship a MAUI app on iOS, that's all we ask.
