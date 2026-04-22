using BooksChat.Api.Models;
using BooksChat.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace BooksChat.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class ChatController(OpenAiChatService chat, ILogger<ChatController> logger) : ControllerBase
{
    /// <summary>Accepts the latest user line plus prior turns; returns the assistant reply after tools + RAG.</summary>
    [HttpPost]
    public async Task<ActionResult<ChatResponseDto>> Post([FromBody] ChatRequestDto request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Message))
            return BadRequest(new { error = "message is required" });

        try
        {
            var reply = await chat.CompleteChatAsync(request, cancellationToken).ConfigureAwait(false);
            return Ok(new ChatResponseDto { Reply = reply });
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex, "Chat configuration error");
            return StatusCode(503, new { error = ex.Message });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Chat request failed");
            return StatusCode(500, new { error = "Chat request failed. Check server logs." });
        }
    }
}
