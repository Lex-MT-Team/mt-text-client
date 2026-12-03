using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace MTTextClient.Core;

/// <summary>
/// Reads the <c>settings</c> block of a <c>mt_config_snapshot</c> file.
///
/// <para>Two shapes are valid and both must preview identically:</para>
/// <list type="bullet">
///   <item><description><b>object</b> — <c>{"Key": value, ...}</c> (hand-written,
///   exported from elsewhere)</description></item>
///   <item><description><b>list</b> — <c>[{"Key": ..., "Value": ...}, ...]</c>,
///   which is exactly what <c>settings get</c> returns and therefore what
///   <c>mt_config_snapshot</c> writes today</description></item>
/// </list>
///
/// <para>Before this helper existed the restore path accepted only the object
/// shape and only after <c>confirm=true</c>, so a self-written snapshot
/// previewed as a bare dry-run and then failed ("Snapshot has no settings
/// block") — and the preview carried no counts at all.</para>
/// </summary>
public static class SnapshotSettings
{
    /// <summary>
    /// Normalise either supported settings shape into ordered key/value pairs.
    /// Returns false with a specific reason when the shape is unsupported.
    /// </summary>
    public static bool TryRead(
        JObject snapshot,
        out List<KeyValuePair<string, string>> entries,
        out string error,
        out string shape)
    {
        entries = new List<KeyValuePair<string, string>>();
        error = string.Empty;
        shape = string.Empty;

        JToken? settings = snapshot["settings"];
        if (settings == null || settings.Type == JTokenType.Null)
        {
            error = "snapshot has no settings block";
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        // Build into a local list and publish it only on success: a rejected
        // snapshot must not hand back a half-parsed entry set.
        var collected = new List<KeyValuePair<string, string>>();

        if (settings is JObject obj)
        {
            shape = "object";
            foreach (var kv in obj)
            {
                if (string.IsNullOrWhiteSpace(kv.Key))
                {
                    error = "settings object contains an empty key";
                    return false;
                }
                if (!seen.Add(kv.Key))
                {
                    error = $"settings contains duplicate key '{kv.Key}'";
                    return false;
                }
                collected.Add(new KeyValuePair<string, string>(kv.Key, TokenToText(kv.Value)));
            }
            entries = collected;
            return true;
        }

        if (settings is JArray arr)
        {
            shape = "list";
            for (int i = 0; i < arr.Count; i++)
            {
                if (arr[i] is not JObject item)
                {
                    error = $"settings[{i}] is not an object with Key/Value";
                    return false;
                }

                string? key = (item["Key"] ?? item["key"])?.ToString();
                JToken? valueToken = item["Value"] ?? item["value"];
                if (string.IsNullOrWhiteSpace(key))
                {
                    error = $"settings[{i}] has no Key";
                    return false;
                }
                if (!seen.Add(key!))
                {
                    error = $"settings contains duplicate key '{key}'";
                    return false;
                }
                collected.Add(new KeyValuePair<string, string>(key!, TokenToText(valueToken)));
            }
            entries = collected;
            return true;
        }

        error = $"settings must be an object or a Key/Value list, found {settings.Type}";
        return false;
    }

    private static string TokenToText(JToken? token)
        => token == null || token.Type == JTokenType.Null ? string.Empty : token.ToString();
}
