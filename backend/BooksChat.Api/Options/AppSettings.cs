namespace BooksChat.Api.Options;

/// <summary>
/// Strongly typed config populated in <c>Program.cs</c> from env vars and appsettings.
/// </summary>
public sealed class AppSettings
{
    public const string SectionName = "App";

    public string MySqlConnectionString { get; set; } = string.Empty;
    public string OpenAiApiKey { get; set; } = string.Empty;

    /// <summary>Chat completion model (e.g. gpt-4o-mini). Default applied in Program.cs when unset.</summary>
    public string OpenAiModel { get; set; } = "gpt-4o-mini";
}
