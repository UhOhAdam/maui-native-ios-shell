using CoreGraphics;
using Foundation;
using UIKit;

namespace MauiNativeShell.Platforms.iOS.NativeShell;

/// <summary>
/// Installs a custom UINavigationItem.TitleView with a LEFT-aligned UILabel and
/// drives its alpha from the hosted UIScrollView's content offset, producing the
/// "cross-fade from large title to left-aligned inline title" pattern (Mail, Apple Music).
///
/// UIKit's default inline title is hardcoded centered — no appearance API can left-align it.
/// Only installing a custom TitleView works.
/// </summary>
internal sealed class LargeTitleInlineFader : NSObject
{
    private readonly UILabel _titleLabel;
    private readonly UIScrollView _scrollView;
    private readonly nfloat _threshold;
    private readonly nfloat _fadeDistance;
    private bool _disposed;

    public LargeTitleInlineFader(UILabel titleLabel, UIScrollView scrollView,
                                  nfloat? threshold = null, nfloat? fadeDistance = null)
    {
        _titleLabel = titleLabel;
        _scrollView = scrollView;
        _threshold = threshold ?? (nfloat)20;
        _fadeDistance = fadeDistance ?? (nfloat)32;

        _titleLabel.Alpha = 0;

        _scrollView.AddObserver(this, new NSString("contentOffset"),
            NSKeyValueObservingOptions.New, IntPtr.Zero);
    }

    public override void ObserveValue(NSString keyPath, NSObject ofObject,
                                       NSDictionary change, IntPtr context)
    {
        if (_disposed) return;
        if (keyPath != (NSString)"contentOffset") return;

        var y = _scrollView.ContentOffset.Y + _scrollView.AdjustedContentInset.Top;
        var progress = (y - _threshold) / _fadeDistance;
        _titleLabel.Alpha = (nfloat)Math.Max(0, Math.Min(1, progress));
    }

    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;
            try { _scrollView.RemoveObserver(this, new NSString("contentOffset")); } catch { }
        }
        base.Dispose(disposing);
    }

    /// <summary>
    /// Build a custom titleView: a left-aligned UILabel wrapped in a wide container.
    /// Returns the container (set as TitleView) and the label (for alpha driving).
    /// </summary>
    public static (UIView container, UILabel label) BuildTitleView(string text, UIFont font)
    {
        var label = new UILabel
        {
            Text = text,
            Font = font,
            TextColor = UIColor.White,
            TextAlignment = UITextAlignment.Left,
            TranslatesAutoresizingMaskIntoConstraints = false,
        };

        var container = new UIView(new CGRect(0, 0, 1000, 44))
        {
            TranslatesAutoresizingMaskIntoConstraints = false,
        };
        container.AddSubview(label);

        NSLayoutConstraint.ActivateConstraints(new[]
        {
            label.LeadingAnchor.ConstraintEqualTo(container.LeadingAnchor),
            label.TrailingAnchor.ConstraintLessThanOrEqualTo(container.TrailingAnchor),
            label.CenterYAnchor.ConstraintEqualTo(container.CenterYAnchor),
        });

        return (container, label);
    }
}
