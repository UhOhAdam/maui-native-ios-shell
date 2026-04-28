using CoreGraphics;
using Foundation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Platform;
using UIKit;

namespace MauiNativeShell.Platforms.iOS.NativeShell;

/// <summary>
/// Custom native iOS shell: a UITabBarController that hosts tab roots as MAUI
/// ContentPages resolved from DI and wrapped in NativeNavControllers.
///
/// Customize BuildTabs() to add your own tabs.
/// </summary>
internal sealed class NativeShellController : UITabBarController
{
    private readonly IMauiContext _mauiContext;
    private readonly IServiceProvider _services;

    // Define your tab route names to match your AppShell.xaml ShellContent Route values
    public const string HomeRoute = "HomePage";
    public const string LiveRoute = "LivePage";
    public const string AccountRoute = "AccountPage";

    private NativeNavController? _homeNav;
    private NativeNavController? _liveNav;
    private NativeNavController? _accountNav;

    public NativeShellController(IMauiContext mauiContext, IServiceProvider services)
    {
        _mauiContext = mauiContext;
        _services = services;

        BuildTabs();

        Delegate = new NativeShellDelegate();

        if (Microsoft.Maui.Controls.Application.Current is { } app)
        {
            app.RequestedThemeChanged += OnAppThemeChanged;
        }

        ApplyTabBarGlassAppearance();
    }

    /// <summary>
    /// iOS 26 Liquid Glass tab bar appearance. Clean-slate appearance (no ConfigureWith*)
    /// lets Liquid Glass render without UIKit overlaying its own opaque background.
    /// </summary>
    private void ApplyTabBarGlassAppearance()
    {
        // Customize: your brand colour for the selected tab tint
        TabBar.TintColor = UIColor.FromRGB(0xFF, 0x66, 0x63);

        if (!OperatingSystem.IsIOSVersionAtLeast(26)) return;

        var appearance = new UITabBarAppearance();
        // Do NOT call ConfigureWith* — per WWDC25 Session 284
        appearance.BackgroundColor = UIColor.Clear;
        TabBar.StandardAppearance = appearance;
        TabBar.ScrollEdgeAppearance = appearance;
    }

    /// <summary>
    /// Toggle iOS 26 tab-bar minimise-on-scroll. Call from specific tabs' OnAppearing/OnDisappearing.
    /// </summary>
    internal void SetMinimiseBehaviour(bool minimise)
    {
        if (!OperatingSystem.IsIOSVersionAtLeast(26)) return;
        TabBarMinimizeBehavior = minimise
            ? UITabBarMinimizeBehavior.OnScrollDown
            : UITabBarMinimizeBehavior.Never;
    }

    private void OnAppThemeChanged(object? sender, Microsoft.Maui.Controls.AppThemeChangedEventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(ApplyThemeChangeAcrossTabs);
    }

#pragma warning disable CA1422
    public override void TraitCollectionDidChange(UITraitCollection? previousTraitCollection)
    {
        base.TraitCollectionDidChange(previousTraitCollection);
        if (previousTraitCollection?.UserInterfaceStyle != TraitCollection?.UserInterfaceStyle)
        {
            MainThread.BeginInvokeOnMainThread(ApplyThemeChangeAcrossTabs);
        }
    }
#pragma warning restore CA1422

    /// <summary>
    /// Propagate theme changes through MAUI's AppThemeBinding system. Without this,
    /// AppThemeBinding expressions on hosted pages never re-evaluate because MAUI's
    /// default PageViewController calls IApplication.ThemeChanged() in its
    /// TraitCollectionDidChange — our custom shell replaces that hierarchy.
    /// </summary>
    private void ApplyThemeChangeAcrossTabs()
    {
        if (Microsoft.Maui.Controls.Application.Current is Microsoft.Maui.IApplication app)
        {
            try
            {
                app.UpdateUserInterfaceStyle();
                app.ThemeChanged();
            }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[NativeShellController] IApplication theme propagation failed: {ex.Message}");
            }
        }

        if (View != null)
        {
            View.BackgroundColor = NavBarAppearanceApplier.BrandBackground;
            View.SetNeedsLayout();
        }

