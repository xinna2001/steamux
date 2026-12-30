namespace STS2Mobile.Platform;

/// <summary>Native iOS haptic feedback (<c>native/haptics.mm</c>); strictly suppressed in the SteaMux Launcher Hall.</summary>
public static unsafe class DeviceHaptics
{
    /// <summary>
    /// True while inside the SteaMux Launcher Hall so tapping UI buttons, tabs, or sheets produces ZERO vibration/buzz.
    /// Cleared only if the player enters an in-game session that explicitly requests tactile feedback.
    /// </summary>
    public static bool SuppressInLauncher { get; set; } = true;

    public static void Selection() => Impact(0);
    public static void PrimaryTap() => Impact(1);
    public static void LightTap() => Impact(2);

    public static void Success() => Notify(0);
    public static void Warning() => Notify(1);
    public static void Error() => Notify(2);

    private static void Impact(int style)
    {
        if (SuppressInLauncher) return;
        var call = (delegate* unmanaged<int, void>)NativeExports.Find("sts2_haptic_impact");
        if (call != null) call(style);
    }

    private static void Notify(int kind)
    {
        if (SuppressInLauncher) return;
        var call = (delegate* unmanaged<int, void>)NativeExports.Find("sts2_haptic_notify");
        if (call != null) call(kind);
    }
}
