using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using UIKit;

namespace MauiNativeShell.Platforms.iOS.NativeShell;

/// <summary>
/// Installs NativeShellController as UIWindow.RootViewController, replacing MAUI Shell's
/// rendered view. Hooks into MAUI's OnPlatformWindowCreated lifecycle event so this fires
/// after the window's MauiContext is ready, before App.OnStart runs.
///
/// Also appends to WindowHandler.Mapper so that when App.OnStart later assigns
/// _window.Page = appShell, MAUI's default Content mapping (which would reset
/// RootViewController back to AppShell's renderer) is overridden to re-assert our shell.
/// </summary>
internal static class IosRootVcInstaller
{
    public static UIViewController? NativeRootVc { get; private set; }
    public static bool IsInstalled => NativeRootVc != null;
    public static IMauiContext? MauiContext { get; private set; }

    /// <summary>Call once during MauiProgram.CreateMauiApp to register the Content-mapper override.</summary>
    public static void RegisterWindowContentOverride()
    {
        WindowHandler.Mapper.AppendToMapping(nameof(Microsoft.Maui.IWindow.Content),
            (handler, window) =>
            {
                if (!NativeShellFeatureFlag.Enabled) return;
                if (NativeRootVc == null) return;
                if (handler.PlatformView is UIWindow uiWindow && uiWindow.RootViewController != NativeRootVc)
                {
                    uiWindow.RootViewController = NativeRootVc;
                }
            });
    }

    /// <summary>Install the native shell. Invoked from the FinishedLaunching lifecycle event.</summary>
    public static void Install(UIWindow uiWindow)
    {
        if (!NativeShellFeatureFlag.Enabled) return;
        if (IsInstalled) return;

        try
        {
            var services = IPlatformApplication.Current?.Services
                           ?? throw new InvalidOperationException("IPlatformApplication.Current.Services not available");

            IMauiContext? mauiContext = null;
            var windows = Microsoft.Maui.Controls.Application.Current?.Windows;
            if (windows != null && windows.Count > 0)
            {
                mauiContext = windows[0].Handler?.MauiContext;
            }
            mauiContext ??= services.GetService<IMauiContext>();
            if (mauiContext == null)
                throw new InvalidOperationException("IMauiContext not available on window or root services");

            MauiContext = mauiContext;

            var shell = new NativeShellController(mauiContext, services);
            NativeRootVc = shell;
            uiWindow.RootViewController = shell;
            System.Diagnostics.Debug.WriteLine("[NativeShell] Installed NativeShellController as UIWindow.RootViewController.");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[NativeShell] Install failed: {ex}");
            NativeShellFeatureFlag.Enabled = false;
        }
    }
}
