using System;
using System.Globalization;

namespace MTTextClient.Core;

/// <summary>
/// One resolved half-open-agnostic window in UTC milliseconds.
///
/// <para>The Core boundary takes epoch <b>milliseconds</b>. The reports-query
/// path used to compute seconds here while the export path used milliseconds,
/// so the same named interval produced different rows in different surfaces
/// (Nov 21 00:00 arrived as 1795219200 versus 1795219200000 — seconds
/// versus milliseconds).</para>
///
/// <para>Endpoints keep the historical contract: <see cref="FromMs"/> is
/// inclusive and <see cref="ToMs"/> is inclusive at the Core boundary (the
/// FilterStartTime/FilterEndTime pair is echoed and filtered as-is).</para>
/// </summary>
public readonly record struct ReportDateRange(long FromMs, long ToMs, string Label)
{
    public long SpanMs => ToMs - FromMs;
}

/// <summary>
/// The single date-range calculation for reports: relative periods, absolute
/// dates, and the label shown to the operator all come from here, resolved once
/// per request against one clock reading.
/// </summary>
public static class ReportDateRangeResolver
{
    public static readonly string[] Periods = { "today", "24h", "7d", "30d", "90d" };

    public const long DayMs = 86_400_000L;

    /// <summary>
    /// Resolve a period or an explicit from/to pair. Returns false with a stable
    /// <paramref name="error"/> code and message on bad input.
    /// </summary>
    public static bool TryResolve(
        string? period,
        string? from,
        string? to,
        DateTime utcNow,
        out ReportDateRange range,
        out string? error)
    {
        range = default;
        error = null;

        DateTime now = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);

        if (!string.IsNullOrWhiteSpace(from))
        {
            if (!TryParseUtc(from!, out DateTimeOffset f))
            {
                error = $"invalid_from: '{from}' is not a date. Use yyyy-MM-dd or " +
                        "yyyy-MM-dd HH:mm[:ss] (UTC unless an offset is given).";
                return false;
            }

            DateTimeOffset t = new(now);
            if (!string.IsNullOrWhiteSpace(to) && !TryParseUtc(to!, out t))
            {
                error = $"invalid_to: '{to}' is not a date. Use yyyy-MM-dd or " +
                        "yyyy-MM-dd HH:mm[:ss] (UTC unless an offset is given).";
                return false;
            }

            if (t.ToUnixTimeMilliseconds() <= f.ToUnixTimeMilliseconds())
            {
                error = "invalid_range: 'to' must be after 'from'.";
                return false;
            }

            range = new ReportDateRange(
                f.ToUnixTimeMilliseconds(),
                t.ToUnixTimeMilliseconds(),
                $"{from} .. {(string.IsNullOrWhiteSpace(to) ? now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : to)}");
            return true;
        }

        string key = string.IsNullOrWhiteSpace(period) ? "24h" : period!.Trim().ToLowerInvariant();
        long toMs = new DateTimeOffset(now).ToUnixTimeMilliseconds();
        long fromMs;
        string label;

        switch (key)
        {
            case "today":
                fromMs = new DateTimeOffset(now.Date, TimeSpan.Zero).ToUnixTimeMilliseconds();
                label = "today";
                break;
            case "24h":
                fromMs = toMs - DayMs;
                label = "last 24h";
                break;
            case "7d":
                fromMs = toMs - 7 * DayMs;
                label = "last 7 days";
                break;
            case "30d":
                fromMs = toMs - 30 * DayMs;
                label = "last 30 days";
                break;
            case "90d":
                fromMs = toMs - 90 * DayMs;
                label = "last 90 days";
                break;
            default:
                error = $"invalid_period: '{period}' is not a supported period. " +
                        $"Allowed: {string.Join("|", Periods)}.";
                return false;
        }

        range = new ReportDateRange(fromMs, toMs, label);
        return true;
    }

    /// <summary>
    /// Parse a date as UTC unless the text carries an explicit offset. A bare
    /// calendar date means 00:00:00 that day, UTC.
    /// </summary>
    public static bool TryParseUtc(string text, out DateTimeOffset value)
    {
        string trimmed = text.Trim();
        string[] formats =
        {
            "yyyy-MM-dd",
            "yyyy-MM-dd HH:mm",
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-ddTHH:mm",
            "yyyy-MM-ddTHH:mm:ss",
        };

        if (DateTimeOffset.TryParseExact(
                trimmed, formats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out value))
        {
            return true;
        }

        // ISO with an explicit offset (yyyy-MM-ddTHH:mm:ssZ / +02:00).
        return DateTimeOffset.TryParse(
            trimmed, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out value);
    }
}
