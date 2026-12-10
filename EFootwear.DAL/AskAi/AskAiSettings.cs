using Microsoft.Extensions.Configuration;

namespace EFootwear.DAL.AskAi;

/// <summary>
/// Ask AI settings. The key is a secret: keep it in user secrets (development) or the environment (AskAi__ApiKey), never in appsettings.
///
///   AskAi:ApiKey           key of the language model provider (empty = Ask AI is switched off)
///   AskAi:ProviderBaseUrl  any OpenAI-compatible chat API; default Groq (free tier)
///   AskAi:Model            a model of that provider that can call tools
///   ConnectionStrings:AskAiReader  the read-only login of db/create_ai_login.sql (empty = Ask AI is switched off)
/// </summary>
public sealed record AskAiSettings(string? ApiKey, string ProviderBaseUrl, string Model, string? ReaderConnectionString)
{
    public const string SectionName = "AskAi";
    public const string ReaderConnectionStringName = "AskAiReader";
    public const string DefaultProviderBaseUrl = "https://api.groq.com/openai/v1";
    public const string DefaultModel = "openai/gpt-oss-120b";

    public static AskAiSettings FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        return new AskAiSettings(
            NullIfBlank(section["ApiKey"]),
            NullIfBlank(section["ProviderBaseUrl"]) ?? DefaultProviderBaseUrl,
            NullIfBlank(section["Model"]) ?? DefaultModel,
            NullIfBlank(configuration.GetConnectionString(ReaderConnectionStringName)));
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
