using System.Text.Json.Serialization;

namespace BooksChat.Api.Models;

public sealed class ChatRequestDto
{
    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;

    /// <summary>Prior turns: only "user" and "assistant" roles.</summary>
    [JsonPropertyName("history")]
    public List<ChatHistoryItemDto> History { get; set; } = new();
}

public sealed class ChatHistoryItemDto
{
    [JsonPropertyName("role")]
    public string Role { get; set; } = string.Empty;

    [JsonPropertyName("content")]
    public string Content { get; set; } = string.Empty;
}

public sealed class ChatResponseDto
{
    [JsonPropertyName("reply")]
    public string Reply { get; set; } = string.Empty;
}
