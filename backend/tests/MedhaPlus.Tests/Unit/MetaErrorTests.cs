using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Providers;

namespace MedhaPlus.Tests.Unit;

public class MetaErrorTests
{
    [Theory]
    [InlineData("http://localhost:8080/media/a.png", "Hi")]
    [InlineData("http://localhost:8080/media/a.pdf", "Hi\nhttp://localhost:8080/media/a.pdf")]
    [InlineData("https://example.com/a.png", "Hi\nhttps://example.com/a.png")]
    public void Click_to_chat_leaves_out_pictures_only_this_computer_can_open(string media, string expected) =>
        Assert.Equal("https://wa.me/919840000001?text=" + Uri.EscapeDataString(expected), DeepLinkProvider.BuildLink("+919840000001", "Hi", media));

    [Theory]
    [InlineData(131026, "not on WhatsApp")]
    [InlineData(131047, "template approved by Meta")]
    [InlineData(999, "999: Something else")]
    public void Webhook_failures_say_what_went_wrong(int code, string expected)
    {
        var json = $$$"""{"entry":[{"changes":[{"value":{"statuses":[{"id":"wamid.1","status":"failed","timestamp":"1766480000","errors":[{"code":{{{code}}},"title":"Something else"}]}]}}]}]}""";
        var update = Assert.Single(MetaWebhookParser.Parse(json).Statuses);
        Assert.Equal(MessageStatus.Failed, update.Status);
        Assert.Contains(expected, update.Error);
    }
}
