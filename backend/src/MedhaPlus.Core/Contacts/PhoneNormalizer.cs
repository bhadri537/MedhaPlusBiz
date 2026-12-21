using MedhaPlus.Core.Common;
using Microsoft.Extensions.Options;
using PhoneNumbers;

namespace MedhaPlus.Core.Contacts;

public interface IPhoneNormalizer
{
    /// <summary>Returns the number in E.164 format (e.g. +919876543210) or null when it is not a valid number.</summary>
    string? Normalize(string? raw);
}

public class PhoneNormalizer(IOptions<MessagingOptions> options) : IPhoneNormalizer
{
    private static readonly PhoneNumberUtil Util = PhoneNumberUtil.GetInstance();
    private readonly string _region = options.Value.DefaultCountry;

    public string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var input = raw.Trim();
        if (input.StartsWith("00")) input = "+" + input[2..];
        try
        {
            var number = Util.Parse(input, _region);
            return Util.IsValidNumber(number) ? Util.Format(number, PhoneNumberFormat.E164) : null;
        }
        catch (NumberParseException)
        {
            return null;
        }
    }
}
