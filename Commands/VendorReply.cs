using System;
using Newtonsoft.Json.Linq;

namespace MTTextClient.Commands;

public enum VendorOutcome
{
    /// <summary>No rule matched — the reply cannot prove completion.</summary>
    Unknown,
    Applied,
    NoChange,
    AlreadyAbsent,
    NotFound,
    Timeout,
    Rejected,
}

/// <summary>
/// Maps the text replies that Core returns for request-style operations
/// (split/join/move/convert/trigger actions) onto a domain outcome.
///
/// <para>These calls have no typed result code on this wire revision, so the
/// reply text is the only evidence. The old code wrapped whatever came back in
/// <c>CommandResult.Ok</c>, which turned "Split order failed, could not find tpsl"
/// and "Timeout" into <c>success:true</c>. Here the known cases map explicitly,
/// the original text is preserved verbatim, and an unrecognised reply stays
/// <see cref="VendorOutcome.Unknown"/> — which cannot be reported as completion.</para>
/// </summary>
public static class VendorReply
{
    public static VendorOutcome Classify(string? reply, out string? code)
    {
        code = null;
        if (string.IsNullOrWhiteSpace(reply))
        {
            code = "unconfirmed";
            return VendorOutcome.Unknown;
        }

        string raw = reply.Trim();
        string text = raw.ToLowerInvariant();

        // Whole-reply JSON is the vendor's structured form; parse the original
        // case so keys such as errorCode are not lost.
        if (text.StartsWith("{") || text.StartsWith("["))
        {
            if (TryStructured(raw, out VendorOutcome structured, out string? structuredCode))
            {
                code = structuredCode;
                return structured;
            }
            code = "unconfirmed";
            return VendorOutcome.Unknown;
        }

        // JSON embedded in text can prove failure or contradiction, never
        // success: a {"success":true} must not override "Split failed:".
        string? embedded = EmbeddedJsonObject(raw);
        if (embedded != null)
        {
            if (TryStructured(embedded, out VendorOutcome embeddedOutcome, out string? embeddedCode))
            {
                if (embeddedOutcome != VendorOutcome.Applied)
                {
                    code = embeddedCode;
                    return embeddedOutcome;
                }
            }
            else if (HasStructuredError(embedded))
            {
                // An error object without a success flag is still evidence; it
                // must not be stripped and let the prose look positive.
                code = "unconfirmed";
                return VendorOutcome.Unknown;
            }
            text = text.Replace(embedded.ToLowerInvariant(), " ");
        }

        // Explicit false forms. "Success: no errors" and "success: 0 errors"
        // are clean; any other false/0/no/none/null after a positive word is a
        // refusal.
        if (System.Text.RegularExpressions.Regex.IsMatch(
                text, @"\b(?:success|ok|completed|done|applied)\s*(?:[:=\-]|is)\s*(?:false|no|none|null)\b(?=\s*(?:$|[.!;,(\[]))") ||
            System.Text.RegularExpressions.Regex.IsMatch(
                text, @"\b(?:success|ok|completed|done|applied)\s*[:=\-]\s*0\.?\s*$"))
        {
            code = "rejected";
            return VendorOutcome.Rejected;
        }

        // A strong completion word is evidence for the mixed-failure rule and
        // for the no-work rule; it is not by itself consent.
        bool strong = HasWord(text, "success", "successful", "successfully", "completed",
            "complete", "done", "applied", "filled", "executed", "placed");

        // Work counts, excluding the total in "N of M": a zero-of form is not
        // evidence of work, but a separate non-zero count is.
        string withoutOf = System.Text.RegularExpressions.Regex.Replace(
            text, @"\b\d+ of \d+ (?:orders?|positions?)", " ");
        bool positiveOf = System.Text.RegularExpressions.Regex.IsMatch(
            text, @"\b[1-9]\d* of \d+");
        bool someWork = positiveOf || System.Text.RegularExpressions.Regex.IsMatch(
            withoutOf, @"(?<![\d.])[1-9]\d* (?:orders?|positions?)");

        // A failure word preceded by a visible zero count is a clean result.
        string evidence = System.Text.RegularExpressions.Regex.Replace(
            text, @"(?:^|(?<=[,;:]\s)|(?<=with ))(?:0|no) (?:errors?|failures?|failed|rejected|not found)\b", " ");
        evidence = System.Text.RegularExpressions.Regex.Replace(
            evidence, @"(?<![\d.])0 skipped\b", " ");
        evidence = System.Text.RegularExpressions.Regex.Replace(
            evidence, @"\b(?:errors?|failures?|failed|rejected|not found)\s*[:=]\s*(?:0|none)\b(?=\s*(?:$|[.,;!)]))", " ");
        evidence = System.Text.RegularExpressions.Regex.Replace(
            evidence, @"\bwithout (?:errors?|failures?|failed|rejected)\b", " ");

        if (Has(evidence, "could not find", "not found", "does not exist", "no such", "unknown id", "unknown tpsl"))
        {
            if (strong || someWork) { code = "unconfirmed"; return VendorOutcome.Unknown; }
            code = "not_found";
            return VendorOutcome.NotFound;
        }

        if (Has(evidence, "timeout", "timed out", "no response", "no reply", "not acknowledge"))
        {
            code = "unconfirmed";
            return VendorOutcome.Timeout;
        }

        if (Has(evidence, "reject", "denied", "insufficient", "invalid", "fail", "error", "cannot", "unable",
                "abort", "abandon", "refus", "declin", "ignor", "expire", "supersed", "blocked"))
        {
            if (strong || someWork) { code = "unconfirmed"; return VendorOutcome.Unknown; }
            code = "rejected";
            return VendorOutcome.Rejected;
        }

        if (Has(evidence, "unsuccessful", "not successful", "not applied", "not accepted",
                "not completed", "not done", "not split", "not joined", "not moved",
                "not converted", "undone", "skipped"))
        {
            code = "rejected";
            return VendorOutcome.Rejected;
        }

        // Anything hedged or qualified is not completion.
        if (Has(text, "never", "pending", "awaiting", "queued", "will be",
                "scheduled", "in progress", "partially", "may have been", "applied?",
                "processing", "submitted", "finishing", "without success", "dry-run", "dry run",
                "simulation", "with warnings", "but ", " left", "received", "?") ||
            HasWord(text, "not", "request", "sent") ||
            text.Contains("n't"))
        {
            code = "unconfirmed";
            return VendorOutcome.Unknown;
        }

        // Qualification and partial results come before any zero-count rule:
        // "Done (dry run): 0 of 2" and "10.0 of 20 orders" are not no-change.
        if (Has(text, "only ", "remaining") || HasDifferentOf(text))
        {
            code = "unconfirmed";
            return VendorOutcome.Unknown;
        }

        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"(?<![\d.])0 of \d+"))
        {
            if (someWork) { code = "unconfirmed"; return VendorOutcome.Unknown; }
            code = "no_change";
            return VendorOutcome.NoChange;
        }

        if (System.Text.RegularExpressions.Regex.IsMatch(
                text, @"\b(?:nothing|none|zero|no)\b[^,.;]*\bsuccess\b"))
        {
            code = "unconfirmed";
            return VendorOutcome.Unknown;
        }
        bool noWork =
            System.Text.RegularExpressions.Regex.IsMatch(
                text, @"\b(?:nothing|none|zero)\b[^,.;:]*\b(?:moved|joined|converted|cancelled|split|completed|done|applied|filled|executed|placed)\b") ||
            System.Text.RegularExpressions.Regex.IsMatch(
                text, @"\bno (?:orders?|positions?)\b[^,.;:]*\b(?:moved|joined|converted|cancelled|split|completed|done|applied|filled|executed|placed)\b");
        if (noWork && !someWork)
        {
            code = "no_change";
            return VendorOutcome.NoChange;
        }

        if (Has(text, "nothing to join", "nothing to split", "nothing to cancel", "nothing to move", "nothing to convert"))
        {
            code = "no_change";
            return VendorOutcome.NoChange;
        }

        bool zeroCount = System.Text.RegularExpressions.Regex.IsMatch(
            text, @"(?<![\d.])0 (?:orders?|positions?)\b");
        if (zeroCount && !someWork)
        {
            code = "no_change";
            return VendorOutcome.NoChange;
        }

        if (text.Contains("already"))
        {
            if (someWork || HasWord(text, "applied"))
            {
                code = "unconfirmed";
                return VendorOutcome.Unknown;
            }
            code = Has(text, "cancel", "closed", "absent", "removed", "gone") ? "already_absent" : "no_change";
            return code == "already_absent" ? VendorOutcome.AlreadyAbsent : VendorOutcome.NoChange;
        }

        // Consent is a known positive shape only. Any other text, however
        // positive it reads, stays unconfirmed and the caller reads back.
        if (IsKnownPositive(text))
        {
            return VendorOutcome.Applied;
        }

        code = "unconfirmed";
        return VendorOutcome.Unknown;
    }

    /// <summary>
    /// The only text shapes that prove completion. Anchored on purpose: this
    /// list is the whole positive surface, and an unknown paraphrase falls to
    /// unconfirmed instead of becoming a false success.
    /// </summary>
    private static bool IsKnownPositive(string text)
    {
        string[] patterns =
        {
            @"^success[.!]?$",
            @"^ok[.!]?$",
            @"^done[.!]?$",
            @"^completed[.!]?$",
            @"^applied[.!]?$",
            @"^(?:filled|executed|placed)[.!]?$",
            @"^order (?:placed|filled|executed)[.!]?$",
            @"^(?:split|join|move|convert|cancel)(?: order)? (?:done|completed|success)[.!]?$",
            @"^success (?:done|completed)[.!]?$",
            @"^success:\s*(?:true|no errors|0 errors)[.!]?$",
            @"^successfully (?:completed|applied|executed|placed)[.!]?$",
            @"^split done:\s*\d+ ok,\s*0 failed$",
            @"^done:\s*\d+ ok,\s*0 failed$",
            @"^dust conversion success:\s*\d+ assets$",
        };
        foreach (string pattern in patterns)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(text, pattern))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Parse a structured payload. Returns false when it carries no top-level
    /// success/ok boolean, so an unrelated object cannot decide the outcome.
    /// </summary>
    private static bool TryStructured(string payload, out VendorOutcome outcome, out string? code)
    {
        outcome = VendorOutcome.Unknown;
        code = "unconfirmed";
        try
        {
            Newtonsoft.Json.Linq.JToken node = Newtonsoft.Json.Linq.JToken.Parse(payload);
            if (node is Newtonsoft.Json.Linq.JObject obj)
            {
                bool? success = TopLevelBoolean(obj, "success");
                bool? ok = TopLevelBoolean(obj, "ok");
                if (success == false || ok == false)
                {
                    outcome = VendorOutcome.Rejected;
                    code = "rejected";
                    return true;
                }
                if (success == true || ok == true)
                {
                    if (HasErrorPayload(obj))
                    {
                        outcome = VendorOutcome.Unknown;
                        code = "unconfirmed";
                        return true;
                    }
                    outcome = VendorOutcome.Applied;
                    code = null;
                    return true;
                }
            }
        }
        catch (Exception)
        {
            // Malformed JSON or an out-of-range number proves nothing.
        }
        return false;
    }

    /// <summary>True when a JSON object carries error evidence, flag or not.</summary>
    private static bool HasStructuredError(string payload)
    {
        try
        {
            Newtonsoft.Json.Linq.JToken node = Newtonsoft.Json.Linq.JToken.Parse(payload);
            return node is Newtonsoft.Json.Linq.JObject obj && HasErrorPayload(obj);
        }
        catch (Exception)
        {
            // A payload that cannot be parsed or converted is uncertain, not
            // clean; the caller must not erase it into a positive prose match.
            return true;
        }
    }

    private static bool HasErrorPayload(Newtonsoft.Json.Linq.JObject obj)
    {
        Newtonsoft.Json.Linq.JToken? error = obj.GetValue("error", StringComparison.OrdinalIgnoreCase);
        if (error != null && error.Type != Newtonsoft.Json.Linq.JTokenType.Null)
        {
            bool emptyString = error is Newtonsoft.Json.Linq.JValue v &&
                (v.Value == null || string.IsNullOrWhiteSpace(v.ToString()));
            bool emptyContainer = error is Newtonsoft.Json.Linq.JContainer c && !c.HasValues;
            if (!emptyString && !emptyContainer) return true;
        }
        Newtonsoft.Json.Linq.JToken? errors = obj.GetValue("errors", StringComparison.OrdinalIgnoreCase);
        if (errors != null && errors.Type != Newtonsoft.Json.Linq.JTokenType.Null)
        {
            if (errors is Newtonsoft.Json.Linq.JContainer ec && ec.HasValues) return true;
            if (errors is Newtonsoft.Json.Linq.JValue ev && !string.IsNullOrWhiteSpace(ev.ToString())) return true;
        }
        Newtonsoft.Json.Linq.JToken? failed = obj.GetValue("failed", StringComparison.OrdinalIgnoreCase);
        if (failed != null)
        {
            if (failed.Type == Newtonsoft.Json.Linq.JTokenType.Integer && failed.Value<long>() > 0) return true;
            if (failed.Type == Newtonsoft.Json.Linq.JTokenType.Float && failed.Value<double>() > 0) return true;
            if (failed is Newtonsoft.Json.Linq.JContainer fc && fc.HasValues) return true;
        }
        Newtonsoft.Json.Linq.JToken? errorCode = obj.GetValue("errorCode", StringComparison.OrdinalIgnoreCase);
        Newtonsoft.Json.Linq.JToken? errorMessage = obj.GetValue("error_message", StringComparison.OrdinalIgnoreCase);
        if (errorMessage != null && errorMessage.Type != Newtonsoft.Json.Linq.JTokenType.Null &&
            !string.IsNullOrWhiteSpace(errorMessage.ToString()))
        {
            return true;
        }
        Newtonsoft.Json.Linq.JToken? status = obj.GetValue("status", StringComparison.OrdinalIgnoreCase);
        if (status != null && status.Type == Newtonsoft.Json.Linq.JTokenType.String &&
            string.Equals(status.Value<string>(), "failed", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (errorCode != null)
        {
            if (errorCode.Type == Newtonsoft.Json.Linq.JTokenType.Integer && errorCode.Value<long>() != 0) return true;
            if (errorCode.Type == Newtonsoft.Json.Linq.JTokenType.Float &&
                Math.Abs(errorCode.Value<double>()) > double.Epsilon) return true;
            if (errorCode.Type == Newtonsoft.Json.Linq.JTokenType.String &&
                !string.IsNullOrWhiteSpace(errorCode.ToString())) return true;
        }
        return false;
    }

    /// <summary>True when any "N of M" pair reports a partial result.</summary>
    private static bool HasDifferentOf(string text)
    {
        foreach (System.Text.RegularExpressions.Match m in
                 System.Text.RegularExpressions.Regex.Matches(text, @"\b([1-9]\d*) of ([1-9]\d*)\b"))
        {
            if (m.Groups[1].Value != m.Groups[2].Value) return true;
        }
        return false;
    }

    /// <summary>
    /// Result for a write whose reply never arrived. The request may have
    /// reached Core, so this is not a failure of the action and not a success:
    /// it is unconfirmed, and the caller must read the state back before
    /// retrying. Bulk paths may still report per-row timeouts inside an overall
    /// result; a single write uses this shape.
    /// </summary>
    public static CommandResult Unconfirmed(string action, object? data = null, string? detail = null) =>
        CommandResult.Fail(
            $"{action}: sent, no reply — unconfirmed; read back before retrying."
                + (string.IsNullOrEmpty(detail) ? string.Empty : $" {detail}"),
            "unconfirmed",
            data);

    /// <summary>
    /// Turn a vendor reply into a command result whose success flag and domain
    /// code match what the reply actually proves.
    /// </summary>
    public static CommandResult ToResult(string action, string? reply)
    {
        string text = (reply ?? string.Empty).Trim();
        string body = string.IsNullOrEmpty(text) ? "(empty reply)" : text;
        VendorOutcome outcome = Classify(text, out string? code);

        switch (outcome)
        {
            case VendorOutcome.Applied:
                return CommandResult.Ok($"{action}: {body}");

            case VendorOutcome.NoChange:
            case VendorOutcome.AlreadyAbsent:
                return CommandResult.Ok(
                    $"{action}: {body} — no change attributed to this request",
                    new { outcome = code, vendor_reply = body, changes = 0 });

            case VendorOutcome.NotFound:
                return CommandResult.Fail($"{action}: {body}", "not_found");

            case VendorOutcome.Timeout:
                return CommandResult.Fail(
                    $"{action}: {body} — unconfirmed; read back before retrying",
                    "unconfirmed");

            case VendorOutcome.Rejected:
                return CommandResult.Fail($"{action}: {body}", "rejected");

            default:
                return CommandResult.Fail(
                    $"{action}: {body} — unrecognised reply cannot prove completion",
                    "unconfirmed");
        }
    }

    /// <summary>
    /// The first JSON object inside a text reply ("Result: {\"success\":false}").
    /// A reply that starts with a brace is handled as whole JSON before this.
    /// </summary>
    private static string? EmbeddedJsonObject(string text)
    {
        int start = text.IndexOf('{');
        int end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        return text.Substring(start, end - start + 1);
    }

    private static bool? TopLevelBoolean(JObject obj, string name)
    {
        JToken? token = obj.GetValue(name, StringComparison.OrdinalIgnoreCase);
        return token is { Type: JTokenType.Boolean }
            ? token.Value<bool>()
            : null;
    }

    /// <summary>
    /// Match whole words only. Substring matching made "sent" fire on
    /// "absent"/"consent", "not" on "note"/"another", and "0 orders" on
    /// "10 orders"; each of those misreported a real outcome.
    /// </summary>
    private static bool HasWord(string haystack, params string[] words)
    {
        foreach (string word in words)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(
                    haystack,
                    @"(?<!\w)" + System.Text.RegularExpressions.Regex.Escape(word) + @"(?!\w)"))
            {
                return true;
            }
        }
        return false;
    }

    private static bool Has(string haystack, params string[] needles)
    {
        foreach (string needle in needles)
        {
            if (haystack.Contains(needle, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }
}
