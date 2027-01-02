namespace STS2Mobile.Launcher;

/// <summary>
/// What the launcher says about the Steam sign-in when mods with code are on. A launch with code mods holds the sign-in only when the
/// player chose Steam multiplayer before Play, and clears any in-memory refresh token before loading mod assemblies.
/// </summary>
public static class ModSignIn
{
    public const string Heading = "Mods with code";

    public const string MultiplayerButton = "Steam multiplayer this launch";
    public const string MultiplayerOn = "On: mods can use Steam lobbies. Signs in once before mods load, then drops the stored token from memory. If Steam disconnects, reopen the app";
    public const string MultiplayerOff = "Off: the game is not handed a Steam lobby connection, and in-memory refresh tokens are cleared before assemblies load. Mods that use Steam lobbies need it on";

    public const string SigningIn = "Signing in to Steam for multiplayer...";
    public const string NotSignedIn = "Not signed in to Steam";
    public const string PlayWithout = " Or turn off Steam multiplayer to play without it.";

    public static string Starting(bool steamMultiplayer) => steamMultiplayer ? "Starting the game with Steam multiplayer..." : "Starting the game without Steam multiplayer...";
}