        foreach (var vc in ViewControllers ?? Array.Empty<UIViewController>())
        {
            if (vc is NativeNavController nav) nav.ReapplyAppearance();
        }
    }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = NavBarAppearanceApplier.BrandBackground;
    }

    private bool _firstViewDidAppearFired;

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
        if (_firstViewDidAppearFired) return;
        _firstViewDidAppearFired = true;
        _ = Task.Delay(TimeSpan.FromMilliseconds(300)).ContinueWith(_ =>
        {
            MainThread.BeginInvokeOnMainThread(IosRouter.DrainPendingRoutes);
        }, TaskScheduler.Default);
    }

    public override UIStatusBarStyle PreferredStatusBarStyle() => UIStatusBarStyle.LightContent;
    public override UIViewController ChildViewControllerForStatusBarStyle() => null!;

    /// <summary>
    /// Build your tabs here. Customize with your own pages and icons.
    /// For font glyph tab icons (recommended for iOS 26 — PNGs cause Liquid Glass morph):
    ///   var image = RenderTabGlyph("FluentUI", "");
    /// For PNG tab icons:
    ///   var image = UIImage.FromBundle("icon_name");
    /// </summary>
    private void BuildTabs()
    {
        // EXAMPLE — replace with your own pages:
        // _homeNav = BuildTab<HomePage>(HomeRoute, "Home", 0);
        // _liveNav = BuildTab<LivePage>(LiveRoute, "Live", 1);
        // _accountNav = BuildTab<AccountPage>(AccountRoute, "Account", 2);

        // var tabs = new List<UIViewController> { _homeNav, _liveNav, _accountNav };
        // ViewControllers = tabs.ToArray();

        // PLACEHOLDER: uncomment and customize the above
        ViewControllers = Array.Empty<UIViewController>();
    }

    /// <summary>
    /// Build a tab with a MAUI ContentPage resolved from DI. The page is wrapped in a
    /// NativeNavController and parented to Shell.Current before platform view creation.
    /// </summary>
    internal NativeNavController BuildTab<TPage>(string route, string title, int tag,
        UIImage? icon = null, UIImage? selectedIcon = null)
        where TPage : Page
    {
        var page = _services.GetRequiredService<TPage>();
        LifecycleBridge.ParentPageToShell(page);
        var vc = page.ToUIViewController(_mauiContext);
        var nav = new NativeNavController(vc, page);
        nav.TabBarItem = new UITabBarItem(title, icon ?? new UIImage(), selectedIcon) { Tag = tag };
        return nav;
    }

    internal NativeNavController? CurrentNav => SelectedViewController as NativeNavController;

    internal NativeNavController? NavForRoute(string tabRoute) => tabRoute switch
    {
        HomeRoute => _homeNav,
        LiveRoute => _liveNav,
        AccountRoute => _accountNav,
        _ => null,
    };

    internal int? IndexForRoute(string tabRoute)
    {
        var nav = NavForRoute(tabRoute);
        if (nav == null || ViewControllers == null) return null;
        for (int i = 0; i < ViewControllers.Length; i++)
            if (ReferenceEquals(ViewControllers[i], nav)) return i;
        return null;
    }

    /// <summary>
    /// Render a font glyph as a template-mode UIImage for UITabBarItem.
    /// Font glyphs render synchronously — unlike PNGs which decode asynchronously
    /// and cause the iOS 26 Liquid Glass morph animation.
    /// </summary>
    internal static UIImage RenderTabGlyph(string fontFamily, string glyph, float size = 26f)
    {
        if (string.IsNullOrEmpty(glyph)) return new UIImage();

        var font = ResolveFontByAlias(fontFamily, size) ?? UIFont.SystemFontOfSize(size);
        var attrs = new UIStringAttributes { Font = font, ForegroundColor = UIColor.White };
        var ns = new NSString(glyph);
        var textSize = ns.GetSizeUsingAttributes(attrs);
        var canvas = new CGSize(
            Math.Ceiling((double)textSize.Width),
            Math.Ceiling((double)textSize.Height));
        if (canvas.Width <= 0 || canvas.Height <= 0) return new UIImage();

        using var renderer = new UIGraphicsImageRenderer(canvas);
        var image = renderer.CreateImage(_ => ns.DrawString(CGPoint.Empty, attrs));
        return image.ImageWithRenderingMode(UIImageRenderingMode.AlwaysTemplate);
    }

    private static UIFont? ResolveFontByAlias(string alias, nfloat size)
    {
        try
        {
            var fontManager = IPlatformApplication.Current?.Services?.GetService<IFontManager>();
            if (fontManager != null)
            {
                var f = fontManager.GetFont(Microsoft.Maui.Font.OfSize(alias, size));
                if (f != null) return f;
            }
        }
        catch { }

        // Customize for your font aliases
        var postScriptName = alias switch
        {
            "FluentUI" => "FluentSystemIcons-Regular",
            "FluentUIFilled" => "FluentSystemIcons-Filled",
            _ => alias,
        };
        return UIFont.FromName(postScriptName, size);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (Microsoft.Maui.Controls.Application.Current is { } app)
                app.RequestedThemeChanged -= OnAppThemeChanged;
        }
        base.Dispose(disposing);
    }
}
