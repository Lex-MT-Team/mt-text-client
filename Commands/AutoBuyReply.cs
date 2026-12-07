using System;
using MTShared.Network;

namespace MTTextClient.Commands;

/// <summary>
/// Result of an AutoBuy request (SAVE / DELETE / START / STOP / REFRESH_ASSET_PAIRS),
/// judged by the core's success flag rather than its message text.
/// Live 2026-12-07 (binance-, bybit-, okx-server): REFRESH_ASSET_PAIRS replies
/// success=true with an EMPTY message, which the text-only path reported as
/// "(empty reply) — unrecognised reply cannot prove completion".
/// </summary>
public static class AutoBuyReply
{
    /// <param name="server">profile name, e.g. "binance-server"</param>
    /// <param name="actionType">AutoBuy action, e.g. "REFRESH_ASSET_PAIRS"</param>
    /// <param name="notification">the core's reply; null when none arrived or the request was not sent</param>
    /// <param name="requestError">set when the request could not be built or sent</param>
    public static CommandResult ToResult(string server, string actionType,
        NotificationMessageData? notification, string? requestError)
    {
        string action = $"[{server}] autobuy {actionType}";

        if (!string.IsNullOrEmpty(requestError))
        {
            return CommandResult.Fail($"{action}: {requestError}", "invalid_request");
        }

        if (notification == null)
        {
            return VendorReply.Unconfirmed(action, BuildData(server, actionType, false, string.Empty));
        }

        string text = (notification.msgString ?? string.Empty).Trim();
        bool success = notification.notificationCode == NotificationCode.OK;
        object data = BuildData(server, actionType, success, text);

        if (success)
        {
            string suffix = string.IsNullOrEmpty(text) ? string.Empty : $" — {text}";
            return CommandResult.Ok($"{action}: OK ✓{suffix}", data);
        }

        string body = string.IsNullOrEmpty(text) ? "(empty reply)" : text;
        return CommandResult.Fail($"{action}: FAILED — {body}", "rejected", data);
    }

    private static object BuildData(string server, string actionType, bool success, string message)
    {
        return new
        {
            Server = server,
            Action = actionType.ToUpperInvariant(),
            Success = success,
            Message = message,
        };
    }
}
