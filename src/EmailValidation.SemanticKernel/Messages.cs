using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EmailValidation.SemanticKernel;

/// <summary>
/// What the model reads: the function's description, its argument and the error results. The same texts as our other
/// agent tools', so they behave alike. Nothing here promises an accuracy or a speed.
/// </summary>
public static class Messages
{
    /// <summary>The longest function description OpenAI's chat API accepts.</summary>
    public const int MaxDescription = 1024;

    /// <summary>The function's description.</summary>
    public const string Description =
        "Checks whether one email address can receive mail. "
        + "Call it before you send to or store an address, or when asked to verify one. "
        + "One address per call; only addresses the user gave or asked about, never one twice in a task "
        + "(each completed check uses one credit of the email-validation.org account whose API key this tool was "
        + "configured with; unknown results are free).\n"
        + "Returns JSON with `status`, `reason`, `action` (send, send_with_caution, remove or retry_later) and "
        + "`did_you_mean` (a likely typo's fix).\n"
        + "Statuses:\n"
        + "- valid: mail should arrive. Still follow `action`: a spamtrap reason has action remove.\n"
        + "- invalid: mail will not arrive (`reason` says why).\n"
        + "- catch_all: the domain accepts any address, so this one cannot be confirmed.\n"
        + "- unknown: no definite answer this time. This is NOT invalid: say it could not be confirmed; checking later "
        + "often succeeds.\n"
        + "- disposable: a temporary-mail address.\n"
        + "An `error` object instead means the address was NOT checked: say the check failed and why; never "
        + "guess or invent a status.";

    /// <summary>The <c>email</c> argument's description.</summary>
    public const string EmailDescription =
        "The one email address to check, exactly as the user gave it, for example jane@example.com. "
        + "One address per call.";

    /// <summary>The return value's description.</summary>
    public const string ReturnDescription =
        "The validation result as JSON, or a JSON object with one `error` (the address was not checked).";

    /// <summary>The five statuses of a validation result.</summary>
    public static readonly IReadOnlyList<string> Statuses = ["valid", "invalid", "catch_all", "unknown", "disposable"];

    private const string MayHaveBeenUsed =
        "The request may still have reached the service and used a credit. Do not repeat it by yourself.";

    private const string Unreadable =
        "The API gave an answer this tool could not read, so the address was not checked. "
        + MayHaveBeenUsed;

