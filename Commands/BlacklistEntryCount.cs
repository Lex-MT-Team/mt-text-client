using System;
using Newtonsoft.Json.Linq;

namespace MTTextClient.Commands;

/// <summary>
/// Number of entries in a stored blacklist setting (BlackList.MarketTypes /
/// BlackList.Quotes / BlackList.Symbols). The core stores each as a JSON array
/// of objects, so splitting the raw text on commas is wrong: an empty "[]"
/// counted as 1 and every comma inside an object was counted as an extra entry.
/// </summary>
public static class BlacklistEntryCount
{
    public static int Of(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 0;
        }

        string text = raw.Trim();
        if (text.StartsWith("[", StringComparison.Ordinal))
        {
            try
            {
                if (JToken.Parse(text) is JArray array)
                {
                    return array.Count;
                }
            }
            catch (Newtonsoft.Json.JsonException)
            {
                // Not valid JSON — fall through to the legacy text form.
            }
        }

        // Legacy comma-separated text written by older clients.
        int count = 0;
        foreach (string part in text.Split(','))
        {
            if (!string.IsNullOrWhiteSpace(part))
            {
                count++;
            }
        }

        return count;
    }
}
