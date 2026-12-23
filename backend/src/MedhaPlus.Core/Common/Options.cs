namespace MedhaPlus.Core.Common;

public class SecurityOptions
{
    public const string Section = "Security";
    /// <summary>Base64 256-bit key used for AES-GCM field encryption.</summary>
    public string EncryptionKey { get; set; } = "";
    /// <summary>Secret used to compute keyed phone hashes (HMAC-SHA256).</summary>
    public string HashingKey { get; set; } = "";
}

public class JwtOptions
{
    public const string Section = "Jwt";
    public string Issuer { get; set; } = "medhaplus";
    public string Audience { get; set; } = "medhaplus";
    public string SigningKey { get; set; } = "";
    public int ExpiryMinutes { get; set; } = 480;
}

public class MessagingOptions
{
    public const string Section = "Messaging";
    /// <summary>simulator | deeplink | meta</summary>
    public string DefaultProvider { get; set; } = "deeplink";
    public string DefaultCountry { get; set; } = "IN";
    /// <summary>Only message contacts that have recorded consent.</summary>
    public bool RequireConsent { get; set; } = true;
    /// <summary>Identical text to the same number within this window is skipped as a duplicate.</summary>
    public int DuplicateWindowHours { get; set; } = 24;
    public int MaxAttempts { get; set; } = 4;
    public int RetryBaseSeconds { get; set; } = 30;
    /// <summary>Global throughput cap for the dispatcher.</summary>
    public int MaxMessagesPerMinute { get; set; } = 60;
    /// <summary>A city, state or degree gets its own automatic group when at least this many contacts with a valid address share it.</summary>
    public int AutoGroupMinSize { get; set; } = 5;
    public int MaxBatchSize { get; set; } = 500;
    public int WorkerPollSeconds { get; set; } = 2;
    /// <summary>Public base URL used to build absolute links for uploaded media (Meta must be able to fetch them).</summary>
    public string PublicBaseUrl { get; set; } = "http://localhost:8080";
    public string[] OptOutKeywords { get; set; } = ["STOP", "UNSUBSCRIBE", "OPT OUT", "OPTOUT"];
}

public class MetaOptions
{
    public const string Section = "WhatsApp:Meta";
    public string BaseUrl { get; set; } = "https://graph.facebook.com";
    public string ApiVersion { get; set; } = "v23.0";
    public string? AccessToken { get; set; }
    public string? PhoneNumberId { get; set; }
    /// <summary>App secret used to verify X-Hub-Signature-256 on incoming webhooks.</summary>
    public string? AppSecret { get; set; }
    /// <summary>Token Meta echoes during webhook verification.</summary>
    public string? VerifyToken { get; set; }
    public bool IsConfigured => !string.IsNullOrWhiteSpace(AccessToken) && !string.IsNullOrWhiteSpace(PhoneNumberId);
}

public class SimulatorOptions
{
    public const string Section = "WhatsApp:Simulator";
    /// <summary>Fraction of messages (0..1) the simulator fails, to exercise retries and failure reporting.</summary>
    public double FailureRate { get; set; } = 0.05;
    public int DeliveredAfterSeconds { get; set; } = 3;
    public int ReadAfterSeconds { get; set; } = 8;
}

public class StorageOptions
{
    public const string Section = "Storage";
    public string MediaPath { get; set; } = "data/media";
    public string ExportPath { get; set; } = "data/exports";
    public long MaxUploadBytes { get; set; } = 16 * 1024 * 1024;
}

public class ChannelOptions
{
    public const string Section = "Channels";
    /// <summary>Keyword rules for message categorisation. First match wins; otherwise "General".</summary>
    public Dictionary<string, string[]> Categories { get; set; } = new()
    {
        ["Jobs"] = ["hiring", "job", "vacancy", "career", "opening", "recruit"],
        ["Offers"] = ["discount", "offer", "sale", "coupon", "% off", "deal"],
        ["Events"] = ["webinar", "event", "meetup", "register", "conference", "workshop"],
        ["News"] = ["breaking", "update", "announced", "report", "news"],
    };
}