    internal static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>An error result: no status field, so a failed check can never be read as a verdict on the address.</summary>
    internal static string Payload(string code, string message, bool canRetry, int? httpStatus = null,
        string? requestId = null, int? retryAfterSeconds = null)
    {
        var error = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
            ["address_checked"] = false,
            ["can_retry"] = canRetry,
            ["retry_after_seconds"] = retryAfterSeconds,
            ["http_status"] = httpStatus,
            ["request_id"] = requestId,
        };
        return new JsonObject { ["error"] = error }.ToJsonString(Json);
    }

    private static string Wait(int? seconds, string fallback) =>
        seconds is null ? fallback : $"Wait {seconds} second{(seconds == 1 ? "" : "s")} before checking again.";

    /// <summary>
    /// Our own fixed text per error code (never the API's message, never the key or the address). A code or request id
    /// that quotes the key, or is not in our shape, is not passed on.
    /// </summary>
    internal static string FromError(EmailValidationException error, double clientTimeoutSeconds, string key)
    {
        var code = KeyEcho.Code(error.Code, key);
        var retryAfter = error.RetryAfter;
        string text;
        bool retry;
        switch (code)
        {
            case "timeout":
                text = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"No answer within {clientTimeoutSeconds:0.###} seconds, so the address was not checked; this says "
                    + $"nothing about whether it can receive mail. {MayHaveBeenUsed}");
                retry = false;
                break;
            case "connection_error":
                text = "The email-validation.org API could not be reached, so the address was not checked; this says "
                    + $"nothing about whether it can receive mail. {MayHaveBeenUsed}";
                retry = false;
                break;
            case "unauthorized":
                text = "The API key was refused (wrong or revoked), so the address was not checked. The developer must "
                    + "set a valid key; retrying will not help.";
                retry = false;
                break;
            case "insufficient_credits":
                text = "The email-validation.org account has no credits left, so the address was not checked and nothing "
                    + "was charged. Credits must be added in the dashboard; retrying will not help until then.";
                retry = false;
                break;
            case "forbidden":
                text = "This API key or account may not validate addresses (for example the key lacks the "
                    + "\"Validate addresses\" permission), so the address was not checked. Retrying will not help.";
                retry = false;
                break;
            case "rate_limited" or "abuse_throttled":
                text = "Too many checks in a short time, so the address was not checked. "
                    + Wait(retryAfter, "Wait a little before checking again.");
                retry = true;
                break;
            case "key_daily_cap":
                text = "This API key has reached its daily limit of checks, so the address was not checked. The limit "
                    + "resets the next day; retrying today will not help.";
                retry = false;
                break;
            case "service_unavailable" or "upstream_capacity":
                text = "The service is busy or briefly unavailable, so the address was not checked. "
                    + Wait(retryAfter, "Try again later.");
                retry = true;
                break;
            case "internal_error":
                text = "The API had an internal error, so the address was not checked. Try again later.";
                retry = true;
                break;
            case "invalid_request" or "length_required" or "payload_too_large":
                text = "The API refused the request as malformed, so the address was not checked.";
                retry = false;
                break;
            case "unexpected_response":
                text = Unreadable;
                retry = false;
                break;
            default:
                text = $"The API answered with an error ({code}), so the address was not checked.";
                retry = false;
                break;
        }
        return Payload(code, text, retry, error.Status == 0 ? null : error.Status, KeyEcho.RequestId(error.RequestId, key),
            retryAfter);
    }

    /// <summary>A 200 answer that is not a validation result (code unexpected_response, http_status 200).</summary>
    internal static string NotAResult() => Payload("unexpected_response", Unreadable, canRetry: false, httpStatus: 200);

    /// <summary>The model's call had no one string <c>email</c>: nothing was sent.</summary>
    internal static string InvalidArguments() => Payload(
        "invalid_arguments",
        "The tool takes one argument, `email`: the address to check, as a string. Nothing was checked.",
        canRetry: false);

    /// <summary>One address and nothing around it: no link, list, display name or other text. At most 64
    /// ASCII characters before the @; behind it no sign but <c>-</c> and <c>.</c>.</summary>
    private static readonly Regex Address = new(
        @"^[A-Za-z0-9!$%&'*+.=^_`{|}~-]{1,64}@[^\s!-,/:-@\[-`{-~]+\.[^\s.!-,/:-@\[-`{-~]{2,}\z", RegexOptions.CultureInvariant);

    /// <summary>The one address in <paramref name="value"/>, without spaces around it; null for any other text, which
    /// is never sent.</summary>
    internal static string? OneAddress(string value)
    {
        var text = value.Trim();
        if (text.Length > 254) return null;
        foreach (var rune in text.EnumerateRunes())
        {
            // the signs of ASCII, and a dot inside a word
            if (rune.Value is > 0x20 and < 0x7F or 0xB7 or 0x30FB) continue;
            // letters, marks and digits come first in the list of categories; half a surrogate pair is read as U+FFFD, a symbol
            if (Rune.GetUnicodeCategory(rune) > UnicodeCategory.OtherNumber) return null;
            // fillers and variation selectors, which nobody sees
            if (rune.Value is 0x34F or 0x115F or 0x1160 or 0x17B4 or 0x17B5 or (>= 0x180B and <= 0x180F) or 0x3164
                or (>= 0xFE00 and <= 0xFE0F) or 0xFFA0 or (>= 0xE0100 and <= 0xE01EF)) return null;
        }
        return Address.IsMatch(text) ? text : null;
    }

    /// <summary>The <c>email</c> string is not one address (<see cref="OneAddress"/>): nothing was sent. The text never
    /// repeats it.</summary>
    internal static string NotAnAddress() => Payload(
        "not_an_address",
        "The `email` value is not one email address (for example it is empty, a link, a list of addresses or other "
        + "text), so nothing was checked and nothing was charged. Pass exactly one address, as the user gave it.",
        canRetry: false);
}
