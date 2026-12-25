using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Webhooks;
using Microsoft.EntityFrameworkCore;

namespace MedhaPlus.Tests.Integration;

[Collection("api")]
public class ApiTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static string UniquePhone() => "+9198" + Random.Shared.Next(10000000, 99999999);

    private static async Task<T> Read<T>(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return JsonSerializer.Deserialize<T>(text, Json)!;
    }

    private async Task<JsonElement> CreateContact(HttpClient c, string name, string? phone = null, bool consent = true, string? city = null) =>
        await Read<JsonElement>(await c.PostAsJsonAsync("/api/contacts", new { name, phone = phone ?? UniquePhone(), city, consentGiven = consent, attributes = new { Company = name + " Co" } }));

    [Fact]
    public async Task Requires_authentication_and_rejects_bad_credentials()
    {
        var anon = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/contacts")).StatusCode);
        var bad = await anon.PostAsJsonAsync("/api/auth/login", new { email = ApiFactory.AdminEmail, password = "wrong" });
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/swagger/v1/swagger.json")).StatusCode);
    }

    [Fact]
    public async Task Viewer_role_cannot_modify()
    {
        var admin = await factory.AdminClientAsync();
        var email = $"viewer{Guid.NewGuid():N}@test.local";
        await Read<JsonElement>(await admin.PostAsJsonAsync("/api/users", new { email, displayName = "V", password = "Viewer@123", role = "Viewer" }));
        var viewer = factory.CreateClient();
        var login = await Read<JsonElement>(await viewer.PostAsJsonAsync("/api/auth/login", new { email, password = "Viewer@123" }));
        viewer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.GetProperty("token").GetString());
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/contacts")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync("/api/contacts", new { name = "X", phone = UniquePhone() })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/api-keys")).StatusCode);
    }

    [Fact]
    public async Task Contacts_are_encrypted_at_rest_and_phone_is_unique()
    {
        var c = await factory.AdminClientAsync();
        var phone = UniquePhone();
        var contact = await CreateContact(c, "Asha Raman", phone, city: "Chennai");
        var id = contact.GetProperty("id").GetGuid();
        Assert.Equal(phone, contact.GetProperty("phone").GetString());

        var raw = await factory.RawSqlScalarAsync($"SELECT \"Phone\" FROM \"Contacts\" WHERE \"Id\" = '{id}'");
        Assert.StartsWith("v1:", raw);
        Assert.DoesNotContain(phone[3..], raw);

        var dup = await c.PostAsJsonAsync("/api/contacts", new { name = "Dup", phone });
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);

        // Exact phone search works through the keyed hash even though the column is encrypted.
        var found = await Read<JsonElement>(await c.GetAsync($"/api/contacts?search={Uri.EscapeDataString(phone)}"));
        Assert.Equal(1, found.GetProperty("total").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/contacts/{id}")).StatusCode);
    }

    [Fact]
    public async Task Imports_csv_into_group_with_custom_fields()
    {
        var c = await factory.AdminClientAsync();
        var group = await Read<JsonElement>(await c.PostAsJsonAsync("/api/groups", new { name = "Import " + Guid.NewGuid().ToString("N")[..6] }));
        var p1 = UniquePhone();
        var csv = $"Name,Mobile Number,City,Company Name,Consent\nMeera Nair,{p1},Kochi,Nair Foods,yes\nBad Row,123,X,Y,yes\nSecond,{p1},Kochi,Dup,yes\n";
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "contacts.csv" },
            { new StringContent(group.GetProperty("id").GetString()!), "groupId" },
            { new StringContent("false"), "consentGiven" },
        };
        var result = await Read<JsonElement>(await c.PostAsync("/api/contacts/import", form));
        Assert.Equal(1, result.GetProperty("created").GetInt32());
        Assert.Equal(2, result.GetProperty("skipped").GetInt32());

        var members = await Read<JsonElement>(await c.GetAsync($"/api/groups/{group.GetProperty("id").GetString()}/members"));
        Assert.Equal(1, members.GetArrayLength());
        var contact = await Read<JsonElement>(await c.GetAsync($"/api/contacts/{members[0].GetProperty("contactId").GetString()}"));
        Assert.Equal("Nair Foods", contact.GetProperty("attributes").GetProperty("CompanyName").GetString());
        Assert.True(contact.GetProperty("consentGiven").GetBoolean());
    }

    [Fact]
    public async Task Group_campaign_personalises_checks_compliance_and_tracks_delivery()
    {
        var c = await factory.AdminClientAsync();
        var tag = Guid.NewGuid().ToString("N")[..6];
        var a = await CreateContact(c, $"Asha {tag}", city: "Chennai");
        var b = await CreateContact(c, $"Bala {tag}", city: null);
        var noConsent = await CreateContact(c, $"Chitra {tag}", consent: false);
        var optedOut = await CreateContact(c, $"Dev {tag}");
        await Read<JsonElement>(await c.PostAsJsonAsync($"/api/contacts/{optedOut.GetProperty("id").GetString()}/opt-out", new { reason = "test" }));

        var ids = new[] { a, b, noConsent, optedOut }.Select(x => x.GetProperty("id").GetGuid()).ToList();
        var group = await Read<JsonElement>(await c.PostAsJsonAsync("/api/groups", new { name = $"Campaign group {tag}", contactIds = ids }));
        var groupId = group.GetProperty("id").GetString();

        var body = "Hi {FirstName} from {City|your city}, greetings from {Company}";
        var campaign = await Read<JsonElement>(await c.PostAsJsonAsync("/api/campaigns",
            new { name = $"Test {tag}", body, groupIds = new[] { groupId }, batchSize = 1, batchDelaySeconds = 0, provider = "simulator" }));
        var cid = campaign.GetProperty("id").GetString();
        Assert.Equal("Draft", campaign.GetProperty("status").GetString());

        var preview = await Read<JsonElement>(await c.GetAsync($"/api/campaigns/{cid}/messages"));
        var items = preview.GetProperty("items").EnumerateArray().ToDictionary(m => m.GetProperty("recipientName").GetString()!);
        Assert.Equal($"Hi Asha from Chennai, greetings from Asha {tag} Co", items[$"Asha {tag}"].GetProperty("body").GetString());
        Assert.Equal($"Hi Bala from your city, greetings from Bala {tag} Co", items[$"Bala {tag}"].GetProperty("body").GetString());
        Assert.Equal("Skipped", items[$"Chitra {tag}"].GetProperty("status").GetString());
        Assert.Contains("consent", items[$"Chitra {tag}"].GetProperty("statusReason").GetString());
        Assert.Contains("opted out", items[$"Dev {tag}"].GetProperty("statusReason").GetString());

        // Nothing is sent before approval.
        await factory.DrainQueueAsync();
        var draft = await Read<JsonElement>(await c.GetAsync($"/api/campaigns/{cid}"));
        Assert.Equal(2, draft.GetProperty("stats").GetProperty("pending").GetInt32());

        await Read<JsonElement>(await c.PostAsync($"/api/campaigns/{cid}/approve", null));
        await factory.DrainQueueAsync();

        var done = await Read<JsonElement>(await c.GetAsync($"/api/campaigns/{cid}"));
        Assert.Equal("Completed", done.GetProperty("status").GetString());
        Assert.Equal(2, done.GetProperty("stats").GetProperty("read").GetInt32());
        Assert.Equal(2, done.GetProperty("stats").GetProperty("skipped").GetInt32());

        // Same message again within 24h is blocked as a duplicate.
        var again = await Read<JsonElement>(await c.PostAsJsonAsync("/api/campaigns", new { name = $"Again {tag}", body, groupIds = new[] { groupId } }));
        Assert.Equal(4, again.GetProperty("stats").GetProperty("skipped").GetInt32());
        var dupMsgs = await Read<JsonElement>(await c.GetAsync($"/api/campaigns/{again.GetProperty("id").GetString()}/messages"));
        Assert.Contains(dupMsgs.GetProperty("items").EnumerateArray(), m => m.GetProperty("statusReason").GetString()!.StartsWith("Duplicate"));

        // Report export.
        var report = await c.GetAsync($"/api/campaigns/{cid}/report?format=csv");
        Assert.Contains($"Asha {tag}", await report.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Api_key_can_send_and_deep_link_workflow_requires_user_confirmation()
    {
        var admin = await factory.AdminClientAsync();
        var created = await Read<JsonElement>(await admin.PostAsJsonAsync("/api/api-keys", new { name = "crm", role = "Operator" }));
        var key = created.GetProperty("apiKey").GetString()!;
        var contact = await CreateContact(admin, "Ravi Kumar");

        var ext = factory.CreateClient();
        ext.DefaultRequestHeaders.Add("X-Api-Key", key);
        var sent = await Read<JsonElement>(await ext.PostAsJsonAsync("/api/messages/send",
            new { contactId = contact.GetProperty("id").GetString(), body = "Hello {Name}, order #42 is ready", provider = "deeplink" }));
        Assert.Equal("Queued", sent.GetProperty("status").GetString());
        Assert.Equal("api", sent.GetProperty("source").GetString());

        await factory.DrainQueueAsync();
        var msg = await Read<JsonElement>(await ext.GetAsync($"/api/messages/{sent.GetProperty("id").GetString()}"));
        Assert.Equal("AwaitingManualSend", msg.GetProperty("status").GetString());
        Assert.StartsWith("https://wa.me/", msg.GetProperty("deepLink").GetString());
        Assert.Contains("Ravi%20Kumar", msg.GetProperty("deepLink").GetString());

        var confirmed = await Read<JsonElement>(await ext.PostAsJsonAsync($"/api/messages/{msg.GetProperty("id").GetString()}/manual-confirm", new { sent = true }));
        Assert.Equal("Sent", confirmed.GetProperty("status").GetString());

        var second = await Read<JsonElement>(await ext.PostAsJsonAsync("/api/messages/send", new { contactId = contact.GetProperty("id").GetString(), body = "Second", provider = "deeplink" }));
        await factory.DrainQueueAsync();
        var failed = await Read<JsonElement>(await ext.PostAsJsonAsync($"/api/messages/{second.GetProperty("id").GetString()}/manual-confirm", new { sent = false, failed = true }));
        Assert.Equal("Failed", failed.GetProperty("status").GetString());
        Assert.Contains("Not on WhatsApp", failed.GetProperty("statusReason").GetString());

        // Revoked keys stop working; API keys cannot manage keys.
        Assert.Equal(HttpStatusCode.Forbidden, (await ext.GetAsync("/api/api-keys")).StatusCode);
        await admin.DeleteAsync($"/api/api-keys/{created.GetProperty("key").GetProperty("id").GetString()}");
        Assert.Equal(HttpStatusCode.Unauthorized, (await ext.GetAsync("/api/contacts")).StatusCode);
    }

    [Fact]
    public async Task Campaign_takes_typed_numbers()
    {
        var c = await factory.AdminClientAsync();
        string known = UniquePhone(), noConsent = UniquePhone(), typed = UniquePhone();
        await Read<JsonElement>(await c.PostAsJsonAsync("/api/contacts", new { name = "Known", phone = known, consentGiven = true }));
        await Read<JsonElement>(await c.PostAsJsonAsync("/api/contacts", new { name = "Refused", phone = noConsent, consentGiven = false }));
        object Campaign(params object[] extraPhones) => new { name = "Typed", body = "Hi {Name|there}", provider = "simulator", extraPhones };

        // The last one is the same number written differently.
        var made = await Read<JsonElement>(await c.PostAsJsonAsync("/api/campaigns", Campaign(new { phone = known }, new { phone = noConsent }, new { phone = typed, name = "Ravi" }, new { phone = typed[3..] })));
        var rows = (await Read<JsonElement>(await c.GetAsync($"/api/campaigns/{made.GetProperty("id").GetString()}/messages"))).GetProperty("items").EnumerateArray()
            .ToDictionary(m => m.GetProperty("recipient").GetString()!, m => (m.GetProperty("body").GetString(), m.GetProperty("status").GetString()));
        Assert.Equal(3, rows.Count);
        Assert.Equal(("Hi Known", "Pending"), rows[known]);
        Assert.Equal("Skipped", rows[noConsent].Item2);
        Assert.Equal(("Hi Ravi", "Pending"), rows[typed]);

        var picture = await Read<JsonElement>(await c.PostAsJsonAsync("/api/campaigns", new { name = "Picture", mediaUrl = "/media/a.png", provider = "simulator", extraPhones = new[] { new { phone = typed } } }));
        Assert.Equal(1, picture.GetProperty("stats").GetProperty("pending").GetInt32());

        var wrong = await c.PostAsJsonAsync("/api/campaigns", Campaign(new { phone = "12345" }));
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Contains("12345 is not a valid phone number", await wrong.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Earlier_messages_can_be_forwarded_to_a_group()
    {
        var c = await factory.AdminClientAsync();
        var tag = Guid.NewGuid().ToString("N");
        async Task<JsonElement> Forwardable(string source, string search) =>
            await Read<JsonElement>(await c.GetAsync($"/api/messages/forwardable?source={source}&search={Uri.EscapeDataString(search)}"));

        // A campaign is one entry with its placeholders. A draft was not sent, so it is not listed.
        var people = new[] { new { phone = UniquePhone(), name = "Asha" }, new { phone = UniquePhone(), name = "Bala" } };
        object Campaign(string name) => new { name, body = $"Hi {{Name}} {tag}", mediaUrl = "/media/a.png", mediaType = "image/png", provider = "simulator", extraPhones = people };
        await Read<JsonElement>(await c.PostAsJsonAsync("/api/campaigns?autoApprove=true", Campaign("Sent one")));
        await Read<JsonElement>(await c.PostAsJsonAsync("/api/campaigns", Campaign("Only a draft")));
        var single = await CreateContact(c, "Single Person");
        await Read<JsonElement>(await c.PostAsJsonAsync("/api/messages/send", new { contactId = single.GetProperty("id").GetGuid(), body = $"Use {{{{Name}}}} {tag}", provider = "simulator" }));

        var sent = await Forwardable("Sent", tag);
        Assert.Equal(2, sent.GetProperty("total").GetInt32());
        // Newest first.
        var direct = sent.GetProperty("items")[0];
        Assert.Equal("Single Person", direct.GetProperty("personName").GetString());
        Assert.Equal($"Use {{{{Name}}}} {tag}", direct.GetProperty("body").GetString());
        var campaign = sent.GetProperty("items")[1];
        Assert.Equal("Sent one", campaign.GetProperty("from").GetString());
        Assert.Equal($"Hi {{Name}} {tag}", campaign.GetProperty("body").GetString());
        Assert.Equal("/media/a.png", campaign.GetProperty("mediaUrl").GetString());

        await factory.WithDbAsync(async db =>
        {
            db.InboundMessages.Add(new InboundMessage { From = UniquePhone(), FromName = "Parent", Body = $"Set {{Name}} {tag}", MediaId = "m1", MessageType = "image" });
            var channel = new WhatsAppChannel { Name = $"News {tag}" };
            db.ChannelMessages.Add(new ChannelMessage { Channel = channel, Text = "Exam dates", PostedAt = DateTime.UtcNow, ContentHash = tag });
            return await db.SaveChangesAsync();
        });
        var received = (await Forwardable("Received", tag)).GetProperty("items")[0];
        Assert.Equal("image", received.GetProperty("missingMedia").GetString());
        Assert.Equal("Exam dates", (await Forwardable("Channel", tag)).GetProperty("items")[0].GetProperty("body").GetString());

        // Forwarded to a group, the received text arrives exactly as it was written.
        var group = await Read<JsonElement>(await c.PostAsJsonAsync("/api/groups", new { name = $"Forward {tag}" }));
        var groupId = group.GetProperty("id").GetGuid();
        await Read<JsonElement>(await c.PostAsJsonAsync($"/api/groups/{groupId}/members", new { ids = new[] { single.GetProperty("id").GetGuid() } }));
        var made = await Read<JsonElement>(await c.PostAsJsonAsync("/api/campaigns", new { name = "Forward", body = received.GetProperty("body").GetString(), provider = "simulator", groupIds = new[] { groupId } }));
        var message = (await Read<JsonElement>(await c.GetAsync($"/api/campaigns/{made.GetProperty("id").GetString()}/messages"))).GetProperty("items")[0];
        Assert.Equal(($"Set {{Name}} {tag}", "Pending"), (message.GetProperty("body").GetString(), message.GetProperty("status").GetString()));
    }

    [Fact]
    public async Task Forwarding_a_message_from_an_approved_template_keeps_the_template()
    {
        var c = await factory.AdminClientAsync();
        var tag = Guid.NewGuid().ToString("N");
        var template = await Read<JsonElement>(await c.PostAsJsonAsync("/api/templates", new { name = tag, body = $"Hello {{Name}} {tag}", providerTemplateName = $"t_{tag}", providerTemplateParams = new[] { "Name" }, language = "en" }));
        await Read<JsonElement>(await c.PostAsJsonAsync("/api/messages/send", new { contactId = (await CreateContact(c, "Asha")).GetProperty("id").GetGuid(), templateId = template.GetProperty("id").GetGuid(), provider = "simulator" }));
        var item = (await Read<JsonElement>(await c.GetAsync($"/api/messages/forwardable?search={tag}"))).GetProperty("items")[0];
        Assert.Equal(template.GetProperty("id").GetGuid(), item.GetProperty("templateId").GetGuid());
        Assert.Equal($"Hello {{Name}} {tag}", item.GetProperty("body").GetString());
    }

    [Fact]
    public async Task Unknown_phone_without_consent_is_skipped()
    {
        var c = await factory.AdminClientAsync();
        var m = await Read<JsonElement>(await c.PostAsJsonAsync("/api/messages/send", new { phone = UniquePhone(), body = "Hi" }));
        Assert.Equal("Skipped", m.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Channel_import_filter_and_export()
    {
        var c = await factory.AdminClientAsync();
        var channel = await Read<JsonElement>(await c.PostAsJsonAsync("/api/channels", new { name = "Jobs " + Guid.NewGuid().ToString("N")[..6] }));
        var id = channel.GetProperty("id").GetString();
        var txt = "12/03/2025, 09:15 - Jobs: We're hiring a React dev https://example.com/j/1\n13/03/2025, 10:00 - Jobs: Webinar on Friday, register now\n";
        using (var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(txt)), "file", "export.txt" } })
        {
            var r = await Read<JsonElement>(await c.PostAsync($"/api/channels/{id}/import", form));
            Assert.Equal(2, r.GetProperty("imported").GetInt32());
        }
        using (var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(txt)), "file", "export.txt" } })
        {
            var r = await Read<JsonElement>(await c.PostAsync($"/api/channels/{id}/import", form));
            Assert.Equal(2, r.GetProperty("duplicates").GetInt32());
        }

        var jobs = await Read<JsonElement>(await c.GetAsync($"/api/channels/messages?channelId={id}&category=Jobs"));
        Assert.Equal(1, jobs.GetProperty("total").GetInt32());
        var kw = await Read<JsonElement>(await c.GetAsync($"/api/channels/messages?channelId={id}&keyword=WEBINAR&from=2025-03-13&to=2025-03-14"));
        Assert.Equal("Events", kw.GetProperty("items")[0].GetProperty("category").GetString());

        var json = await Read<JsonElement>(await c.GetAsync($"/api/channels/messages/export?format=json&channelId={id}"));
        Assert.Equal(2, json.GetArrayLength());
        Assert.Equal("https://example.com/j/1", json.EnumerateArray().First(m => m.GetProperty("category").GetString() == "Jobs").GetProperty("links")[0].GetString());

        var csv = await (await c.GetAsync($"/api/exports/channel-messages?format=csv&channelId={id}")).Content.ReadAsStringAsync();
        Assert.Contains("Webinar on Friday", csv);
    }

    [Fact]
    public async Task Meta_webhook_verifies_signature_records_inbound_and_honours_stop()
    {
        var anon = factory.CreateClient();
        Assert.Equal("123", await anon.GetStringAsync("/api/whatsapp/webhook?hub.mode=subscribe&hub.verify_token=verify-me&hub.challenge=123"));

        var admin = await factory.AdminClientAsync();
        var phone = UniquePhone();
        var contact = await CreateContact(admin, "Stop Tester", phone);
        var payload = $$$"""
            {"entry":[{"changes":[{"value":{"messages":[{"from":"{{{phone[1..]}}}","id":"wamid.{{{Guid.NewGuid():N}}}","timestamp":"1735689600","type":"text","text":{"body":"stop"}}]}}]}]}
            """;

        var unsigned = await anon.PostAsync("/api/whatsapp/webhook", new StringContent(payload, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);

        var req = new HttpRequestMessage(HttpMethod.Post, "/api/whatsapp/webhook") { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
        req.Headers.Add("X-Hub-Signature-256", WebhookService.Sign("meta-app-secret", payload));
        Assert.Equal(HttpStatusCode.OK, (await anon.SendAsync(req)).StatusCode);

        var updated = await Read<JsonElement>(await admin.GetAsync($"/api/contacts/{contact.GetProperty("id").GetString()}"));
        Assert.NotEqual(JsonValueKind.Null, updated.GetProperty("optedOutAt").ValueKind);
        var inbox = await Read<JsonElement>(await admin.GetAsync("/api/messages/incoming"));
        Assert.Contains(inbox.GetProperty("items").EnumerateArray(), m => m.GetProperty("body").GetString() == "stop");
    }

    [Fact]
    public async Task Status_changes_create_signed_webhook_deliveries()
    {
        var c = await factory.AdminClientAsync();
        var hook = await Read<JsonElement>(await c.PostAsJsonAsync("/api/webhooks", new { url = "https://example.invalid/hook", events = new[] { "message.status" } }));
        Assert.False(string.IsNullOrEmpty(hook.GetProperty("secret").GetString()));
        var contact = await CreateContact(c, "Hook Tester");
        await Read<JsonElement>(await c.PostAsJsonAsync("/api/messages/send", new { contactId = contact.GetProperty("id").GetString(), body = "Webhook test " + Guid.NewGuid() }));
        await factory.DrainQueueAsync();
        var subId = hook.GetProperty("webhook").GetProperty("id").GetGuid();
        var count = await factory.WithDbAsync(db => db.WebhookDeliveries.CountAsync(d => d.SubscriptionId == subId && d.Event == "message.status"));
        Assert.True(count >= 2, $"expected deliveries for sent and delivered/read, got {count}");
        await c.DeleteAsync($"/api/webhooks/{subId}");
    }

    [Fact]
    public async Task Scheduled_export_writes_file()
    {
        var c = await factory.AdminClientAsync();
        var s = await Read<JsonElement>(await c.PostAsJsonAsync("/api/exports/schedules", new { name = "nightly", dataset = "contacts", format = "json", intervalHours = 24 }));
        var run = await Read<JsonElement>(await c.PostAsync($"/api/exports/schedules/{s.GetProperty("id").GetString()}/run", null));
        var file = run.GetProperty("lastFile").GetString()!;
        var files = await Read<JsonElement>(await c.GetAsync("/api/exports/files"));
        Assert.Contains(files.EnumerateArray(), f => f.GetProperty("name").GetString() == file);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync($"/api/exports/files/{file}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/exports/files/..%2F..%2Fetc%2Fpasswd")).StatusCode);
    }

    [Fact]
    public async Task Dashboard_returns_totals()
    {
        var c = await factory.AdminClientAsync();
        var d = await Read<JsonElement>(await c.GetAsync("/api/dashboard"));
        Assert.True(d.GetProperty("messagesByStatus").TryGetProperty(nameof(MessageStatus.Delivered), out _));
        Assert.Equal(14, d.GetProperty("daily").GetArrayLength());
    }
}
