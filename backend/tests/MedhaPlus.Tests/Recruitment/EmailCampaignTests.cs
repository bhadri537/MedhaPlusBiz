using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MedhaPlus.Core.Recruitment;
using MedhaPlus.Tests.Integration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace MedhaPlus.Tests.Recruitment;

public class EmailCampaignTests : IAsyncLifetime
{
    private sealed class Factory(int smtpPort) : ApiFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Email:Host", "127.0.0.1");
            builder.UseSetting("Email:Port", smtpPort.ToString());
            builder.UseSetting("Email:FromAddress", "office@test.local");
            builder.UseSetting("Email:AllowUnencrypted", "true");
        }
    }

    private readonly FakeSmtpServer _smtp = new();
    private readonly Factory _factory;
    private HttpClient _c = null!;
    private int _next = 10000;

    public EmailCampaignTests() => _factory = new Factory(_smtp.Port);

    public async Task InitializeAsync()
    {
        await _factory.InitializeAsync();
        _c = await _factory.AdminClientAsync();
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        _smtp.Dispose();
    }

    private static async Task<JsonElement> Read(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {body}");
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement;
    }

    private async Task<Guid> Person(string name, string? email, bool consent = true) =>
        (await Read(await _c.PostAsJsonAsync("/api/contacts", new { name, phone = "+9198400" + _next++, email, consentGiven = consent }))).GetProperty("id").GetGuid();

    private async Task<Guid> Group(string name, params Guid[] ids) =>
        (await Read(await _c.PostAsJsonAsync("/api/groups", new { name, contactIds = ids }))).GetProperty("id").GetGuid();

    private async Task Drain()
    {
        var d = _factory.Services.GetRequiredService<RecruitmentEmailDispatcher>();
        for (var i = 0; i < 20 && await d.RunOnceAsync(CancellationToken.None); i++) { }
    }

    private async Task<Dictionary<string, JsonElement>> Messages(Guid campaign) =>
        (await Read(await _c.GetAsync($"/api/campaigns/{campaign}/messages"))).GetProperty("items").EnumerateArray().ToDictionary(m => m.GetProperty("recipientName").GetString()!);

    private static string? Text(JsonElement e, string key) => e.GetProperty(key).GetString();

    private async Task<Guid> Create(object request) => (await Read(await _c.PostAsJsonAsync("/api/campaigns", request))).GetProperty("id").GetGuid();

    [Fact]
    public async Task One_email_lists_people_in_the_chosen_fields_and_hides_bcc()
    {
        var (ann, bob, cat) = (await Person("Ann", "ann@example.com"), await Person("Bob", "bob@example.com"), await Person("Cat", "cat@example.com"));
        var (dan, eve, fay) = (await Person("Dan", "dan@example.com"), await Person("Eve", null), await Person("Fay", "fay@example.com", consent: false));
        var nobody = await Person("Nobody", "nobody@example.com");
        var (teachers, parents) = (await Group("Teachers", ann, bob), await Group("Parents", ann, cat, eve, fay, nobody));
        var id = await Create(new
        {
            name = "News", provider = "email", subject = "School news", body = "Hello {FirstName|everyone}", groupIds = new[] { teachers, parents }, contactIds = new[] { dan },
            groupFields = new Dictionary<Guid, string> { [teachers] = "To", [parents] = "Bcc" }, contactFields = new Dictionary<Guid, string> { [bob] = "Cc" },
        });
        var before = await Messages(id);
        Assert.Equal(("To", "Cc", "Bcc", "Bcc"), (Text(before["Ann"], "mailField"), Text(before["Bob"], "mailField"), Text(before["Cat"], "mailField"), Text(before["Dan"], "mailField")));
        Assert.Equal("No valid email address", Text(before["Eve"], "statusReason"));
        Assert.Equal("Skipped", Text(before["Fay"], "status"));

        await Drain();
        Assert.Empty(_smtp.Received); // a draft is never sent
        await Read(await _c.PostAsync($"/api/campaigns/{id}/approve", null));
        await _factory.DrainQueueAsync(); // the WhatsApp worker must leave emails alone
        Assert.Equal("Queued", Text((await Messages(id))["Ann"], "status"));
        await Drain();

        var (_, data) = Assert.Single(_smtp.Received);
        Assert.Equal(["ann@example.com", "bob@example.com", "cat@example.com", "dan@example.com"], Assert.Single(_smtp.Envelopes).Order());
        Assert.Contains("To: Ann <ann@example.com>", data);
        Assert.Contains("Cc: Bob <bob@example.com>", data);
        Assert.Contains("Subject: School news", data);
        Assert.Contains("Hello everyone", data);
        Assert.DoesNotContain("cat@example.com", data);
        Assert.DoesNotContain("dan@example.com", data);
        Assert.DoesNotContain("/unsubscribe?t=", data);

        // The refused address does not stop the others.
        var after = await Messages(id);
        Assert.All(new[] { "Ann", "Bob", "Cat", "Dan" }, n => Assert.Equal("Sent", Text(after[n], "status")));
        Assert.Equal("Failed", Text(after["Nobody"], "status"));
        Assert.Equal("Completed", Text(await Read(await _c.GetAsync($"/api/campaigns/{id}")), "status"));
    }

    [Fact]
    public async Task Large_groups_are_split_and_late_opt_outs_are_left_out()
    {
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++) ids.Add(await Person($"P{i}", $"p{i}@example.com"));
        var id = await Create(new { name = "Split", provider = "email", subject = "Hi", body = "Text", contactIds = ids, batchSize = 2, batchDelaySeconds = 0 });
        await Read(await _c.PostAsync($"/api/campaigns/{id}/approve", null));
        await Read(await _c.PostAsJsonAsync($"/api/contacts/{ids[0]}/opt-out", new { reason = "asked" }));
        await Drain();

        Assert.Equal([1, 1, 2], _smtp.Envelopes.Select(e => e.Count).Order());
        Assert.All(_smtp.Received, r => Assert.Matches(@"(?m)^To: undisclosed-recipients:\s?;", r.Data));
        Assert.Equal(2, _smtp.Received.Count(r => r.Data.Contains("/unsubscribe?t=")));
        Assert.Equal("Skipped", Text((await Messages(id))["P0"], "status"));
    }

    [Fact]
    public async Task An_uploaded_file_is_attached()
    {
        using var form = new MultipartFormDataContent { { new ByteArrayContent("%PDF-test"u8.ToArray()), "file", "fees.pdf" } };
        var url = Text(await Read(await _c.PostAsync("/api/media", form)), "url");
        var id = await Create(new { name = "File", provider = "email", subject = "Fees", body = "See file", contactIds = new[] { await Person("Ann", "ann@example.com") }, mediaUrl = url });
        await Read(await _c.PostAsync($"/api/campaigns/{id}/approve", null));
        await Drain();
        Assert.Contains("attachment.pdf", Assert.Single(_smtp.Received).Data);
    }

    [Fact]
    public async Task Personal_placeholders_and_a_missing_subject_are_refused()
    {
        var ids = new[] { await Person("Ann", "ann@example.com") };
        var personal = await _c.PostAsJsonAsync("/api/campaigns", new { name = "x", provider = "email", subject = "Hi", body = "Dear {FirstName}", contactIds = ids });
        Assert.Equal(HttpStatusCode.BadRequest, personal.StatusCode);
        Assert.Contains("FirstName", await personal.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await _c.PostAsJsonAsync("/api/campaigns", new { name = "x", provider = "email", body = "Hi", contactIds = ids })).StatusCode);
    }

    [Fact]
    public async Task Typed_addresses_need_no_contact_but_known_people_and_opt_outs_are_respected()
    {
        await Person("Ann", "ann@example.com");
        await Person("Fay", "fay@example.com", consent: false);
        await _factory.WithDbAsync(async db =>
        {
            var hash = _factory.Services.GetRequiredService<RecruitmentLinks>().EmailHash("out@example.com");
            db.OptOuts.Add(new MedhaPlus.Core.Domain.OptOut { PhoneHash = hash, Kind = "email" });
            return await db.SaveChangesAsync();
        });
        object To(string email, string field = "Bcc", string? name = null) => new { email, name, field };
        var id = await Create(new
        {
            name = "Typed", provider = "email", subject = "Hi", body = "Text",
            extraRecipients = new[] { To("new@example.com", "To", "New Person"), To("NEW@example.com"), To("ann@example.com", "Cc"), To("fay@example.com"), To("out@example.com") },
        });
        var m = await Messages(id);
        Assert.Equal(["Ann", "Fay", "New Person", "out@example.com"], m.Keys.Order());
        Assert.Equal(JsonValueKind.Null, m["New Person"].GetProperty("contactId").ValueKind);
        Assert.Equal(("Pending", "Cc"), (Text(m["Ann"], "status"), Text(m["Ann"], "mailField")));
        Assert.Equal(("Skipped", "Skipped"), (Text(m["Fay"], "status"), Text(m["out@example.com"], "status")));

        await Read(await _c.PostAsync($"/api/campaigns/{id}/approve", null));
        await Drain();
        Assert.Contains("To: New Person <new@example.com>", Assert.Single(_smtp.Received).Data);

        var typo = await _c.PostAsJsonAsync("/api/campaigns", new { name = "x", provider = "email", subject = "Hi", body = "Text", extraRecipients = new[] { To("a@gmial.com") } });
        Assert.Equal(HttpStatusCode.BadRequest, typo.StatusCode);
        Assert.Contains("a@gmail.com", await typo.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Formatted_text_is_cleaned_and_its_pictures_are_embedded()
    {
        using var form = new MultipartFormDataContent { { new ByteArrayContent([0x89, 0x50, 0x4E, 0x47]), "file", "logo.png" } };
        var url = Text(await Read(await _c.PostAsync("/api/media", form)), "url");
        var id = await Create(new
        {
            name = "Rich", provider = "email", subject = "Hi", extraRecipients = new[] { new { email = "new@example.com" } },
            bodyHtml = $"<p>Dear <strong>{{FirstName|parents}}</strong></p><script>alert(1)</script><p><img src=\"{url}\" onerror=\"alert(2)\" alt=\"Logo\"></p>",
        });
        var c = await Read(await _c.GetAsync($"/api/campaigns/{id}"));
        Assert.Equal("Dear parents\n\n[Image: Logo]", Text(c, "body"));
        Assert.DoesNotContain("alert", Text(c, "bodyHtml"));

        await Read(await _c.PostAsync($"/api/campaigns/{id}/approve", null));
        await Drain();
        var data = Assert.Single(_smtp.Received).Data.Replace("=\r\n", "").Replace("=3D", "=");
        Assert.Contains("<strong>parents</strong>", data);
        Assert.Contains("src=\"cid:image1@medhaplus\"", data);
        Assert.Contains("Content-Id: <image1@medhaplus>", data, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("multipart/related", data);

        var gone = await _c.PostAsJsonAsync("/api/campaigns", new { name = "x", provider = "email", subject = "Hi", bodyHtml = "<img src=\"/media/none.png\">", extraRecipients = new[] { new { email = "new@example.com" } } });
        Assert.Equal(HttpStatusCode.BadRequest, gone.StatusCode);
    }
}
