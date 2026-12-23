using System.Text.Json;
using MedhaPlus.Core.Recruitment;

namespace MedhaPlus.Tests.Recruitment;

public class RecruitmentValidatorTests
{
    [Theory]
    [InlineData("9840000001")]
    [InlineData("098400 00001")]
    [InlineData("91-98400-00001")]
    [InlineData("+91 98400 00001")]
    [InlineData("0091 9840000001")]
    public void Accepts_the_ways_people_write_indian_mobiles(string raw)
    {
        var r = RecruitmentValidator.CheckPhone(null, raw);
        Assert.True(r.IsValid, r.Issue);
        Assert.Equal("+919840000001", r.E164);
    }

    [Theory]
    [InlineData("98400", null)]
    [InlineData("98400000012", null)]
    [InlineData("5840000001", null)]
    [InlineData("9999999999", null)]
    [InlineData("98400OOOO1", "9840000001")]
    [InlineData("9840000001 / 9840000002", "9840000001")]
    public void Flags_bad_indian_mobiles_and_suggests_a_fix(string raw, string? suggestion)
    {
        var r = RecruitmentValidator.CheckPhone("+91", raw);
        Assert.False(r.IsValid);
        Assert.NotNull(r.Issue);
        Assert.Equal(suggestion, r.Suggestion);
    }

    [Theory]
    [InlineData("+971", "50 123 4567", "+971501234567")]
    [InlineData("91", "+971501234567", "+971501234567")]
    public void Handles_other_country_codes(string code, string raw, string expected) => Assert.Equal(expected, RecruitmentValidator.CheckPhone(code, raw).E164);

    [Theory]
    [InlineData("asha@example.com")]
    [InlineData("a.b+tutor@mail.example.co.in")]
    public void Accepts_valid_emails(string e) => Assert.True(RecruitmentValidator.CheckEmail(e).IsValid);

    [Theory]
    [InlineData("asha@gmial.com", "asha@gmail.com")]
    [InlineData("asha@gmail", "asha@gmail.com")]
    [InlineData("asha @gmail,com", "asha@gmail.com")]
    [InlineData("asha.gmail.com", null)]
    [InlineData("a@b@c.com", null)]
    [InlineData("a..b@c.com", "a.b@c.com")]
    public void Flags_bad_emails_and_suggests_a_fix(string e, string? suggestion)
    {
        var r = RecruitmentValidator.CheckEmail(e);
        Assert.False(r.IsValid);
        Assert.Equal(suggestion, r.Suggestion);
    }

    [Theory]
    [InlineData(550, "5.1.1 No such user", true)]
    [InlineData(550, "User unknown", true)]
    [InlineData(550, "5.7.1 Relaying denied", false)]
    [InlineData(552, "5.2.2 Mailbox full", false)]
    [InlineData(554, "Blocked", false)]
    public void Only_unknown_addresses_make_a_contact_invalid(int code, string text, bool invalid) => Assert.Equal(invalid, SmtpEmailSender.IsUnknownAddress(code, text));

    [Fact]
    public void Reads_brevo_and_sendgrid_events()
    {
        var brevo = EmailEventParser.Parse(JsonSerializer.Deserialize<JsonElement>("""{"event":"hard_bounce","email":"a@b.com","message-id":"<x@y>","reason":"gone"}"""));
        Assert.Equal(new EmailEvent("hard", "a@b.com", "x@y", "gone"), Assert.Single(brevo));
        var sendGrid = EmailEventParser.Parse(JsonSerializer.Deserialize<JsonElement>("""[{"event":"delivered","email":"a@b.com"},{"event":"bounce","type":"blocked","email":"a@b.com"},{"event":"spamreport","email":"c@d.com"}]"""));
        Assert.Equal(["soft", "complaint"], sendGrid.Select(e => e.Kind));
    }
}
