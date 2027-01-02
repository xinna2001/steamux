namespace STS2Mobile.Steam.Auth;

/// <summary>
/// The stored refresh token could not be used. With an inner exception, the device Keychain was temporarily unavailable;
/// without one, the stored token is gone and the player needs to sign in again.
/// </summary>
public sealed class SteamTokenUnavailableException(Exception? notUnlocked = null)
    : Exception(notUnlocked == null ? "The stored Steam sign-in can no longer be read." : "The stored Steam sign-in is temporarily unavailable.", notUnlocked);
