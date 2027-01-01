using System.Globalization;
using System.Text;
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
    private static readonly Regex Labels = new(@"\A(?!.{254})(?:[^.]{1,63}\.)+[^.]{2,63}\z", RegexOptions.CultureInvariant);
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
    /// the reason, and <paramref name="asked"/>, the address that was checked, stands in for an email that our API corrected. A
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
            var (at, ownAt) = (text.LastIndexOf('@') + 1, own.LastIndexOf('@') + 1);
            return AddressKey(text[..at]) == AddressKey(own[..ownAt]) && DomainForm(text[at..]) == DomainForm(own[ownAt..]);
        }
        catch (ArgumentException)
        {
            return false; // no valid Unicode
        }
    }

    /// <summary>Whether an answer is about the address that was asked: a verdict on another one, or on none, is no result. With
    /// the reason <c>normalized</c> our API took the dots at the ends of the name away.</summary>
    internal static bool IsAbout(string? email, string? reason, string asked)
    {
        if (string.IsNullOrEmpty(email)) return false;
        return reason == "normalized" ? IsSame(WithoutDots(email), WithoutDots(asked)) : IsSame(email.Trim(), asked.Trim());
    }

    private static string WithoutDots(string address)
    {
        var text = address.Trim();
        var at = Math.Max(text.LastIndexOf('@'), 0);
        return text[..at].Trim('.') + text[at..];
    }

    /// <summary>A domain as two are compared: small letters in one form, and each <c>xn--</c> label read back. Our API writes ß and
    /// ς as letters of their own; IdnMapping may make them ss and σ.</summary>
    internal static string DomainForm(string domain)
    {
        domain = domain.Normalize(NormalizationForm.FormKC).Replace("\u0130", "i\u0307", StringComparison.Ordinal).ToLowerInvariant();
        domain = string.Join('.', domain.Split('.').Select(label =>
            label.StartsWith("xn--", StringComparison.Ordinal) ? Punycode(label[4..]) ?? label : label));
        return domain.Normalize(NormalizationForm.FormKC);
    }

    /// <summary>RFC 3492, section 6.2. Null for text that is no Punycode.</summary>
    private static string? Punycode(string text)
    {
        var cut = text.LastIndexOf('-');
        var output = text[..Math.Max(cut, 0)].Select(c => (int)c).ToList();
        int code = 128, bias = 72, i = 0;
        for (var next = cut + 1; next < text.Length;)
        {
            var before = i;
            for (int weight = 1, k = 36; ; k += 36)
            {
                if (next == text.Length) return null;
                var c = text[next++];
                var digit = c is >= 'a' and <= 'z' ? c - 'a' : c is >= '0' and <= '9' ? c - '0' + 26 : -1;
                if (digit < 0 || digit > (int.MaxValue - i) / weight) return null;
                i += digit * weight;
                var threshold = Math.Clamp(k - bias, 1, 26);
                if (digit < threshold) break;
                if (weight > int.MaxValue / (36 - threshold)) return null;
                weight *= 36 - threshold;
            }
            var length = output.Count + 1;
            var delta = before == 0 ? i / 700 : (i - before) / 2;
            delta += delta / length;
            for (bias = 0; delta > 455; bias += 36) delta /= 35;
            bias += 36 * delta / (delta + 38);
            if (i / length > 0x10FFFF - code) return null;
            code += i / length;
            if (!Rune.IsValid(code)) return null;
            i %= length;
            output.Insert(i++, code);
        }
        return string.Concat(output.Select(c => char.ConvertFromUtf32(c)));
    }

    /// <summary>A suggestion of ours: the name that was asked before the @, and a domain after it.</summary>
    private static bool IsSuggestion(string text, string asked)
    {
        var at = text.LastIndexOf('@') + 1;
        return at > 1 && IsSame(text[..at], asked[..(asked.LastIndexOf('@') + 1)]) && IsDomain(text[at..]);
    }

    /// <summary>Whether a text has the shape of a domain, in ASCII or in letters, marks and digits of any alphabet that
    /// show.</summary>
    private static bool IsDomain(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is '-' or '.' or 0xB7 or 0x30FB) continue;
            // letters, marks and digits come first in the list of categories
            if (Rune.GetUnicodeCategory(rune) > UnicodeCategory.OtherNumber) return false;
            // fillers and variation selectors, which nobody sees
            if (rune.Value is 0x34F or 0x115F or 0x1160 or 0x17B4 or 0x17B5 or (>= 0x180B and <= 0x180F) or 0x3164
                or (>= 0xFE00 and <= 0xFE0F) or 0xFFA0 or (>= 0xE0100 and <= 0xE01EF)) return false;
        }
        return Labels.IsMatch(text);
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
        var own = domain.IndexOf('\u03c2') >= 0 || !domain.IsNormalized(NormalizationForm.FormC);
        return new string(name) + (own ? typed + " " : domain);
    }
}
