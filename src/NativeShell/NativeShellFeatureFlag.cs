namespace MauiNativeShell.Platforms.iOS.NativeShell;

/// <summary>
/// Runtime toggle for the custom iOS shell. Default on. Set to false early in
/// MauiProgram.CreateMauiApp to fall back to MAUI Shell rendering on iOS —
/// useful for A/B testing during rollout.
/// </summary>
internal static class NativeShellFeatureFlag
{
    public static bool Enabled { get; set; } = true;
}
