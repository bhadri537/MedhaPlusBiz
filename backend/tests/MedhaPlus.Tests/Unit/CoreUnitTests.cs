using System.Text;
using System.Text.Json.Nodes;
using MedhaPlus.Core.Channels;
using MedhaPlus.Core.Common;
using MedhaPlus.Core.Contacts;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Exports;
using MedhaPlus.Core.Messaging;
using MedhaPlus.Core.Providers;
using MedhaPlus.Core.Security;
using MedhaPlus.Core.Webhooks;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Tests.Unit;

public class TemplateRendererTests
{
    [Fact]
    public void Replaces_placeholders_case_insensitively()
    {
        var r = TemplateRenderer.Render("Hi {name}, welcome to {CITY}!", new Dictionary<string, string?> { ["Name"] = "Asha", ["City"] = "Chennai" });
        Assert.Equal("Hi Asha, welcome to Chennai!", r.Text);
        Assert.Empty(r.MissingVariables);
    }

    [Fact]
    public void Uses_default_and_reports_missing()
    {
        var r = TemplateRenderer.Render("Hi {Name}, offers in {City|your city}. {Code}", new Dictionary<string, string?> { ["Name"] = "Asha" });
        Assert.Equal("Hi Asha, offers in your city.", r.Text);
        Assert.Equal(["Code"], r.MissingVariables);
    }

    [Fact]
    public void Supports_literal_braces() =>
        Assert.Equal("Use {Name} literally", TemplateRenderer.Render("Use {{Name}} literally", new Dictionary<string, string?>()).Text);

    [Fact]
    public void Extracts_variables() =>
        Assert.Equal(["FirstName", "City", "Company"], TemplateRenderer.ExtractVariables("{FirstName} {City|x} {Company} {firstname}"));

    [Fact]
    public void Contact_values_include_first_name_and_custom_attributes()
    {
        var c = new Contact { Name = "Vikram Iyer", City = "Bengaluru", Attributes = new() { ["Company"] = "Iyer Tech" } };
        var r = TemplateRenderer.Render("{FirstName} at {Company}, {City}", TemplateRenderer.ValuesFor(c));
        Assert.Equal("Vikram at Iyer Tech, Bengaluru", r.Text);
    }
}

public class PhoneNormalizerTests
{
    private readonly PhoneNormalizer _n = new(Options.Create(new MessagingOptions { DefaultCountry = "IN" }));

    [Theory]
    [InlineData("98400 00001", "+919840000001")]
    [InlineData("+91-98400-00001", "+919840000001")]
    [InlineData("0091 9840000001", "+919840000001")]
    [InlineData("+1 (650) 555-1234", "+16505551234")]
    public void Normalizes_to_E164(string raw, string expected) => Assert.Equal(expected, _n.Normalize(raw));

    [Theory]
    [InlineData("")]
    [InlineData("12")]
    [InlineData("not a phone")]
    public void Rejects_invalid(string raw) => Assert.Null(_n.Normalize(raw));
}

public class CryptoTests
{
    [Fact]
    public void Encrypts_with_random_nonce_and_round_trips()
    {
        var enc = new AesGcmFieldEncryptor("test-key");
        var a = enc.Encrypt("+919840000001");
        var b = enc.Encrypt("+919840000001");
        Assert.StartsWith("v1:", a);
        Assert.NotEqual(a, b);
        Assert.Equal("+919840000001", enc.Decrypt(a));
    }

    [Fact]
    public void Plaintext_values_are_passed_through() => Assert.Equal("legacy", new AesGcmFieldEncryptor("k").Decrypt("legacy"));

    [Fact]
    public void Tampered_ciphertext_fails()
    {
        var enc = new AesGcmFieldEncryptor("k");
        var c = enc.Encrypt("secret");
        var bytes = Convert.FromBase64String(c[3..]);
        bytes[^1] ^= 1;
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => enc.Decrypt("v1:" + Convert.ToBase64String(bytes)));
    }

    [Fact]
    public void Keyed_hash_is_deterministic_and_key_dependent()
    {
        Assert.Equal(new HmacHasher("a").Keyed("x"), new HmacHasher("a").Keyed("x"));
        Assert.NotEqual(new HmacHasher("a").Keyed("x"), new HmacHasher("b").Keyed("x"));
    }

    [Fact]
    public void Missing_key_is_rejected() => Assert.Throws<InvalidOperationException>(() => new AesGcmFieldEncryptor(""));
}

public class ContactImportParsingTests
{
    private static Stream S(string s) => new MemoryStream(Encoding.UTF8.GetBytes(s));

    [Fact]
    public void Parses_csv_with_headers_and_semicolons()
    {
        var rows = ContactImportService.Parse(S("Name;Phone;Company\nAsha;+919840000001;Raman Traders\n"), "c.csv");
        Assert.Single(rows);
        Assert.Equal("Raman Traders", rows[0].Fields["company"]);
    }

