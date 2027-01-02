namespace STS2Mobile.Platform;

/// <summary>Native iOS haptic feedback stub; extra mobile haptics are permanently disabled across Launcher and Game.</summary>
public static class DeviceHaptics
{
    public static bool SuppressInLauncher { get; set; } = true;

    public static void Selection() { }
    public static void PrimaryTap() { }
    public static void LightTap() { }

    public static void Success() { }
    public static void Warning() { }
    public static void Error() { }
}
