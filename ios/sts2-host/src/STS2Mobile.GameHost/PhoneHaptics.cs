using Godot;

namespace STS2Mobile.GameHost;

/// <summary>
/// Extra mobile haptics removed per user preference so card play, targeting, End Turn, and map taps never buzz.
/// </summary>
internal sealed class PhoneHaptics
{
    public static bool Enabled { get; set; } = false;

    public static void Selection() { }
    public static void LightTap() { }
    public static void PrimaryTap() { }
    public static void Success() { }
    public static void Warning() { }

    public void OnNodeAdded(Node node) { }
    public void Detach() { }
}