    [Fact]
    public void Parses_vcard_with_folding_and_grouped_properties()
    {
        var vcf = "BEGIN:VCARD\r\nVERSION:3.0\r\nN:Raman;Asha;;;\r\nitem1.TEL;type=CELL:+91 98400\r\n 00001\r\nEMAIL:asha@example.com\r\nEND:VCARD\r\nBEGIN:VCARD\r\nFN:Vikram\r\nTEL:9840000002\r\nEND:VCARD\r\n";
        var rows = ContactImportService.Parse(S(vcf), "phone.vcf");
        Assert.Equal(2, rows.Count);
        Assert.Equal("Asha Raman", rows[0].Fields["name"]);
        Assert.Equal("+91 9840000001", rows[0].Fields["phone"]);
        Assert.Equal("Vikram", rows[1].Fields["name"]);
    }

    [Fact]
    public void Parses_excel()
    {
        using var wb = new ClosedXML.Excel.XLWorkbook();
        var ws = wb.AddWorksheet("Contacts");
        ws.Cell(1, 1).Value = "Name"; ws.Cell(1, 2).Value = "Mobile";
        ws.Cell(2, 1).Value = "Meera"; ws.Cell(2, 2).Value = 919840000003d;
        var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;
        var rows = ContactImportService.Parse(ms, "c.xlsx");
        Assert.Equal("919840000003", rows[0].Fields["mobile"]);
    }

    [Fact]
    public void Rejects_unknown_extension() => Assert.Throws<MedhaPlus.Core.ValidationException>(() => ContactImportService.Parse(S("x"), "c.pdf"));
}

public class ChannelExportParserTests
{
    [Fact]
    public void Parses_android_export_with_multiline_and_attachments()
    {
        var txt = """
            12/03/2025, 09:15 - Jobs Digest: We're hiring! Apply https://example.com/j/1.
            13/03/2025, 10:02 - Jobs Digest: IMG-20250313-WA0001.jpg (file attached)
            Office photos
            second line
            13/03/2025, 18:45 - Messages and calls are end-to-end encrypted.
            """;
        var msgs = ChannelExportParser.ParseWhatsAppText(txt);
        Assert.Equal(3, msgs.Count);
        Assert.Equal(new DateTime(2025, 3, 12, 9, 15, 0, DateTimeKind.Utc), msgs[0].PostedAt);
        Assert.Equal(["https://example.com/j/1"], msgs[0].Links);
        Assert.Equal("Jobs Digest", msgs[0].Author);
        Assert.Equal(["IMG-20250313-WA0001.jpg"], msgs[1].Images);
        Assert.Equal("Office photos\nsecond line", msgs[1].Text);
        Assert.Null(msgs[2].Author);
    }

    [Fact]
    public void Parses_ios_export_with_am_pm_and_detects_month_first()
    {
        var txt = "[3/25/25, 9:05:10 PM] Deals: \u200e<attached: 00000012-PHOTO-2025-03-25.jpg>\n[3/26/25, 7:00:00 AM] Deals: 30% off today";
        var msgs = ChannelExportParser.ParseWhatsAppText(txt, dayFirst: true);
        Assert.Equal(2, msgs.Count);
        Assert.Equal(new DateTime(2025, 3, 25, 21, 5, 10, DateTimeKind.Utc), msgs[0].PostedAt);
        Assert.Equal(["00000012-PHOTO-2025-03-25.jpg"], msgs[0].Attachments);
    }

    [Fact]
    public void Parses_json_array()
    {
        var json = """[{"date":"2025-03-01T10:00:00Z","author":"A","text":"See https://x.test/a","attachments":["doc.pdf"]}]""";
        var msgs = ChannelExportParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(json)), "x.json");
        Assert.Single(msgs);
        Assert.Equal(["https://x.test/a"], msgs[0].Links);
        Assert.Equal(["doc.pdf"], msgs[0].Attachments);
    }

    [Fact]
    public void Categorises_by_keyword_rules()
    {
        var svc = new ChannelService(null!, Options.Create(new ChannelOptions()));
        Assert.Equal("Jobs", svc.Categorize("We are HIRING engineers"));
        Assert.Equal("Offers", svc.Categorize("Flat 30% off"));
        Assert.Equal("General", svc.Categorize("Good morning"));
    }
}

public class ProviderTests
{
    [Fact]
    public void Deep_link_encodes_text_and_strips_plus()
    {
        var link = DeepLinkProvider.BuildLink("+919840000001", "Hi Asha & team");
        Assert.Equal("https://wa.me/919840000001?text=Hi%20Asha%20%26%20team", link);
    }

