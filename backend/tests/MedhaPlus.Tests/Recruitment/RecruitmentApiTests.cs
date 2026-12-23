using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Recruitment;
using MedhaPlus.Tests.Integration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MedhaPlus.Tests.Recruitment;

/// <summary>Each test gets its own database, because batches, limits and totals are shared by the whole installation.</summary>
public partial class RecruitmentApiTests : IAsyncLifetime
{
    private sealed class Factory(int smtpPort) : ApiFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Email:Host", "127.0.0.1");
            builder.UseSetting("Email:Port", smtpPort.ToString());
            builder.UseSetting("Email:FromAddress", "tutors@test.local");
            builder.UseSetting("Email:AllowUnencrypted", "true");
            builder.UseSetting("Email:EventsToken", "events-secret");
        }
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly FakeSmtpServer _smtp = new();
    private readonly Factory _factory;
    private HttpClient _c = null!;
    private int _next = 10000;

    public RecruitmentApiTests() => _factory = new Factory(_smtp.Port);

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

    [GeneratedRegex(@"/api/recruitment/unsubscribe\?t=[0-9a-f.]+")]
    private static partial Regex UnsubscribeRegex();

    private static async Task<JsonElement> Ok(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text, Json);
    }

    private async Task<JsonElement> Post(string path, object? body = null) => await Ok(await _c.PostAsJsonAsync("/api/recruitment/" + path, body ?? new { }));
    private async Task<JsonElement> Get(string path) => await Ok(await _c.GetAsync("/api/recruitment/" + path));

    private async Task<Guid> Add(string name, string? email = null, bool phone = true, bool consent = true, string? city = "Chennai") =>
        (await Post("contacts", new { name, email, mobile = phone ? "98400" + _next++ : null, city, consentGiven = consent })).GetProperty("id").GetGuid();

    private Task<RecruitmentContact> Contact(Guid id) => _factory.WithDbAsync(db => db.RecruitmentContacts.AsNoTracking().SingleAsync(c => c.Id == id));

    private Task<JsonElement> Send(IEnumerable<Guid> ids, bool email = false, bool whatsApp = false) => Post("send", Message(ids, email, whatsApp));

    private static object Message(IEnumerable<Guid> ids, bool email, bool whatsApp) => new
    {
        contactIds = ids, email, whatsApp, emailSubject = "Hi {FirstName}", emailBody = "Dear {Name} of {City|India}, see https://medhaplus.in/apply-tutor.", whatsAppBody = "Hi {FirstName} & welcome from {City|India}"
    };

    private async Task DrainEmail()
    {
        var d = _factory.Services.GetRequiredService<RecruitmentEmailDispatcher>();
        for (var i = 0; i < 100 && await d.RunOnceAsync(CancellationToken.None); i++) { }
    }

    private static List<Guid> Ids(JsonElement messages) => messages.EnumerateArray().Select(m => m.GetProperty("id").GetGuid()).ToList();

    private Task PassBatchDelay() => _factory.WithDbAsync(db => db.RecruitmentRuns.ExecuteUpdateAsync(s => s.SetProperty(r => r.LastOpenedAt, r => r.LastOpenedAt!.Value.AddMinutes(-6))));

    [Fact]
    public async Task Emails_are_personalised_and_every_outcome_is_tracked()
    {
        var asha = await Add("Asha Raman", "asha@example.com");
        var gone = await Add("Gone", "nobody@example.com");
        var policy = await Add("Policy", "policy@example.com");
        var busy = await Add("Busy", "busy@example.com");
        await Send([asha, gone, policy, busy], email: true);
        await DrainEmail();

        var mail = Assert.Single(_smtp.Received);
        Assert.Equal("asha@example.com", mail.To);
        Assert.Contains("Subject: Hi Asha", mail.Data);
        Assert.Contains("Dear Asha Raman of Chennai", mail.Data);
        Assert.Contains("List-Unsubscribe-Post: List-Unsubscribe=One-Click", mail.Data);

        var a = await Contact(asha);
        Assert.Equal((EmailContactStatus.Sent, RecruitmentStatus.Contacted), (a.EmailStatus, a.Status));
        Assert.NotNull(a.LastEmailSentAt);
        Assert.Null(a.LastWhatsAppSentAt);
        Assert.Equal(WhatsAppContactStatus.Pending, a.WhatsAppStatus);
        Assert.Equal(EmailContactStatus.Invalid, (await Contact(gone)).EmailStatus);
        Assert.Equal(EmailContactStatus.Failed, (await Contact(policy)).EmailStatus);
        Assert.Equal(EmailContactStatus.Failed, (await Contact(busy)).EmailStatus);
        var busyMessage = await _factory.WithDbAsync(db => db.RecruitmentMessages.SingleAsync(m => m.ContactId == busy));
        Assert.Equal(3, busyMessage.Attempts);
        Assert.Contains("Try later", busyMessage.Error);

        var s = await Get("summary");
        Assert.Equal(1, s.GetProperty("emailsSent").GetInt32());
        Assert.Equal(3, s.GetProperty("emailsFailed").GetInt32());
        Assert.Equal(1, s.GetProperty("invalidEmails").GetInt32());

        Assert.Equal(3, (await Get("messages?failedOnly=true")).GetProperty("total").GetInt32());

        // Only the two that can work are retried; the unknown address is not.
        Assert.Equal(2, (await Post("messages/retry", new { })).GetProperty("requeued").GetInt32());

        // Correcting the address makes the contact usable again.
        await Ok(await _c.PutAsJsonAsync($"/api/recruitment/contacts/{gone}", new { name = "Gone", email = "found@example.com", consentGiven = true }));
        Assert.Equal(EmailContactStatus.Pending, (await Contact(gone)).EmailStatus);
    }

    [Fact]
    public async Task Preview_explains_who_is_left_out_and_duplicates_survive_deleting_the_contact()
    {
        var ok = await Add("Ok", "ok@example.com");
        var noConsent = await Add("NoConsent", "nc@example.com", consent: false);
        var typo = await Add("Typo", "typo@gmial.com");
        var optedOut = await Add("Out", "out@example.com");
        var inactive = await Add("Inactive", "in@example.com");
        var noEmail = await Add("NoEmail");
        await Post("contacts/bulk", new { ids = new[] { optedOut }, action = "OptOut" });
        await Post("contacts/bulk", new { ids = new[] { inactive }, action = "Deactivate" });
        Guid[] all = [ok, noConsent, typo, optedOut, inactive, noEmail];

        var plan = (await Post("send/preview", Message(all, true, false))).GetProperty("email");
        Assert.Equal(1, plan.GetProperty("ready").GetInt32());
        var reasons = plan.GetProperty("skipped").EnumerateArray().ToDictionary(x => x.GetProperty("name").GetString()!, x => x.GetProperty("reason").GetString());
        Assert.Equal("No consent recorded", reasons["NoConsent"]);
        Assert.Equal("Invalid email address", reasons["Typo"]);
        Assert.Equal("Opted out", reasons["Out"]);
        Assert.Equal("Deactivated", reasons["Inactive"]);
        Assert.Equal("No email address", reasons["NoEmail"]);

        await Send(all, email: true);
        await DrainEmail();
        await Post("contacts/bulk", new { ids = new[] { ok, optedOut }, action = "Delete" });
        var again = await Add("Ok again", "OK@example.com");
        var outAgain = await Add("Out again", "out@example.com");
        plan = (await Post("send/preview", Message([again, outAgain], true, false))).GetProperty("email");
        Assert.Equal(["Already sent in the last 7 days", "Opted out"], plan.GetProperty("skipped").EnumerateArray().Select(x => x.GetProperty("reason").GetString()));
        Assert.Equal(1, (await Get("messages")).GetProperty("total").GetInt32());

        var none = await _c.PostAsJsonAsync("/api/recruitment/send", Message([again], true, false));
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
    }

    [Fact]
    public async Task WhatsApp_batches_wait_and_opening_a_link_never_counts_as_sent()
    {
        var ids = new List<Guid>();
        for (var i = 0; i < 12; i++) ids.Add(await Add($"Tutor {i:00}"));
        await Send(ids, whatsApp: true);

        var q = await Get("whatsapp-queue");
        Assert.Equal((1, 2, 10), (q.GetProperty("currentBatch").GetInt32(), q.GetProperty("batchCount").GetInt32(), q.GetProperty("current").GetArrayLength()));
        var batch1 = Ids(q.GetProperty("current"));
        var batch2 = await _factory.WithDbAsync(db => db.RecruitmentMessages.Where(m => m.BatchNumber == 2).Select(m => m.Id).ToListAsync());

        // Nothing can be confirmed before it is opened, and batch 2 cannot be opened early.
        Assert.Equal(HttpStatusCode.Conflict, (await _c.PostAsJsonAsync($"/api/recruitment/messages/{batch1[0]}/result", new { result = "Sent" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _c.PostAsync($"/api/recruitment/messages/{batch2[0]}/open-link", null)).StatusCode);
        // Only one WhatsApp send at a time.
        var extra = await Add("Extra");
        Assert.Equal(HttpStatusCode.Conflict, (await _c.PostAsJsonAsync("/api/recruitment/send", Message([extra], false, true))).StatusCode);

        var url = (await Post($"messages/{batch1[0]}/open-link")).GetProperty("url").GetString()!;
        Assert.Matches(@"^https://wa\.me/91\d{10}\?text=Hi%20Tutor%20%26%20welcome%20from%20Chennai$", url);
        var c = await Contact(ids[0]);
        Assert.Equal(WhatsAppContactStatus.LinkOpened, c.WhatsAppStatus);
        Assert.Null(c.LastWhatsAppSentAt);
        Assert.Equal(0, (await Get("summary")).GetProperty("whatsAppConfirmed").GetInt32());

        foreach (var id in batch1.Skip(1)) await Post($"messages/{id}/open-link");
        await Post($"messages/{batch1[0]}/result", new { result = "Sent" });
        await Post($"messages/{batch1[1]}/result", new { result = "Invalid" });
        await Post($"messages/{batch1[2]}/result", new { result = "Failed", error = "Phone offline" });
        c = await Contact(ids[0]);
        Assert.Equal((WhatsAppContactStatus.Sent, RecruitmentStatus.Contacted), (c.WhatsAppStatus, c.Status));
        Assert.NotNull(c.LastWhatsAppSentAt);
        Assert.Equal(WhatsAppContactStatus.Invalid, (await Contact(ids[1])).WhatsAppStatus);

        q = await Get("whatsapp-queue");
        Assert.Equal(2, q.GetProperty("currentBatch").GetInt32());
        Assert.InRange(q.GetProperty("availableAt").GetDateTime(), DateTime.UtcNow.AddMinutes(4), DateTime.UtcNow.AddMinutes(5.1));
        var early = await _c.PostAsync($"/api/recruitment/messages/{batch2[0]}/open-link", null);
        Assert.Contains("opens in 5 minutes", await early.Content.ReadAsStringAsync());
        await PassBatchDelay();
        await Post($"messages/{batch2[0]}/open-link");

        // A failed message is retried in a new batch at the end.
        Assert.Equal(1, (await Post("messages/retry", new { channel = "WhatsApp" })).GetProperty("requeued").GetInt32());
        Assert.Equal(3, (await Get("whatsapp-queue")).GetProperty("batchCount").GetInt32());
        // A wrong confirmation can be corrected, and the last-sent time goes with it.
        await Post($"messages/{batch1[0]}/result", new { result = "Failed" });
        Assert.Null((await Contact(ids[0])).LastWhatsAppSentAt);

        await Post($"send/{q.GetProperty("runId").GetGuid()}/cancel");
        // The delay also applies to a new send started straight after.
        await Send([extra], whatsApp: true);
        Assert.NotEqual(JsonValueKind.Null, (await Get("whatsapp-queue")).GetProperty("availableAt").ValueKind);

        var actions = (await Get("audit?pageSize=200")).GetProperty("items").EnumerateArray().Select(x => x.GetProperty("action").GetString()).ToHashSet();
        Assert.Superset(new HashSet<string?> { "SendStarted", "WhatsAppLinkOpened", "WhatsAppConfirmedSent", "WhatsAppFailed", "WhatsAppInvalidNumber", "RetryQueued", "SendCancelled" }, actions);
    }

    [Fact]
    public async Task Changes_after_queueing_stop_the_message()
    {
        var a = await Add("Asha", "asha@example.com");
        var b = await Add("Bala", "bala@example.com");
        await Send([a, b], email: true, whatsApp: true);
        var queue = await Get("whatsapp-queue");
        await Post("contacts/bulk", new { ids = new[] { a }, action = "OptOut" });
        await Ok(await _c.PutAsJsonAsync($"/api/recruitment/contacts/{b}", new { name = "Bala", email = "new@example.com", mobile = "9876543210", consentGiven = true }));
        await DrainEmail();
        Assert.Empty(_smtp.Received);
        foreach (var id in Ids(queue.GetProperty("current")))
            Assert.Equal(HttpStatusCode.Conflict, (await _c.PostAsync($"/api/recruitment/messages/{id}/open-link", null)).StatusCode);
        Assert.Equal(4, await _factory.WithDbAsync(db => db.RecruitmentMessages.CountAsync(m => m.Status == RecruitmentMessageStatus.Cancelled)));
    }

    [Fact]
    public async Task Daily_limit_leaves_out_the_rest()
    {
        await _factory.WithDbAsync(async db =>
        {
            var links = _factory.Services.GetRequiredService<RecruitmentLinks>();
            for (var i = 0; i < 105; i++)
                db.RecruitmentContacts.Add(new RecruitmentContact { Name = $"T{i:000}", Mobile = $"98411{i:00000}", PhoneHash = links.PhoneHash($"+9198411{i:00000}"), WhatsAppStatus = WhatsAppContactStatus.Pending, ConsentGiven = true });
            return await db.SaveChangesAsync();
        });
        var ids = (await Get("contacts/ids")).EnumerateArray().Select(x => x.GetGuid()).ToList();
        Assert.Equal(100, (await Send(ids, whatsApp: true)).GetProperty("whatsApp").GetInt32());
        var plan = await Post("send/preview", Message(ids, false, true));
        Assert.Equal(0, plan.GetProperty("whatsApp").GetProperty("ready").GetInt32());

        foreach (var bad in new object[] { new { batchSize = 11, batchDelayMinutes = 5, dailyMessageLimit = 100, duplicateWindowDays = 7 }, new { batchSize = 10, batchDelayMinutes = 5, dailyMessageLimit = 501, duplicateWindowDays = 7 } })
            Assert.Equal(HttpStatusCode.BadRequest, (await _c.PutAsJsonAsync("/api/recruitment/settings", bad)).StatusCode);
        await Ok(await _c.PutAsJsonAsync("/api/recruitment/settings", new { batchSize = 5, batchDelayMinutes = 10, dailyMessageLimit = 200, duplicateWindowDays = 30 }));
        Assert.Equal(5, (await Get("settings")).GetProperty("batchSize").GetInt32());
        Assert.Equal(5, (await Post("send/preview", Message(ids, false, true))).GetProperty("whatsApp").GetProperty("ready").GetInt32());
    }

    [Fact]
    public async Task Unsubscribe_link_and_bounce_reports_update_the_contact()
    {
        var a = await Add("Asha", "asha@example.com");
        var b = await Add("Bala", "bala@example.com");
        await Send([a, b], email: true);
        await DrainEmail();
        var data = _smtp.Received.Single(m => m.To == "asha@example.com").Data.Replace("=\r\n", "").Replace("=\n", "").Replace("=3D", "=");
        var link = UnsubscribeRegex().Match(data).Value;
        var anon = _factory.CreateClient();
        // Opening the link changes nothing, because mail scanners open links too.
        Assert.Contains("<button>Unsubscribe</button>", await anon.GetStringAsync(link));
        Assert.Null((await Contact(a)).OptedOutAt);
        Assert.Equal(HttpStatusCode.OK, (await anon.PostAsync(link, new FormUrlEncodedContent([new("List-Unsubscribe", "One-Click")]))).StatusCode);
        Assert.NotNull((await Contact(a)).OptedOutAt);
        Assert.Equal(HttpStatusCode.BadRequest, (await anon.PostAsync(link[..^2] + "zz", new FormUrlEncodedContent([]))).StatusCode);

        object bounce = new { @event = "hard_bounce", email = "bala@example.com", reason = "Mailbox does not exist" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsJsonAsync("/api/recruitment/email-events?token=wrong", bounce)).StatusCode);
        Assert.Equal(1, (await Ok(await anon.PostAsJsonAsync("/api/recruitment/email-events?token=events-secret", bounce))).GetProperty("applied").GetInt32());
        var bala = await Contact(b);
        Assert.Equal(EmailContactStatus.Invalid, bala.EmailStatus);
        Assert.Contains("Mailbox does not exist", bala.EmailIssue);
        Assert.Equal(RecruitmentMessageStatus.Bounced, await _factory.WithDbAsync(db => db.RecruitmentMessages.Where(m => m.ContactId == b).Select(m => m.Status).SingleAsync()));
    }

    [Fact]
    public async Task Import_keeps_bad_rows_for_correction_and_data_is_encrypted()
    {
        const string csv = "Name,Email,Country Code,Mobile,City,Consent\nAsha,asha@example.com,+91,98400 00001,Chennai,yes\nBala,bala@gmial.com,,12345,Kochi,yes\nNobody,,,,X,yes\n";
        async Task<JsonElement> Import() => await Ok(await _c.PostAsync("/api/recruitment/contacts/import",
            new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "tutors.csv" }, { new StringContent("false"), "consentGiven" } }));
        var r = await Import();
        Assert.Equal((2, 0, 1), (r.GetProperty("created").GetInt32(), r.GetProperty("updated").GetInt32(), r.GetProperty("skipped").GetInt32()));
        r = await Import();
        Assert.Equal((0, 2), (r.GetProperty("created").GetInt32(), r.GetProperty("updated").GetInt32()));

        var bad = Assert.Single((await Get("contacts?invalidOnly=true")).GetProperty("items").EnumerateArray());
        Assert.Equal("bala@gmail.com", bad.GetProperty("emailSuggestion").GetString());
        Assert.Contains("5 digits", bad.GetProperty("phoneIssue").GetString());
        Assert.Equal(1, (await Get("contacts?search=" + Uri.EscapeDataString("+91 9840000001"))).GetProperty("total").GetInt32());
        Assert.StartsWith("v1:", await _factory.RawSqlScalarAsync("SELECT \"Email\" FROM \"RecruitmentContacts\" WHERE \"Name\" = 'Asha'"));
        Assert.StartsWith("v1:", await _factory.RawSqlScalarAsync("SELECT \"Mobile\" FROM \"RecruitmentContacts\" WHERE \"Name\" = 'Asha'"));

        var dup = await _c.PostAsJsonAsync("/api/recruitment/contacts", new { name = "Copy", mobile = "09840000001" });
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
    }

    [Fact]
    public async Task Only_admins_can_change_or_send_and_email_templates_stay_out_of_whatsapp()
    {
        await Ok(await _c.PostAsJsonAsync("/api/users", new { email = "op@test.local", displayName = "Op", password = "Operator@1", role = "Operator" }));
        var op = _factory.CreateClient();
        var login = await Ok(await op.PostAsJsonAsync("/api/auth/login", new { email = "op@test.local", password = "Operator@1" }));
        op.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.GetProperty("token").GetString());
        Assert.Equal(HttpStatusCode.OK, (await op.GetAsync("/api/recruitment/contacts")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync("/api/recruitment/contacts", new { name = "X", mobile = "9840000009" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync("/api/recruitment/contacts")).StatusCode);

        var templates = await Ok(await _c.GetAsync("/api/templates?channel=Email"));
        var email = Assert.Single(templates.EnumerateArray());
        Assert.Equal("Tutor recruitment email", email.GetProperty("name").GetString());
        var send = await _c.PostAsJsonAsync("/api/messages/send", new { phone = "+919840000001", templateId = email.GetProperty("id").GetGuid() });
        Assert.Equal(HttpStatusCode.NotFound, send.StatusCode);
    }
}
