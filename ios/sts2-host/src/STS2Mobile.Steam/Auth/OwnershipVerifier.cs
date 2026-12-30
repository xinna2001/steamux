using SteamKit2;
using STS2Mobile.Steam.Connection;

namespace STS2Mobile.Steam.Auth;

public static class OwnershipVerifier
{
    /// <summary>
    /// True when Steam issues an ownership ticket for Slay the Spire 2 to the signed-in account.
    /// </summary>
    public static Task<bool> VerifyAsync(SteamConnection connection) =>
        VerifyAppAsync(connection, SteamApp.Id);

    /// <summary>
    /// True when Steam issues an ownership ticket for <paramref name="appId"/> to the signed-in account.
    /// Product information access tokens are not used: they are no proof of a license.
    /// </summary>
    public static async Task<bool> VerifyAppAsync(SteamConnection connection, uint appId)
    {
        SteamApps.AppOwnershipTicketCallback ownership = await connection.Apps.GetAppOwnershipTicket(appId);
        return ownership.Result == EResult.OK && ownership.AppID == appId && ownership.Ticket is { Length: > 0 };
    }
}
