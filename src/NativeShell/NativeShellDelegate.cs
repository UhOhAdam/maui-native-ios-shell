using UIKit;

namespace MauiNativeShell.Platforms.iOS.NativeShell;

/// <summary>
/// UITabBarControllerDelegate for NativeShellController. Detects same-tab tap
/// (for scroll-to-top behavior) and propagates tab-switch events.
///
/// Unlike the AppShell.SameTabDelegate approach (which required objc_msgSend to
/// override MAUI Shell's internal delegate via the ObjC runtime), we own this
/// delegate from NativeShellController construction.
/// </summary>
internal sealed class NativeShellDelegate : UITabBarControllerDelegate
{
    // You can inject your own haptic/tab-state services here
    public NativeShellDelegate() { }

    public override bool ShouldSelectViewController(UITabBarController tabBarController,
                                                    UIViewController viewController)
    {
        // Same-tab tap → you can signal scroll-to-top here
        if (tabBarController.SelectedViewController == viewController
            && viewController is UINavigationController nav
            && (nav.ViewControllers == null || nav.ViewControllers.Length <= 1))
        {
            // Fire your scroll-to-top event here
            System.Diagnostics.Debug.WriteLine("[NativeShellDelegate] Same-tab tap detected");
        }

        return true;
    }

    public override void ViewControllerSelected(UITabBarController tabBarController,
                                                 UIViewController viewController)
    {
        // MAUI page lifecycle for tab-switch is handled by NativeNavController.ViewWillAppear
        System.Diagnostics.Debug.WriteLine(
            $"[NativeShellDelegate] ViewControllerSelected: {viewController.GetType().Name}");
    }
}
