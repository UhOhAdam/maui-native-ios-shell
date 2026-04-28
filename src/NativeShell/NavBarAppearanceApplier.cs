using Microsoft.Maui.Controls;
using UIKit;

namespace MauiNativeShell.Platforms.iOS.NativeShell;

/// <summary>
/// Per-UIViewController nav bar appearance applier. Three modes dispatched by
/// page marker interface:
///   - ILargeTitlePage → TransparentLarge
///   - ITransparentNavBarPage → TransparentSmall
///   - otherwise → Standard
///
/// iOS version split:
///   - iOS 15–25: explicit ConfigureWithDefaultBackground / ConfigureWithTransparentBackground
///   - iOS 26+: clean-slate appearance (no ConfigureWith*) so Liquid Glass defaults through
///
/// Theme: background colors use UIColor.FromDynamicProvider so iOS auto-adapts.
/// </summary>
internal static class NavBarAppearanceApplier
{
    /// <summary>
    /// Dynamic brand background. Customize these colors for your app.
    /// </summary>
    public static readonly UIColor BrandBackground =
        UIColor.FromDynamicProvider(trait =>
            trait.UserInterfaceStyle == UIUserInterfaceStyle.Dark
                ? UIColor.Black
                : UIColor.FromRGB(4, 27, 58)); // Your brand color

    public enum AppearanceMode { Standard, TransparentLarge, TransparentSmall }

    public static AppearanceMode DetermineMode(Page page) => page switch
    {
        MauiNativeShell.Pages.ILargeTitlePage => AppearanceMode.TransparentLarge,
        MauiNativeShell.Pages.ITransparentNavBarPage => AppearanceMode.TransparentSmall,
        _ => AppearanceMode.Standard,
    };

    public static void Apply(UIViewController vc, Page page)
    {
        var nav = vc.NavigationController?.NavigationBar;
        if (nav == null) return;

        var mode = DetermineMode(page);
        var onIos26 = OperatingSystem.IsIOSVersionAtLeast(26);

        // Customize these fonts for your app
        var titleFont = UIFont.BoldSystemFontOfSize(17);
        var titleAttrs = new UIStringAttributes
        {
            ForegroundColor = UIColor.White,
            Font = titleFont
        };

        switch (mode)
        {
            case AppearanceMode.Standard:
            {
                var opaque = new UINavigationBarAppearance();
                if (!onIos26) opaque.ConfigureWithDefaultBackground();
                opaque.BackgroundColor = BrandBackground;
                opaque.ShadowColor = UIColor.Clear;
                opaque.TitleTextAttributes = titleAttrs;
                AssignAllSlots(nav, opaque);

                vc.NavigationItem.LargeTitleDisplayMode = UINavigationItemLargeTitleDisplayMode.Never;
                break;
            }

            case AppearanceMode.TransparentSmall:
            {
                // ConfigureWithTransparentBackground on ALL iOS versions (including 26).
                // Without it, a default-initialized appearance on iOS 26 reports a system
                // material background, causing edgesForExtendedLayout to refuse extending
                // the VC's view under the bar.
                var transparent = new UINavigationBarAppearance();
                transparent.ConfigureWithTransparentBackground();
                transparent.BackgroundColor = UIColor.Clear;
                transparent.ShadowColor = UIColor.Clear;
                transparent.TitleTextAttributes = titleAttrs;
                AssignAllSlots(nav, transparent);

                vc.NavigationItem.LargeTitleDisplayMode = UINavigationItemLargeTitleDisplayMode.Never;

                vc.EdgesForExtendedLayout = UIRectEdge.All;
                vc.ExtendedLayoutIncludesOpaqueBars = true;
                break;
            }

            case AppearanceMode.TransparentLarge:
            {
                var largeFont = UIFont.BoldSystemFontOfSize(34); // Customize for your app
                var largeAttrs = new UIStringAttributes
                {
                    ForegroundColor = UIColor.White,
                    Font = largeFont
                };

                var scrollEdge = new UINavigationBarAppearance();
                if (!onIos26) scrollEdge.ConfigureWithTransparentBackground();
                scrollEdge.BackgroundColor = UIColor.Clear;
                scrollEdge.ShadowColor = UIColor.Clear;
                scrollEdge.TitleTextAttributes = titleAttrs;
                scrollEdge.LargeTitleTextAttributes = largeAttrs;

                var standard = new UINavigationBarAppearance();
                if (!onIos26) standard.ConfigureWithTransparentBackground();
                standard.BackgroundColor = UIColor.Clear;
                standard.ShadowColor = UIColor.Clear;
                standard.TitleTextAttributes = titleAttrs;
                standard.LargeTitleTextAttributes = largeAttrs;

                nav.ScrollEdgeAppearance = scrollEdge;
                nav.StandardAppearance = standard;
                nav.CompactAppearance = standard;
                if (OperatingSystem.IsIOSVersionAtLeast(15))
                    nav.CompactScrollEdgeAppearance = scrollEdge;

                vc.NavigationItem.LargeTitleDisplayMode = UINavigationItemLargeTitleDisplayMode.Always;

                // Optional: install a custom left-aligned inline title
                if (!string.IsNullOrEmpty(page.Title))
                {
                    var inlineFont = UIFont.BoldSystemFontOfSize(17);
                    var (container, label) = LargeTitleInlineFader.BuildTitleView(page.Title, inlineFont);
                    vc.NavigationItem.TitleView = container;
                    vc.NavigationItem.Title = page.Title;
                    LargeTitleInlineFaderRegistry.SetPendingLabel(vc, label);
                }
                break;
            }
        }
    }

    private static void AssignAllSlots(UINavigationBar nav, UINavigationBarAppearance appearance)
    {
        nav.StandardAppearance = appearance;
        nav.ScrollEdgeAppearance = appearance;
        nav.CompactAppearance = appearance;
        if (OperatingSystem.IsIOSVersionAtLeast(15))
            nav.CompactScrollEdgeAppearance = appearance;
    }
}
