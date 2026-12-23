using MedhaPlus.Core.Messaging;

namespace MedhaPlus.Tests.Unit;

public class EmailHtmlTests
{
    [Theory]
    [InlineData("<p onclick=\"x()\">Hi</p><iframe src=\"https://a.b\"></iframe>", "<p>Hi</p>")]
    [InlineData("<a href=\"javascript:alert(1)\">x</a>", "<a>x</a>")]
    [InlineData("<img src=\"data:image/png;base64,AAAA\"><img src=\"http://a.b/c.png\"><img src=\"other/x.png\">", "")]
    [InlineData("<p style=\"text-align: center; position: fixed\">x</p>", "<p style=\"text-align: center\">x</p>")]
    public void Keeps_only_formatting(string html, string expected) => Assert.Equal(expected, EmailHtml.Clean(html));

    [Fact]
    public void Text_version_keeps_the_structure() =>
        Assert.Equal("Title\n\nOne two\nthree\n\n- a\n- b\n\n1. c\n2. d\n\nSee our site (https://a.b/x)",
            EmailHtml.ToText("<h2>Title</h2><p>One <b>two</b><br>three</p><ul><li><p>a</p></li><li><p>b</p></li></ul><ol><li><p>c</p></li><li><p>d</p></li></ol><p>See <a href=\"https://a.b/x\">our site</a></p>"));

    [Fact]
    public void Pictures_become_part_of_the_email_and_blank_lines_stay()
    {
        var (html, images) = EmailHtml.ForEmail("<p></p><img src=\"/media/../../secret.png\" height=\"9\"><img src=\"/media/a.png\"><img src=\"/media/a.png\">", "folder");
        Assert.Contains("&nbsp;", html);
        Assert.DoesNotContain("height=", html);
        Assert.Equal([Path.Combine("folder", "secret.png"), Path.Combine("folder", "a.png")], images.Select(i => i.Path));
    }
}
