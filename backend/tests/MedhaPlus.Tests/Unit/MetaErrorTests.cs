using MedhaPlus.Core.Domain;
using MedhaPlus.Core.Providers;

namespace MedhaPlus.Tests.Unit;

public class MetaErrorTests
{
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
