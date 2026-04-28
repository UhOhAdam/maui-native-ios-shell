using System.ComponentModel;
using CoreGraphics;
using Foundation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Platform;
using UIKit;

namespace MauiNativeShell.Platforms.iOS.NativeShell;

/// <summary>
/// Translates MAUI ContentPage.ToolbarItems into native UINavigationItem.RightBarButtonItems.
/// MAUI's PageHandler on iOS does not do this — only NavigationRenderer handles it, and we
/// bypass that path with our custom shell.
///
/// Supports FileImageSource and FontImageSource icons. Dynamic bindings (e.g. favorite toggle)
/// update via a PropertyChanged observer.
/// </summary>
internal static class ToolbarItemHelper
{
    public static void Apply(UIViewController vc, Page page)
    {
        if (page.ToolbarItems == null || page.ToolbarItems.Count == 0)
        {
            vc.NavigationItem.RightBarButtonItems = Array.Empty<UIBarButtonItem>();
            return;
        }

        var toolbarItems = page.ToolbarItems.ToList();

        // iOS positions rightBarButtonItems RIGHT-to-LEFT: first in array = rightmost.
        // Reverse so MAUI's XAML order (first = leftmost) matches visually.
        var barButtons = new List<UIBarButtonItem>();
        foreach (var tb in toolbarItems)
        {
            var button = BuildBarButton(tb);
            if (button != null) barButtons.Add(button);
        }
        barButtons.Reverse();

        vc.NavigationItem.RightBarButtonItems = barButtons.ToArray();
    }

    private static UIBarButtonItem? BuildBarButton(ToolbarItem tb)
    {
        UIBarButtonItem? item = null;
        var image = LoadImageFromSource(tb.IconImageSource);
        if (image != null)
        {
            item = new UIBarButtonItem(image, UIBarButtonItemStyle.Plain, (s, e) => Activate(tb));
        }
        else if (!string.IsNullOrEmpty(tb.Text))
        {
            item = new UIBarButtonItem(tb.Text, UIBarButtonItemStyle.Plain, (s, e) => Activate(tb));
        }
        else
        {
            return null;
        }

        WireDynamicIconUpdates(tb, item);

        // iOS 26+: prevent adjacent items from grouping into one shared glass capsule
        if (OperatingSystem.IsIOSVersionAtLeast(26))
        {
            TrySetHidesSharedBackground(item);
        }

        return item;
    }

    private static void WireDynamicIconUpdates(ToolbarItem tb, UIBarButtonItem item)
    {
        tb.PropertyChanged += OnToolbarItemPropertyChanged;

        void OnToolbarItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(ToolbarItem.IconImageSource)) return;
            var newImg = LoadImageFromSource(tb.IconImageSource);
            if (newImg != null) item.Image = newImg;
        }
    }

    private static UIImage? LoadImageFromSource(ImageSource? src)
    {
        if (src is FileImageSource fis && !string.IsNullOrEmpty(fis.File))
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(fis.File);
            return UIImage.FromBundle(name);
        }
        if (src is FontImageSource fontSrc)
        {
            return RenderFontGlyph(fontSrc);
        }
        return null;
    }

    private static UIImage? RenderFontGlyph(FontImageSource src)
    {
        if (string.IsNullOrEmpty(src.Glyph)) return null;
        var fontFamily = string.IsNullOrEmpty(src.FontFamily) ? "System" : src.FontFamily;
        var size = (nfloat)(src.Size > 0 ? src.Size : 22);
        var font = ResolveUIFont(fontFamily, size) ?? UIFont.SystemFontOfSize(size);

        var color = src.Color?.ToPlatform() ?? UIColor.White;
        var attrs = new UIStringAttributes { Font = font, ForegroundColor = color };
        var str = new NSString(src.Glyph);
        var textSize = str.GetSizeUsingAttributes(attrs);
        var canvas = new CGSize(Math.Ceiling((double)textSize.Width), Math.Ceiling((double)textSize.Height));
        if (canvas.Width <= 0 || canvas.Height <= 0) return null;

        using var renderer = new UIGraphicsImageRenderer(canvas);
        var image = renderer.CreateImage(ctx => str.DrawString(CGPoint.Empty, attrs));
        return image.ImageWithRenderingMode(UIImageRenderingMode.AlwaysOriginal);
    }

    /// <summary>
    /// MAUI registers fonts under aliases like "FluentUI" but UIFont.FromName needs the
    /// iOS PostScript name. Try MAUI's IFontManager first, then fall back to a hardcoded map.
    /// Customize the fallback map for your own font aliases.
    /// </summary>
    private static UIFont? ResolveUIFont(string fontFamily, nfloat size)
    {
        try
        {
            var fontManager = IPlatformApplication.Current?.Services?.GetService<IFontManager>();
            if (fontManager != null)
            {
                var uiFont = fontManager.GetFont(Microsoft.Maui.Font.OfSize(fontFamily, size));
                if (uiFont != null) return uiFont;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ToolbarItemHelper] IFontManager.GetFont failed for '{fontFamily}': {ex.Message}");
        }

        // Customize this map for your app's font aliases
        var postScriptName = fontFamily switch
        {
            "FluentUI" => "FluentSystemIcons-Regular",
            "FluentUIFilled" => "FluentSystemIcons-Filled",
            _ => fontFamily,
        };
        return UIFont.FromName(postScriptName, size);
    }

    private static void Activate(ToolbarItem tb)
    {
        try
        {
            ((IMenuItemController)tb).Activate();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ToolbarItemHelper] Activate failed on {tb.Text ?? "(no text)"}: {ex.Message}");
        }
    }

    private static void TrySetHidesSharedBackground(UIBarButtonItem item)
    {
        try
        {
            var type = item.GetType();
            var hides = type.GetProperty("HidesSharedBackground");
            if (hides != null && hides.CanWrite)
            {
                hides.SetValue(item, true);
            }
            else
            {
                var shares = type.GetProperty("SharesBackground");
                if (shares != null && shares.CanWrite) shares.SetValue(item, false);
            }
        }
        catch { }
    }
}
