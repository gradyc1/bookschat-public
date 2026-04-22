using System.Text;
using System.Text.Json;
using BooksChat.Api.Models;
using BooksChat.Api.Options;
using Microsoft.Extensions.Options;
using OpenAI.Chat;

namespace BooksChat.Api.Services;

/// <summary>
/// Calls <c>gpt-4o-mini</c> with tools, runs the tool-call loop, and returns the final assistant string.
/// RAG snippets are appended to the system prompt so every turn is grounded in real <c>books</c> rows.
/// </summary>
public sealed class OpenAiChatService(
    IOptions<AppSettings> options,
    BookDatabaseService books,
    ILogger<OpenAiChatService> logger)
{
    private static readonly BinaryData SearchBooksSchema = BinaryData.FromBytes("""
        {
          "type": "object",
          "properties": {
            "title": { "type": "string", "description": "Partial match on book title (e.g. 'Bird Box', 'Dune'). Use when the user names a book or asks if a title exists." },
            "genre": { "type": "string", "description": "Partial genre match (e.g. fantasy, mystery)." },
            "theme": { "type": "string", "description": "Partial match against themes." },
            "max_pages": { "type": "integer", "description": "Only books with page count <= this value." },
            "min_rating": { "type": "number", "description": "Minimum avg_rating (0-5)." }
          }
        }
        """u8.ToArray());

    private static readonly BinaryData AddToListSchema = BinaryData.FromBytes("""
        {
          "type": "object",
          "properties": {
            "book_id": { "type": "integer", "description": "books.id to add to the reading list." }
          },
          "required": ["book_id"]
        }
        """u8.ToArray());

    private static readonly BinaryData MarkReadSchema = BinaryData.FromBytes("""
        {
          "type": "object",
          "properties": {
            "book_id": { "type": "integer", "description": "books.id to mark read in user_list." },
            "rating": { "type": "integer", "minimum": 1, "maximum": 5, "description": "Your 1-5 star rating." }
          },
          "required": ["book_id", "rating"]
        }
        """u8.ToArray());

    private static readonly BinaryData GetListSchema = BinaryData.FromBytes("""
        { "type": "object", "properties": {} }
        """u8.ToArray());

    private static readonly string SystemPrompt = """
        You are a friendly book recommendation assistant. You help users discover books, explain why they might like them,
        and manage a single shared reading list stored in MySQL (demo app: one implicit user).

        DATABASE_CONTEXT rules (critical):
        - The DATABASE_CONTEXT block is only a partial snapshot of the database — it is NOT the full catalog. Many books exist that are not listed there.
        - If the user asks whether a specific book exists, is in the catalog, or mentions a specific title, you MUST call search_books (use the title parameter for the book name, or other filters as needed) and base your answer on the tool result.
        - Never claim that a book does not exist, or that it is missing from the system, based only on DATABASE_CONTEXT. Always verify with search_books first.
        - For general recommendations you may use DATABASE_CONTEXT as helpful grounding, but for existence or title-specific questions, search_books is authoritative.

        Tools:
        - search_books: query the full catalog (up to 5 rows). Supports optional title (partial match on title), genre, theme, max_pages, min_rating.
        - add_to_list / mark_as_read / get_my_list: manage user_list joined with books.

        Never invent book IDs; use tool results or DATABASE_CONTEXT JSON when appropriate.

        Be concise, warm, and specific (mention titles, authors, genres, ratings when relevant).
        """;

    /// <summary>Use the <c>(model, apiKey)</c> string overload so the HTTP request includes an explicit model id.</summary>
    private readonly ChatClient _chatClient = new ChatClient(
        model: ResolveModel(options),
        apiKey: options.Value.OpenAiApiKey ?? string.Empty);

    private static string ResolveModel(IOptions<AppSettings> options)
    {
        var m = options.Value.OpenAiModel?.Trim();
        return string.IsNullOrEmpty(m) ? "gpt-4o-mini" : m;
    }

    public async Task<string> CompleteChatAsync(ChatRequestDto request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.OpenAiApiKey))
            throw new InvalidOperationException(
                "OpenAI API key is not configured. Set OpenAI:ApiKey in appsettings.json, or OPENAI_API_KEY in the environment.");

        var ragJson = await books.BuildRagContextAsync(request.Message, cancellationToken);

        var messages = new List<ChatMessage>
        {
            new SystemChatMessage(
                SystemPrompt
                + "\n\nDATABASE_CONTEXT (partial snapshot from MySQL `books` — not exhaustive; IDs in this JSON are authoritative for listed rows only):\n"
                + ragJson)
        };

        foreach (var h in request.History)
        {
            if (string.IsNullOrWhiteSpace(h.Content))
                continue;

            if (h.Role.Equals("user", StringComparison.OrdinalIgnoreCase))
                messages.Add(new UserChatMessage(h.Content));
            else if (h.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase))
                messages.Add(new AssistantChatMessage(h.Content));
        }

        messages.Add(new UserChatMessage(request.Message));

        var toolDefinitions = new[]
        {
            ChatTool.CreateFunctionTool(
                "search_books",
                "Search the books catalog (authoritative). Optional filters: title (LIKE match on title), genre, theme, max_pages, min_rating. Returns up to 5 JSON rows. Use title when the user names a book or asks if it exists.",
                SearchBooksSchema),
            ChatTool.CreateFunctionTool(
                "add_to_list",
                "Add a book to the user's list as to_read.",
                AddToListSchema),
            ChatTool.CreateFunctionTool(
                "mark_as_read",
                "Mark a book as read and set the user's 1-5 rating.",
                MarkReadSchema),
            ChatTool.CreateFunctionTool(
                "get_my_list",
                "Return the user's reading list joined with book metadata.",
                GetListSchema)
        };

        var chatOptions = new ChatCompletionOptions();
        foreach (var t in toolDefinitions)
            chatOptions.Tools.Add(t);

        const int maxIterations = 12;
        for (var i = 0; i < maxIterations; i++)
        {
            var result = await _chatClient.CompleteChatAsync(messages, chatOptions, cancellationToken)
                .ConfigureAwait(false);
            var completion = result.Value;

            if (completion.FinishReason == ChatFinishReason.ToolCalls)
            {
                messages.Add(new AssistantChatMessage(completion));
                foreach (var call in completion.ToolCalls)
                {
                    var output = await ExecuteToolAsync(call, cancellationToken).ConfigureAwait(false);
                    messages.Add(new ToolChatMessage(call.Id, output));
                }

                continue;
            }

            var text = FlattenAssistantText(completion);
            if (string.IsNullOrWhiteSpace(text) && !string.IsNullOrWhiteSpace(completion.Refusal))
                return completion.Refusal;

            return string.IsNullOrWhiteSpace(text)
                ? "(No text returned from the model.)"
                : text;
        }

        logger.LogWarning("Tool loop exceeded max iterations");
        return "I hit an internal iteration limit while calling tools; please try a simpler question.";
    }

    private async Task<string> ExecuteToolAsync(ChatToolCall call, CancellationToken cancellationToken)
    {
        if (call.Kind != ChatToolCallKind.Function)
            return """{"ok":false,"error":"Unsupported tool kind"}""";

        JsonElement args;
        try
        {
            args = string.IsNullOrWhiteSpace(call.FunctionArguments.ToString())
                ? JsonDocument.Parse("{}").RootElement
                : JsonDocument.Parse(call.FunctionArguments.ToString()).RootElement;
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Invalid JSON arguments for tool {Tool}", call.FunctionName);
            return """{"ok":false,"error":"Invalid JSON arguments"}""";
        }

        return call.FunctionName switch
        {
            "search_books" => await books.SearchBooksAsync(args, cancellationToken).ConfigureAwait(false),
            "add_to_list" => await books.AddToListAsync(args, cancellationToken).ConfigureAwait(false),
            "mark_as_read" => await books.MarkAsReadAsync(args, cancellationToken).ConfigureAwait(false),
            "get_my_list" => await books.GetMyListAsync(cancellationToken).ConfigureAwait(false),
            _ => $$"""{"ok":false,"error":"Unknown tool {{call.FunctionName}}"}"""
        };
    }

    private static string FlattenAssistantText(ChatCompletion completion)
    {
        var sb = new StringBuilder();
        foreach (var part in completion.Content)
        {
            if (part.Kind == ChatMessageContentPartKind.Text && part.Text is { Length: > 0 } t)
                sb.Append(t);
        }

        return sb.ToString();
    }
}
