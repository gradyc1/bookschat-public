using BooksChat.Api.Configuration;
using BooksChat.Api.Options;
using BooksChat.Api.Services;

var builder = WebApplication.CreateBuilder(args);

var port = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrEmpty(port))
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

builder.Services.AddControllers();

// Database: prefer ConnectionStrings:Default from appsettings; env vars are fallback (e.g. Heroku).
var dbRaw = builder.Configuration.GetConnectionString("Default")
            ?? Environment.GetEnvironmentVariable("DATABASE_URL")
            ?? Environment.GetEnvironmentVariable("JAWSDB_URL")
            ?? Environment.GetEnvironmentVariable("CLEARDB_DATABASE_URL")
            ?? builder.Configuration["DATABASE_URL"]
            ?? throw new InvalidOperationException(
                "Configure MySQL via ConnectionStrings:Default in appsettings.json, or set DATABASE_URL / JAWSDB_URL / CLEARDB_DATABASE_URL.");

var trimmedDb = dbRaw.Trim();
var mysqlCs = trimmedDb.StartsWith("mysql://", StringComparison.OrdinalIgnoreCase)
    ? HerokuMysqlConnectionParser.Resolve(trimmedDb)
    : trimmedDb;

// OpenAI: use OpenAI:ApiKey from appsettings when non-empty; otherwise OPENAI_API_KEY.
var openAiFromConfig = builder.Configuration["OpenAI:ApiKey"];
var openAiKey = !string.IsNullOrWhiteSpace(openAiFromConfig)
    ? openAiFromConfig.Trim()
    : (Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? string.Empty);

var modelFromConfig = builder.Configuration["OpenAI:Model"];
var openAiModel = !string.IsNullOrWhiteSpace(modelFromConfig)
    ? modelFromConfig.Trim()
    : (Environment.GetEnvironmentVariable("OPENAI_MODEL") ?? "gpt-4o-mini");
if (string.IsNullOrWhiteSpace(openAiModel))
    openAiModel = "gpt-4o-mini";

builder.Services.Configure<AppSettings>(o =>
{
    o.MySqlConnectionString = mysqlCs;
    o.OpenAiApiKey = openAiKey;
    o.OpenAiModel = openAiModel.Trim();
});

builder.Services.AddSingleton<BookDatabaseService>();
builder.Services.AddSingleton<OpenAiChatService>();

builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
        policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod());
});

var app = builder.Build();

app.UseCors("Frontend");
app.MapControllers();
app.Run();