    [Fact]
    public void Meta_payload_for_text_image_and_template()
    {
        var text = MetaCloudApiProvider.BuildPayload(new OutgoingMessage(Guid.NewGuid(), "+919840000001", "Hello", null, null, null, null, []));
        Assert.Equal("919840000001", text["to"]!.GetValue<string>());
        Assert.Equal("Hello", text["text"]!["body"]!.GetValue<string>());

        var image = MetaCloudApiProvider.BuildPayload(new OutgoingMessage(Guid.NewGuid(), "+1", "Caption", "https://x.test/a.png", "image/png", null, null, []));
        Assert.Equal("image", image["type"]!.GetValue<string>());
        Assert.Equal("Caption", image["image"]!["caption"]!.GetValue<string>());

        var doc = MetaCloudApiProvider.BuildPayload(new OutgoingMessage(Guid.NewGuid(), "+1", "", "https://x.test/files/brochure.pdf", "application/pdf", null, null, []));
        Assert.Equal("brochure.pdf", doc["document"]!["filename"]!.GetValue<string>());

        var tpl = MetaCloudApiProvider.BuildPayload(new OutgoingMessage(Guid.NewGuid(), "+1", "ignored", null, null, "offer_v1", "en", ["Asha", "Chennai"]));
        Assert.Equal("offer_v1", tpl["template"]!["name"]!.GetValue<string>());
        Assert.Equal("Chennai", tpl["template"]!["components"]![0]!["parameters"]![1]!["text"]!.GetValue<string>());

        var group = MetaCloudApiProvider.BuildPayload(new OutgoingMessage(Guid.NewGuid(), "GROUP123", "Hi all", null, null, null, null, [], ToGroup: true));
        Assert.Equal("group", group["recipient_type"]!.GetValue<string>());
        Assert.Equal("GROUP123", group["to"]!.GetValue<string>());
    }

    [Fact]
    public void Meta_webhook_parser_reads_statuses_messages_and_group_links()
    {
        var json = """
            {"object":"whatsapp_business_account","entry":[{"changes":[{"value":{
              "contacts":[{"wa_id":"919840000001","profile":{"name":"Asha"}}],
              "messages":[{"from":"919840000001","id":"wamid.IN1","timestamp":"1735689600","type":"text","text":{"body":"STOP"}}],
              "statuses":[{"id":"wamid.OUT1","status":"read","timestamp":"1735689700"},
                          {"id":"wamid.OUT2","status":"failed","timestamp":"1735689700","errors":[{"code":131026,"title":"Message undeliverable"}]}],
              "groups":[{"group_id":"G1","invite_link":"https://chat.whatsapp.com/abc"}]
            }}]}]}
            """;
        var batch = MetaWebhookParser.Parse(json);
        Assert.Equal("+919840000001", batch.Messages[0].From);
        Assert.Equal("Asha", batch.Messages[0].FromName);
        Assert.Equal("STOP", batch.Messages[0].Body);
        Assert.Equal(MessageStatus.Read, batch.Statuses[0].Status);
        Assert.Contains("131026", batch.Statuses[1].Error);
        Assert.Equal("https://chat.whatsapp.com/abc", batch.GroupLinks[0].InviteLink);
    }

    [Fact]
    public void Meta_signature_verification()
    {
        const string body = "{\"a\":1}";
        var sig = WebhookService.Sign("app-secret", body); // same sha256= HMAC format Meta uses
        Assert.True(MetaCloudApiProvider.VerifySignature("app-secret", body, sig));
        Assert.False(MetaCloudApiProvider.VerifySignature("app-secret", body + " ", sig));
        Assert.False(MetaCloudApiProvider.VerifySignature("app-secret", body, null));
    }

    [Fact]
    public void Media_kind_from_mime_or_extension()
    {
        Assert.Equal("video", MetaCloudApiProvider.MediaKind("video/mp4", null));
        Assert.Equal("image", MetaCloudApiProvider.MediaKind(null, "https://x/a.JPG"));
        Assert.Equal("document", MetaCloudApiProvider.MediaKind(null, "https://x/a.pdf"));
        Assert.Null(MetaCloudApiProvider.MediaKind(null, null));
    }
}

public class ExportFormattingTests
{
    [Fact]
    public void Csv_joins_lists_and_quotes_fields()
    {
        var rows = new List<object> { new ChannelMessageRow(Guid.Empty, "Ch", new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc), "A", "Jobs", "Hello, world", ["https://a", "https://b"], [], []) };
        var csv = Encoding.UTF8.GetString(ExportService.ToCsv(rows)).TrimStart('\uFEFF');
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("Id,Channel,PostedAt,Author,Category,Text,Links", lines[0]);
        Assert.Contains("\"Hello, world\"", lines[1]);
        Assert.Contains("https://a; https://b", lines[1]);
        Assert.Contains("2025-01-02 03:04:05Z", lines[1]);
    }
}
