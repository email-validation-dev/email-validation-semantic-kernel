using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EmailValidation.SemanticKernel;

/// <summary>
/// Keeps the API key out of what the model and its logs read: a broken or hostile proxy in front of our API may quote
/// the Authorization header back in any field of an answer. A value that holds 12 or more characters of the key in a
/// row is never kept; an error code and a request id only in our shape, and a result only in our words.
/// </summary>
internal static class KeyEcho
{
    private const int Run = 12;

    private static readonly Regex CodePattern = new(@"\A[a-z][a-z0-9_]{0,63}\z", RegexOptions.CultureInvariant);
    private static readonly Regex DomainPattern = new(@"\A(?!.{254})(?:[a-zA-Z0-9-]{1,63}\.)+[a-zA-Z0-9-]{2,63}\z", RegexOptions.CultureInvariant);
    private static readonly Regex TimePattern = new(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9:.]{8,18}Z\z", RegexOptions.CultureInvariant);

    /// <summary>What our test address for a typo suggests: the one suggestion of ours with another name.</summary>
    private const string TestSuggestion = "accepted@sandbox.email-validation.org";
    private static readonly Regex RequestIdPattern = new(@"\Areq_[0-9A-Za-z]{22}\z", RegexOptions.CultureInvariant);

    /// <summary>True when <paramref name="text"/> holds 12 or more characters of <paramref name="key"/> in a row (a shorter key: the whole key).</summary>
    internal static bool SharesKey(string? text, string key)
    {
        if (string.IsNullOrEmpty(text) || key.Length == 0) return false;
        if (key.Length < Run) return text.Contains(key, StringComparison.Ordinal);
        for (var i = 0; i + Run <= key.Length; i++)
            if (text.AsSpan().IndexOf(key.AsSpan(i, Run), StringComparison.Ordinal) >= 0) return true;
        return false;
    }

    /// <summary>An error code of our shape without a run of the key, else <c>unexpected_response</c>.</summary>
    internal static string Code(string? code, string key) =>
        code is not null && CodePattern.IsMatch(code) && !SharesKey(code, key) ? code : "unexpected_response";

    /// <summary>A request id of our shape (req_ and 22 letters or digits) without a run of the key, else null.</summary>
    internal static string? RequestId(string? value, string key) =>
        value is not null && RequestIdPattern.IsMatch(value) && !SharesKey(value, key) ? value : null;

    /// <summary>
    /// The result with every text in our API's form, and none that quotes the key: another text is dropped, or null as
    /// the reason, and <paramref name="asked"/>, the address that was checked, stands in for an email that is not it. A
    /// proxy in front of our API could write anything there, for the model to read as an instruction. Every field that is
    /// no text has its type from the SDK, which knows only our API's fields.
    /// </summary>
    internal static JsonObject Result(JsonObject result, string key, string asked)
    {
        foreach (var (name, value) in result.ToList())
        {
            if (value is not JsonValue v || !v.TryGetValue<string>(out var text)) continue;
            if (InForm(name, text, asked) && !SharesKey(text, key)) continue;
            if (name == "email") result[name] = asked;
            else if (name == "reason") result[name] = null;
            else result.Remove(name);
        }
        return result;
    }

    private static bool InForm(string name, string text, string asked) => name switch
    {
        "email" => IsSame(text, asked.Trim()),
        "did_you_mean" => text == TestSuggestion || IsSuggestion(text, asked.Trim()),
        "status" => EmailValidationConstants.Statuses.Contains(text),
        "reason" => EmailValidationConstants.Reasons.Contains(text),
        "action" => EmailValidationConstants.Actions.Contains(text),
        "smtp_provider" => EmailValidationConstants.SmtpProviders.Contains(text),
        "account" => asked.Contains(text, StringComparison.OrdinalIgnoreCase),
        "domain" => IsSame(text, asked.Trim()[(asked.Trim().LastIndexOf('@') + 1)..]),
        "mx_record" => DomainPattern.IsMatch(text),
        "processed_at" => TimePattern.IsMatch(text),
        "request_id" => RequestIdPattern.IsMatch(text),
        _ => false,
    };

    /// <summary>Whether <paramref name="text"/> is the address or the domain <paramref name="own"/>, or that one with its
    /// domain as <c>xn--</c>. A verdict on another address is none on this one.</summary>
    private static bool IsSame(string text, string own)
    {
        try
        {
            if (AddressKey(text) == AddressKey(own)) return true;
            var at = own.LastIndexOf('@') + 1;
            return AddressKey(text) == AddressKey(own[..at] + new IdnMapping().GetAscii(own[at..]));
        }
        catch (ArgumentException)
        {
            return false; // no valid Unicode, or a domain without such a form
        }
    }

    /// <summary>A suggestion of ours: the name that was asked before the @, and a domain after it.</summary>
    private static bool IsSuggestion(string text, string asked)
    {
        var at = text.LastIndexOf('@') + 1;
        return at > 1 && IsSame(text[..at], asked[..(asked.LastIndexOf('@') + 1)]) && DomainPattern.IsMatch(text[at..]);
    }

    /// <summary>An address as two are compared: the name without case in A to Z, the domain in all letters.</summary>
    private static string AddressKey(string address)
    {
        var text = address.Trim();
        var at = text.LastIndexOf('@') + 1;
        var name = text.Substring(0, at).ToCharArray();
        for (var i = 0; i < name.Length; i++)
            if (name[i] >= 'A' && name[i] <= 'Z') name[i] = (char)(name[i] + 32);
        var typed = text.Substring(at);
        var domain = Regex.Replace(typed, "[^\u0530-\u1dff\u1f00-\uffff]+", part => part.Value.ToLowerInvariant());
        var own = domain.IndexOf('\u03c2') >= 0 || !domain.IsNormalized(System.Text.NormalizationForm.FormC);
        return new string(name) + (own ? typed + " " : domain);
    }
}
