using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using MedhaPlus.Core.Contacts;
using MedhaPlus.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MedhaPlus.Tests.Integration;

[Collection("api")]
public class ContactReviewTests(ApiFactory factory)
{
    private static string NewPhone() => "+9197" + Random.Shared.NextInt64(10_000_000, 99_999_999);
    private static string NewEmail() => $"p{Guid.NewGuid():N}@example.com";

    private static async Task<JsonElement> Read(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement;
    }

    private static Task<JsonElement> Upload(HttpClient c, string csv, bool updateGroups = false) => Upload(c, Encoding.UTF8.GetBytes(csv), "people.csv", updateGroups);

    private static async Task<JsonElement> Upload(HttpClient c, byte[] file, string name, bool updateGroups = false)
    {
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(file), "file", name }, { new StringContent("false"), "consentGiven" }, { new StringContent(updateGroups.ToString()), "updateGroups" },
        };
        return await Read(await c.PostAsync("/api/contacts/import", form));
    }

    private static async Task<JsonElement> Find(HttpClient c, string phone) =>
        (await Read(await c.GetAsync($"/api/contacts?search={Uri.EscapeDataString(phone)}"))).GetProperty("items").EnumerateArray().Single();

    [Fact]
    public async Task Excel_upload_fills_the_fields_and_starts_in_review()
    {
        var c = await factory.AdminClientAsync();
        var phone = NewPhone();
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet();
        string[] headers = ["Name", "Mobile", "Email", "Address", "City", "DOB", "Gender", "Father Name", "Pincode", "Course(Highest_Education)", "Specialization(Highest_Education)", "Work_Experience", "Course(2nd_Highest_Education)"];
        for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];
        ws.Cell(2, 1).Value = "Test Person";
        ws.Cell(2, 2).Value = long.Parse(phone[3..]);
        ws.Cell(2, 3).Value = NewEmail();
        ws.Cell(2, 4).Value = "1 Test Street";
        ws.Cell(2, 5).Value = "BIHAR(gaya)";
        ws.Cell(2, 6).Value = new DateTime(1990, 5, 1);
        ws.Cell(2, 7).Value = "Female";
        ws.Cell(2, 8).Value = "Test Father";
        ws.Cell(2, 9).Value = 823001;
        ws.Cell(2, 10).Value = "B.Com";
        ws.Cell(2, 11).Value = "Other B.Com";
        ws.Cell(2, 12).Value = 1.5;
        ws.Cell(2, 13).Value = "12th";
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        Assert.Equal(1, (await Upload(c, ms.ToArray(), "people.xlsx")).GetProperty("created").GetInt32());

        var p = await Find(c, phone);
        string? Text(string k) => p.GetProperty(k).GetString();
        Assert.Equal(("Gaya", "Bihar", "823001", "1 Test Street"), (Text("city"), Text("state"), Text("pincode"), Text("address")));
        Assert.Equal(("B.Com", "Commerce", "1990-05-01", "Female", "Test Father"), (Text("degreeClass"), Text("subject"), Text("dateOfBirth"), Text("gender"), Text("fatherName")));
        Assert.Equal("InReview", Text("status"));
        Assert.Equal(JsonValueKind.Null, p.GetProperty("verifiedAt").ValueKind);
        Assert.False(p.GetProperty("consentGiven").GetBoolean());
        Assert.Equal("1.5", p.GetProperty("attributes").GetProperty("WorkExperience").GetString());
        Assert.Equal("12th", p.GetProperty("attributes").GetProperty("Course2ndHighestEducation").GetString());

        var raw = await factory.RawSqlScalarAsync($"SELECT concat(\"Address\", \"FatherName\", \"DateOfBirth\") FROM \"Contacts\" WHERE \"Id\" = '{Text("id")}'");
        Assert.DoesNotContain("Test", raw);
        Assert.DoesNotContain("1990", raw);
    }

    [Fact]
    public async Task Duplicates_are_not_added_and_changes_go_back_to_review()
    {
        var c = await factory.AdminClientAsync();
        var (phone, email) = (NewPhone(), NewEmail());
        var csv = $"Name,Phone,Email,City\nFirst Person,{phone},{email},Chennai\nSame Phone,{phone},,Chennai\nSame Email,{NewPhone()},{email.ToUpperInvariant()},Chennai\n";
        var first = await Upload(c, csv);
        Assert.Equal((1, 2), (first.GetProperty("created").GetInt32(), first.GetProperty("skipped").GetInt32()));

        var id = (await Find(c, phone)).GetProperty("id").GetGuid();
        var verified = await Read(await c.PostAsJsonAsync("/api/contacts/verify", new { ids = new[] { id } }));
        Assert.Equal(1, verified.GetProperty("verified").GetInt32());
        var p = await Find(c, phone);
        Assert.Equal("Verified", p.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, p.GetProperty("verifiedAt").ValueKind);
        Assert.Equal(ApiFactory.AdminEmail, p.GetProperty("verifiedBy").GetString());

        // The same file again changes nothing, so the verification stays.
        Assert.Equal(1, (await Upload(c, csv)).GetProperty("unchanged").GetInt32());
        Assert.Equal("Verified", (await Find(c, phone)).GetProperty("status").GetString());

        Assert.Equal(1, (await Upload(c, $"Name,Phone,City\nFirst Person,{phone},Madurai\n")).GetProperty("updated").GetInt32());
        p = await Find(c, phone);
        Assert.Equal("InReview", p.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, p.GetProperty("verifiedAt").ValueKind);

        var manual = await c.PostAsJsonAsync("/api/contacts", new { name = "Manual", phone = NewPhone(), email });
        Assert.Equal(HttpStatusCode.Conflict, manual.StatusCode);
    }

    [Fact]
    public async Task Invalid_email_is_flagged_and_blocks_verification()
    {
        var c = await factory.AdminClientAsync();
        var (phone, multi) = (NewPhone(), NewPhone());
        var r = await Upload(c, $"Name,Phone,Email\nTypo Person,{phone},typo{Guid.NewGuid():N}@gmial.com\nTwo Numbers,044-28112345 {multi[3..]},\n");
        Assert.Equal(2, r.GetProperty("created").GetInt32());
        Assert.Equal(2, r.GetProperty("warnings").GetArrayLength());
        Assert.Equal(multi, (await Find(c, multi)).GetProperty("phone").GetString());

        var p = await Find(c, phone);
        Assert.EndsWith("@gmail.com", p.GetProperty("emailSuggestion").GetString());
        var v = await Read(await c.PostAsJsonAsync("/api/contacts/verify", new { ids = new[] { p.GetProperty("id").GetGuid() } }));
        Assert.Equal(0, v.GetProperty("verified").GetInt32());
        Assert.Contains("Email", v.GetProperty("failed")[0].GetProperty("reason").GetString());
        Assert.Equal("InReview", (await Find(c, phone)).GetProperty("status").GetString());
        var issues = await Read(await c.GetAsync("/api/contacts?issues=true&pageSize=500"));
        Assert.Contains(issues.GetProperty("items").EnumerateArray(), x => x.GetProperty("phone").GetString() == phone);
    }

    [Fact]
    public async Task Only_admins_can_verify()
    {
        var admin = await factory.AdminClientAsync();
        var phone = NewPhone();
        await Upload(admin, $"Name,Phone\nSomeone,{phone}\n");
        var ids = new[] { (await Find(admin, phone)).GetProperty("id").GetGuid() };
        var email = $"op{Guid.NewGuid():N}@test.local";
        await Read(await admin.PostAsJsonAsync("/api/users", new { email, displayName = "O", password = "Operator@123", role = "Operator" }));
        var op = factory.CreateClient();
        var login = await Read(await op.PostAsJsonAsync("/api/auth/login", new { email, password = "Operator@123" }));
        op.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.GetProperty("token").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync("/api/contacts/verify", new { ids })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync("/api/contacts/return-to-review", new { ids })).StatusCode);
    }

    [Fact]
    public async Task Exported_contacts_can_be_uploaded_again_without_becoming_verified()
    {
        var c = await factory.AdminClientAsync();
        var phone = NewPhone();
        var header = "Id,Name,Phone,Email,City,Status,VerifiedAt,Tags,ConsentGiven,ConsentAt,OptedOutAt,Attributes";
        await Upload(c, $"{header}\n{Guid.NewGuid()},Exported,{phone},,Kochi,Verified,2026-01-01 00:00:00Z,lead; vip,True,2026-02-03 04:05:06Z,,Company=A; B Traders; Level=Senior\n");
        var p = await Find(c, phone);
        Assert.Equal("InReview", p.GetProperty("status").GetString());
        Assert.True(p.GetProperty("consentGiven").GetBoolean());
        Assert.StartsWith("2026-02-03T04:05:06", p.GetProperty("consentAt").GetString());
        var attributes = p.GetProperty("attributes");
        Assert.Equal(["Company", "Level"], attributes.EnumerateObject().Select(a => a.Name).Order());
        Assert.Equal("A; B Traders", attributes.GetProperty("Company").GetString());

        var optedOut = NewPhone();
        await Upload(c, $"{header}\n,Opted Out,{optedOut},,Kochi,,,,True,,2026-02-03 04:05:06Z,\n");
        p = await Find(c, optedOut);
        Assert.False(p.GetProperty("consentGiven").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, p.GetProperty("optedOutAt").ValueKind);
    }

    [Fact]
    public async Task Automatic_groups_follow_the_contacts_and_leave_other_groups_alone()
    {
        var c = await factory.AdminClientAsync();
        var city = "Town" + Guid.NewGuid().ToString("N")[..8];
        // A group with the same name already exists.
        await Read(await c.PostAsJsonAsync("/api/groups", new { name = $"{city} · Class 10" }));
        var phones = Enumerable.Range(0, 5).Select(_ => NewPhone()).ToList();
        var csv = "Name,Phone,City,Class\n" + string.Concat(phones.Select((p, i) => $"Pupil {i},{p},{city},10th\n"));
        var result = await Upload(c, csv, updateGroups: true);
        Assert.Contains(result.GetProperty("groups").GetProperty("groups").EnumerateArray(), g => g.GetProperty("name").GetString()!.StartsWith(city));

        async Task<List<JsonElement>> Groups() => (await Read(await c.GetAsync("/api/groups"))).EnumerateArray().Where(g => g.GetProperty("name").GetString()!.StartsWith(city)).ToList();
        var groups = await Groups();
        Assert.Equal(2, groups.Count);
        var auto = groups.Single(g => g.GetProperty("isAutomatic").GetBoolean());
        Assert.Equal(5, auto.GetProperty("memberCount").GetInt32());

        // Running again changes nothing; with one pupil fewer, the group is no longer large enough.
        await Read(await c.PostAsync("/api/groups/automatic", null));
        Assert.Equal(auto.GetProperty("id").GetString(), (await Groups()).Single(g => g.GetProperty("isAutomatic").GetBoolean()).GetProperty("id").GetString());
        await c.DeleteAsync($"/api/contacts/{(await Find(c, phones[0])).GetProperty("id").GetString()}");
        await Read(await c.PostAsync("/api/groups/automatic", null));
        Assert.False((await Groups()).Single().GetProperty("isAutomatic").GetBoolean());
    }

    [Fact]
    public async Task Contacts_saved_before_the_checks_are_checked_at_start_up()
    {
        await factory.AdminClientAsync();
        var email = NewEmail();
        var (a, b) = (new Contact { Name = "Old A", Phone = NewPhone(), Email = email }, new Contact { Name = "Old B", Phone = NewPhone(), Email = email });
        (a.PhoneHash, b.PhoneHash) = (Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        await factory.WithDbAsync(async db => { db.Contacts.AddRange(a, b); return await db.SaveChangesAsync(); });
        using (var scope = factory.Services.CreateScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<ContactVerificationService>().CheckExistingAsync() >= 2);
        var saved = await factory.WithDbAsync(db => db.Contacts.Where(x => x.Id == a.Id || x.Id == b.Id).ToListAsync());
        Assert.All(saved, x => Assert.NotNull(x.CheckedAt));
        Assert.Single(saved, x => x.EmailHash != null);
    }
}
