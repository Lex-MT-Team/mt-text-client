using System;

namespace MTTextClient.Commands;

/// <summary>
/// Result of a margin-type or position-mode change, judged by the core's
/// success flag rather than its message text.
/// Live 2026-12-04 (binance-, bybit-, okx-server): an applied change comes back
/// success=true with an EMPTY message; a request for the value already set comes
/// back as "No need to change margin type.", "No need to change position side."
/// or "Position mode is not modified". The message alone proves nothing.
/// </summary>
public static class AccountSettingReply
{
    private static readonly string[] NO_CHANGE_MARKERS =
    {
        "no need to change",
        "not modified",
    };

    public static bool IsNoChange(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        foreach (string marker in NO_CHANGE_MARKERS)
        {
            if (message.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <param name="action">e.g. "[binance-server] Set margin type TRUMPUSDT CROSS"</param>
    /// <param name="replied">false when no notification arrived in time</param>
    /// <param name="success">the notification's success flag</param>
    /// <param name="message">the notification's message (may be empty)</param>
    /// <param name="data">result data for an applied or already-set change</param>
    /// <param name="alreadySetData">result data when the value was already set</param>
    public static CommandResult ToResult(string action, bool replied, bool success, string? message,
        object data, object alreadySetData)
    {
        string text = (message ?? string.Empty).Trim();

        if (!replied)
        {
            return VendorReply.Unconfirmed(action);
        }

        if (IsNoChange(text))
        {
            return CommandResult.Ok($"{action}: already set — {text}", alreadySetData);
        }

        if (success)
        {
            string suffix = string.IsNullOrEmpty(text) ? string.Empty : $" — {text}";
            return CommandResult.Ok($"{action}: applied ✓{suffix}", data);
        }

        string body = string.IsNullOrEmpty(text) ? "(empty reply)" : text;
        return CommandResult.Fail($"{action}: FAILED — {body}", "rejected");
    }
}
