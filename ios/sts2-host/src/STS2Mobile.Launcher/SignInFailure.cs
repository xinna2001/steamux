using System.Net.Http;
using SteamKit2;
using SteamKit2.Authentication;
using STS2Mobile.Steam.Auth;
using STS2Mobile.Steam.Connection;

namespace STS2Mobile.Launcher;

/// <summary>Turns a sign-in failure into one sentence the player can act on. Details stay in the log.</summary>
public static class SignInFailure
{
    public static string Describe(Exception error, string device = "iPhone") => error switch
    {
        AuthenticationException { Result: EResult.InvalidPassword } => "Steam did not accept that account name or password.",
        AuthenticationException { Result: EResult.RateLimitExceeded or EResult.AccountLoginDeniedThrottle } =>
            "Steam is limiting sign-in attempts for now. Wait a while before trying again.",
        AuthenticationException { Result: EResult.Expired or EResult.FileNotFound } => "That sign-in request expired. Start again.",
        AuthenticationException { Result: EResult.AccessDenied } => "The sign-in was declined in the Steam app.",
        AuthenticationException rejected => "Steam refused the sign-in (" + rejected.Result + ").",
        SteamLoginFailedException { Result: var result } when SteamLoginSession.IsServerBusy(result) =>
            "Steam is busy right now. Try again in a moment.",
        SteamLoginFailedException { Result: EResult.RateLimitExceeded or EResult.AccountLoginDeniedThrottle } =>
            "Steam is limiting sign-in attempts for now. Wait a while before trying again.",
        SteamLoginFailedException refused => $"Steam no longer accepts the sign-in stored on this {device} ({refused.Result}). Sign in again.",
        SteamTokenUnavailableException { InnerException: null } => $"The Steam sign-in on this {device} can no longer be read. Sign in again.",
        SteamTokenUnavailableException => $"Steam was not used because the sign-in on this {device} was not unlocked. Try again, and use Face ID or your passcode when asked.",
        UnauthorizedAccessException => "This Steam account does not own Slay the Spire 2. Sign in with an account that does.",
        TimeoutException or HttpRequestException => "Steam could not be reached. Check the connection and try again.",
        _ => "Sign-in could not continue (" + error.GetType().Name + "). Try again.",
    };

    /// <summary>The game itself failed to start after a good sign-in: not the sign-in's fault, so it does not say so.</summary>
    public static string DescribeGameStart(Exception error) =>
        "The game could not start (" + error.GetType().Name + "). Your saves are unchanged. Press Play to try again.";

    /// <summary>Localized Chinese error messages for SteaMux Spatial Obsidian login cards.</summary>
    public static string DescribeZh(Exception error, string device = "手机") => error switch
    {
        AuthenticationException { Result: EResult.InvalidPassword } => "账号或密码不正确，请核对后重试。",
        AuthenticationException { Result: EResult.RateLimitExceeded or EResult.AccountLoginDeniedThrottle } =>
            "Steam 登录请求过于频繁，请稍等片刻再试。",
        AuthenticationException { Result: EResult.Expired or EResult.FileNotFound } => "本次登录确认已过期，请重新登录。",
        AuthenticationException { Result: EResult.AccessDenied } => "登录请求已在 Steam 手机令牌中拒绝。",
        AuthenticationException rejected => $"Steam 拒绝了本次登录（{rejected.Result}），请核对账号信息。",
        SteamLoginFailedException { Result: var result } when SteamLoginSession.IsServerBusy(result) =>
            "Steam 服务当前繁忙，请稍后重试。",
        SteamLoginFailedException { Result: EResult.RateLimitExceeded or EResult.AccountLoginDeniedThrottle } =>
            "Steam 登录请求过于频繁，请稍等片刻再试。",
        SteamLoginFailedException refused => $"本{device}保存的登录态已失效（{refused.Result}），请重新登录。",
        SteamTokenUnavailableException { InnerException: null } => $"无法读取本{device}保存的登录凭证，请重新登录。",
        SteamTokenUnavailableException => $"未能解锁本{device}钥匙串凭证，请完成面容或锁屏密码验证后重试。",
        UnauthorizedAccessException => "当前 Steam 账号尚未拥有该游戏，请切换为已购账号。",
        InvalidOperationException { Message: var m } when m.Contains("旧账号仍在", StringComparison.Ordinal) => m,
        TimeoutException or HttpRequestException => "连不上 Steam，请检查网络后点重试。",
        _ => "连不上 Steam 或登录未完成，请检查网络后重试。",
    };
}
