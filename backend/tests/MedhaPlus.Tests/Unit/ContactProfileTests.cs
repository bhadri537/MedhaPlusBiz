using MedhaPlus.Core.Contacts;

namespace MedhaPlus.Tests.Unit;

public class ContactProfileTests
{
    [Theory]
    [InlineData("BIHAR", null, null, "Bihar")]
    [InlineData("BIHAR(gaya)", null, "Gaya", "Bihar")]
    [InlineData("GUJARAT(Gujarat)", null, null, "Gujarat")]
    [InlineData("CHHATTISGARH(HIRMI,RAIPUR)", null, "Raipur", "Chhattisgarh")]
    [InlineData("CHHATTISGARH(KORBA (CG))", null, "Korba", "Chhattisgarh")]
    [InlineData("BIHAR(Jharkhand Dhanbad)", null, "Dhanbad", "Jharkhand")]
    [InlineData("Bangalore South", "KARNATAKA", "Bengaluru", "Karnataka")]
    [InlineData("NTR", "Andhra Pradesh", "NTR", "Andhra Pradesh")]
    [InlineData("Vijayawada", null, "Vijayawada", "Andhra Pradesh")]
    [InlineData("Delhi", null, "Delhi", "Delhi")]
    [InlineData(" others ", null, null, null)]
    public void Cleans_places(string city, string? state, string? expectedCity, string? expectedState) =>
        Assert.Equal((expectedCity, expectedState), ContactProfile.CleanPlace(city, state));

    [Theory]
    [InlineData("12th", "Class 12", null)]
    [InlineData("Class X", "Class 10", null)]
    [InlineData("grade 7", "Class 7", null)]
    [InlineData("VIII", "Class 8", null)]
    [InlineData("+2", "Class 12", null)]
    [InlineData("B.Com", null, "B.Com")]
    [InlineData("Others", null, null)]
    public void Separates_school_classes_from_degrees(string raw, string? school, string? degree) =>
        Assert.Equal((school, degree), ContactProfile.CleanClass(raw));

    [Theory]
    [InlineData("Commerce Honors", "B.Com", "Commerce")]
    [InlineData("Environmental Science", "M.Sc", "Science")]
    [InlineData("ENT", "MD/MS", "Medical")]
    [InlineData("Arts Humanities", null, "Arts")]
    [InlineData("Electronics/Telecommunication", "BE/B.Tech", "Engineering")]
    [InlineData(null, "MBA/PGDM", "Management")]
    [InlineData(null, "Diploma", null)]
    [InlineData("Astrology", null, "Astrology")]
    public void Finds_the_broad_subject(string? subject, string? degree, string? expected) =>
        Assert.Equal(expected, ContactProfile.SubjectArea(subject, degree));

    [Fact]
    public void Replaces_vague_subjects_with_the_subject_of_the_degree()
    {
        Assert.Equal("Commerce", ContactProfile.CleanSubject("Other B.Com", "B.Com"));
        Assert.Null(ContactProfile.CleanSubject("Others", "Diploma"));
    }

    [Theory]
    [InlineData("22-Jul-1978", "1978-07-22")]
    [InlineData("05/03/2010", "2010-03-05")]
    [InlineData("soon", null)]
    public void Reads_dates_day_first(string raw, string? expected) => Assert.Equal(expected, ContactProfile.CleanDate(raw));

    [Fact]
    public void Landlines_are_not_accepted_as_mobile_numbers()
    {
        Assert.Null(ContactVerificationService.PhoneIssue("+919840000001"));
        Assert.NotNull(ContactVerificationService.PhoneIssue("+914428112345"));
    }
}

public class AutoGroupPlanTests
{
    private static IEnumerable<GroupFacets> People(int n, string? city, string? state, string? degree = null, string? school = null, bool mail = true, bool phone = true) =>
        Enumerable.Range(0, n).Select(_ => new GroupFacets(Guid.NewGuid(), city, state, school, degree, mail, phone));

    [Fact]
    public void Groups_by_city_school_class_and_degree()
    {
        var people = People(6, "Guntur", "Andhra Pradesh", "B.A.")
            .Concat(People(3, "Nellore", "Andhra Pradesh", "BA"))
            .Concat(People(2, "Kurnool", "Andhra Pradesh", "MBBS"))
            .Concat(People(1, "Tura", "Meghalaya", school: "Class 10"))
            .Concat(People(1, null, null, school: "Class 9")).ToList();
        var plan = AutoGroupService.Plan(people, 5).Where(p => p.Channel == GroupChannel.Phone).ToList();

        Assert.Equal(
            [("Phone · Guntur", 6), ("Phone · Andhra Pradesh · Other cities", 5), ("Phone · Other places", 2), ("Phone · Class 9", 1), ("Phone · Class 10", 1), ("Phone · B.A.", 9), ("Phone · Other degrees", 2)],
            plan.Select(p => (p.Name, p.ContactIds.Count)));
        Assert.Equal(people.Count, plan.Where(p => p.Category == GroupCategory.City).SelectMany(p => p.ContactIds).Distinct().Count());
        Assert.All(plan, p => Assert.Equal((p.Channel, p.Category), (AutoGroupService.ChannelOf(p.Rule), AutoGroupService.CategoryOf(p.Rule))));
    }

    [Fact]
    public void Mail_groups_need_a_valid_email_and_phone_groups_a_valid_phone()
    {
        var both = People(5, "Guntur", null).ToList();
        var phoneOnly = People(2, "Guntur", null, mail: false).ToList();
        var mailOnly = People(1, "Guntur", null, phone: false).ToList();
        var plan = AutoGroupService.Plan([.. both, .. phoneOnly, .. mailOnly, .. People(3, "Guntur", null, mail: false, phone: false)], 5).ToDictionary(p => p.Name);

        Assert.Equal(both.Concat(mailOnly).Select(c => c.Id), plan["Mail · Guntur"].ContactIds);
        Assert.Equal(both.Concat(phoneOnly).Select(c => c.Id), plan["Phone · Guntur"].ContactIds);
        Assert.Equal(2, plan.Count);
    }
}
