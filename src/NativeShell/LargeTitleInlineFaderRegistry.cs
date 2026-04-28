using System.Runtime.CompilerServices;
using UIKit;

namespace MauiNativeShell.Platforms.iOS.NativeShell;

/// <summary>
/// Pairs a VC with its pending inline-title UILabel and active LargeTitleInlineFader.
/// Two stages:
/// 1. NavBarAppearanceApplier.Apply builds the titleView label and calls SetPendingLabel
/// 2. NativeNavController.WireContentScrollView finds the scroll view and calls AttachFader
///
/// Uses ConditionalWeakTable so entries auto-clean when the VC is released by UIKit.
/// </summary>
internal static class LargeTitleInlineFaderRegistry
{
    private static readonly ConditionalWeakTable<UIViewController, UILabel> _pendingLabels = new();
    private static readonly ConditionalWeakTable<UIViewController, LargeTitleInlineFader> _activeFaders = new();

    public static void SetPendingLabel(UIViewController vc, UILabel label)
    {
        _pendingLabels.Remove(vc);
        _pendingLabels.Add(vc, label);
    }

    public static UILabel? TakePendingLabel(UIViewController vc)
    {
        if (_pendingLabels.TryGetValue(vc, out var label))
        {
            _pendingLabels.Remove(vc);
            return label;
        }
        return null;
    }

    public static void AttachFader(UIViewController vc, UIScrollView scrollView)
    {
        var label = TakePendingLabel(vc);
        if (label == null) return;

        if (_activeFaders.TryGetValue(vc, out var prev))
        {
            prev.Dispose();
            _activeFaders.Remove(vc);
        }

        var fader = new LargeTitleInlineFader(label, scrollView);
        _activeFaders.Add(vc, fader);
    }

    public static void Release(UIViewController vc)
    {
        if (_activeFaders.TryGetValue(vc, out var fader))
        {
            fader.Dispose();
            _activeFaders.Remove(vc);
        }
        _pendingLabels.Remove(vc);
    }
}
