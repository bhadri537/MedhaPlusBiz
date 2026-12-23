using System.Net.Mail;
using System.Text.RegularExpressions;
using PhoneNumbers;

namespace MedhaPlus.Core.Recruitment;

/// <param name="Value">Cleaned address, or the input when it is invalid.</param>
/// <param name="Issue">Null when valid.</param>
/// <param name="Suggestion">A likely correction for an invalid address.</param>
public record EmailCheck(string? Value, string? Issue, string? Suggestion)
{
    public bool IsValid => Value is not null && Issue is null;
}

public record PhoneCheck(string CountryCode, string? Mobile, string? Issue, string? Suggestion)
{
    public bool IsValid => Mobile is not null && Issue is null;
    public string? E164 => IsValid ? CountryCode + Mobile : null;
}

/// <summary>Checks addresses before anything is sent and suggests corrections for common typing mistakes.</summary>
public static partial class RecruitmentValidator
{
    private const string India = "+91";
    private static readonly PhoneNumberUtil Phones = PhoneNumberUtil.GetInstance();

    private static readonly Dictionary<string, string> DomainTypos = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gmial.com"] = "gmail.com", ["gmai.com"] = "gmail.com", ["gmal.com"] = "gmail.com", ["gamil.com"] = "gmail.com",
        ["gmail.co"] = "gmail.com", ["gmail.con"] = "gmail.com", ["gmail.cm"] = "gmail.com", ["gmail.om"] = "gmail.com",
        ["gmail.in"] = "gmail.com", ["gmaill.com"] = "gmail.com", ["gnail.com"] = "gmail.com",
        ["yaho.com"] = "yahoo.com", ["yahooo.com"] = "yahoo.com", ["yahoo.con"] = "yahoo.com",
        ["hotmial.com"] = "hotmail.com", ["hotmail.con"] = "hotmail.com", ["outlok.com"] = "outlook.com", ["outlook.con"] = "outlook.com",
        ["rediffmail.con"] = "rediffmail.com", ["redifmail.com"] = "rediffmail.com",
    };

    [GeneratedRegex(@"^[A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]{1,64}@([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,63}$")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"^[6-9][0-9]{9}$")]
    private static partial Regex IndianMobileRegex();

    [GeneratedRegex(@"(?<![0-9])[6-9][0-9]{9}(?![0-9])")]
    private static partial Regex EmbeddedIndianMobileRegex();

    [GeneratedRegex(@"[\s\-().\u00A0\u2010-\u2015\u200B-\u200F\u202A-\u202E]")]
    private static partial Regex PhoneNoiseRegex();

    public static EmailCheck CheckEmail(string? raw)
    {
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value)) return new EmailCheck(null, null, null);
        if (IsWellFormed(value))
        {
            var at = value.LastIndexOf('@');
            return DomainTypos.TryGetValue(value[(at + 1)..], out var domain)
                ? new EmailCheck(value, $"\"{value[(at + 1)..]}\" looks like a typing mistake", value[..(at + 1)] + domain)
                : new EmailCheck(value, null, null);
        }

        var issue = value.Count(c => c == '@') switch
        {
            0 => "The @ sign is missing",
            > 1 => "It has more than one @ sign",
            _ when value.Any(char.IsWhiteSpace) => "It contains a space",
            _ => "It is not a complete email address",
        };
        var guess = string.Concat(value.Where(c => !char.IsWhiteSpace(c))).Replace(',', '.').Replace("..", ".").Trim('.', ';', '<', '>');
        var parts = guess.Split('@');
        if (parts.Length == 2)
        {
            guess = $"{parts[0].Trim('.')}@{DomainTypos.GetValueOrDefault(parts[1], parts[1])}";
            if (!guess.EndsWith('.') && !parts[1].Contains('.')) guess = parts[1].ToLowerInvariant() is "gmail" or "yahoo" or "outlook" or "hotmail" ? guess + ".com" : guess;
        }
        return new EmailCheck(value, issue, guess != value && IsWellFormed(guess) ? guess : null);
    }

    private static bool IsWellFormed(string v) =>
        v.Length <= 254 && EmailRegex().IsMatch(v) && !v.Contains("..") && !v.StartsWith('.') && !v.Contains(".@") && MailAddress.TryCreate(v, out _);

    /// <summary>Accepts what people type (spaces, 0 or 91 in front, a full +91 number) and splits it into country code and national number.</summary>
    public static PhoneCheck CheckPhone(string? countryCode, string? raw)
    {
        var codeDigits = string.Concat((countryCode ?? "").Where(char.IsAsciiDigit)).TrimStart('0');
        var code = codeDigits.Length == 0 ? India : "+" + codeDigits;
        if (string.IsNullOrWhiteSpace(raw)) return new PhoneCheck(code, null, null, null);

        var s = PhoneNoiseRegex().Replace(raw.Trim(), "");
        if (s.StartsWith("00")) s = "+" + s[2..];
        if (s.StartsWith(India))
        {
            code = India;
            s = s[3..];
        }
        else if (s.StartsWith('+'))
        {
            try
            {
                var parsed = Phones.Parse(s, null);
                code = "+" + parsed.CountryCode;
                s = Phones.GetNationalSignificantNumber(parsed);
            }
            catch (NumberParseException)
            {
                return new PhoneCheck(code, Clip(raw), "The country code is not recognised", null);
            }
        }

        if (code != India)
        {
            if (s.Length == 0 || !s.All(char.IsAsciiDigit)) return new PhoneCheck(code, Clip(raw), "It contains characters that are not digits", null);
            try
            {
                var n = Phones.Parse(code + s, null);
                if (Phones.IsValidNumber(n)) return new PhoneCheck(code, Phones.GetNationalSignificantNumber(n), null, null);
            }
            catch (NumberParseException) { /* reported below */ }
            return new PhoneCheck(code, s, $"It is not a valid number for country code {code}", null);
        }

        s = s switch
        {
            { Length: 13 } when s.StartsWith("091") => s[3..],
            { Length: 12 } when s.StartsWith("91") => s[2..],
            { Length: 11 } when s.StartsWith('0') => s[1..],
            _ => s
        };
        if (IndianMobileRegex().IsMatch(s))
            return s.Distinct().Count() == 1 ? new PhoneCheck(code, s, "All digits are the same", null) : new PhoneCheck(code, s, null, null);

        string? suggestion = null;
        var lookalikes = s.Replace('O', '0').Replace('o', '0').Replace('l', '1').Replace('I', '1');
        if (IndianMobileRegex().IsMatch(lookalikes)) suggestion = lookalikes;
        else if (EmbeddedIndianMobileRegex().Match(s) is { Success: true } m) suggestion = m.Value;

        if (s.Length == 0 || !s.All(char.IsAsciiDigit)) return new PhoneCheck(code, Clip(raw), "It contains characters that are not digits", suggestion);
        if (s.Length != 10) return new PhoneCheck(code, Clip(s), $"It has {s.Length} digits, but Indian mobile numbers have 10", suggestion);
        return new PhoneCheck(code, s, "Indian mobile numbers start with 6, 7, 8 or 9", null);
    }

    private static string Clip(string v) => v.Trim() is { Length: > 40 } t ? t[..40] : v.Trim();
}
