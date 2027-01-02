namespace STS2Mobile.Launcher;

/// <summary>What the Steam account screen says about silent device-local Keychain storage.</summary>
public static class SteamAccount
{
    public static string Describe(string device = "iPhone") =>
        $"Encrypted in this {device}'s hardware Keychain. Steam downloads, Workshop, and Steam Cloud connect seamlessly without biometric prompts.";
}
