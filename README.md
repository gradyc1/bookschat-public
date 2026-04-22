[![Review Assignment Due Date](https://classroom.github.com/assets/deadline-readme-button-22041afd0340ce965d47ae6ef1cefeee28c7c493a6346c4f15d667ab976d596c.svg)](https://classroom.github.com/a/oI_Prc_P)

# Book recommendation chat (full stack)

Plain HTML/CSS/JS chat UI + ASP.NET Core Web API + Heroku MySQL + OpenAI `gpt-4o-mini` with **RAG** (real `books` rows in the prompt) and **function calling** (tools executed in C# against MySQL).

## Repo layout

| Path | Role |
|------|------|
| `BooksChat.sln` | .NET solution entry point |
| `backend/BooksChat.Api/` | ASP.NET Core 9 Web API (`POST /api/chat`) |
| `frontend/` | Static site (`index.html`, `styles.css`, `app.js`) |
| `database/schema.sql` | `books` + `user_list` DDL |
| `database/seed.sql` | ~32 demo titles across genres |

## Heroku MySQL (JawsDB or ClearDB)

1. In the Heroku dashboard, open your app → **Resources** → **Add-ons**.
2. Search for **JawsDB MySQL** or **ClearDB MySQL** and provision it (plan tier is up to you).
3. After provision, Heroku exposes connection info as config vars. Common names:
   - **JawsDB**: `JAWSDB_URL` (a `mysql://…` URL)
   - **ClearDB**: `CLEARDB_DATABASE_URL` (same shape)
4. This API reads, in order: `DATABASE_URL`, then `JAWSDB_URL`, then `CLEARDB_DATABASE_URL`, then `ConnectionStrings:Default` / `DATABASE_URL` in `appsettings.json`.  
   **Tip:** you can mirror the add-on URL into `DATABASE_URL` for clarity:

   ```bash
   heroku config:set DATABASE_URL="$(heroku config:get JAWSDB_URL -a your-app-name)"
   ```

5. Never commit secrets. Use Heroku config locally via:

   ```bash
   heroku config -a your-app-name
   ```

   Copy the MySQL URL into a local environment variable or user-secrets (see below).

## OpenAI API key

Set **one** of:

- Environment variable `OPENAI_API_KEY`, or
- `OpenAI:ApiKey` in `backend/BooksChat.Api/appsettings.json` (prefer **user-secrets** or env vars so the key is not committed), or
- `OPENAI_API_KEY` key in appsettings (same as env name).

The app **does not** ship with a key.

## Run `schema.sql` + `seed.sql` on Heroku MySQL

You need any MySQL client that can reach Heroku (TLS required). Parse the URL:

`mysql://USERNAME:PASSWORD@HOST:PORT/DATABASE`

### MySQL CLI

```bash
export MYSQL_URL='mysql://...'   # paste from Heroku
# mysql client from URL (example pattern — adjust if your shell lacks URI parsing):
mysql --ssl-mode=REQUIRED -h YOUR_HOST -P YOUR_PORT -u YOUR_USER -pYOUR_PASS YOUR_DB < database/schema.sql
mysql --ssl-mode=REQUIRED -h YOUR_HOST -P YOUR_PORT -u YOUR_USER -pYOUR_PASS YOUR_DB < database/seed.sql
```

Use `-p` with **no space** before the password, or let the client prompt (`-p` alone) to avoid shell history leaks.

### MySQL Workbench / GUI

Create a new connection using **SSL required**, host/port/user/password/database from the Heroku URL, then execute `schema.sql` followed by `seed.sql` as SQL scripts.

## Run the backend locally

Prerequisites: [.NET 9 SDK](https://dotnet.microsoft.com/download), network access to Heroku MySQL, OpenAI key.

```bash
cd backend/BooksChat.Api
export DATABASE_URL='mysql://...'    # or JAWSDB_URL / CLEARDB_DATABASE_URL already set
export OPENAI_API_KEY='sk-...'
dotnet run --launch-profile http
```

Default URL: `http://localhost:5115` (see `Properties/launchSettings.json`).

Optional: `dotnet user-secrets set "ConnectionStrings:Default" "mysql://..."` then `dotnet user-secrets set "OpenAI:ApiKey" "sk-..."` from the project directory.

## Run the frontend locally

Because of **CORS**, open the site from an `http://localhost` origin (not `file://`). From the repo root:

```bash
cd frontend
python3 -m http.server 8080
```

Then visit `http://localhost:8080`. If you change the API port or host, edit `API_BASE` at the top of `frontend/app.js`.

## API contract

`POST /api/chat`

```json
{ "message": "string", "history": [{ "role": "user"|"assistant", "content": "..." }] }
```

Response:

```json
{ "reply": "string" }
```

## How the pieces fit (code tour)

- **`Configuration/HerokuMysqlConnectionParser.cs`** — If the configured string starts with `mysql://`, it is parsed into a MySqlConnector connection string (`Server=…;SslMode=Required;…`). Otherwise the string is passed through unchanged (standard ADO.NET format).
- **`Program.cs`** — Loads DB + OpenAI settings from environment variables / appsettings, registers `BookDatabaseService` + `OpenAiChatService`, and enables **CORS** policy `Frontend` for common local dev origins.
- **`Services/BookDatabaseService.cs`** — All SQL: RAG retrieval (`BuildRagContextAsync`), and the four tool implementations (`search_books`, `add_to_list`, `mark_as_read`, `get_my_list`).
- **`Services/OpenAiChatService.cs`** — Builds the system prompt + **DATABASE_CONTEXT** JSON from RAG, replays client `history`, appends the new user message, registers OpenAI tools, then loops: `CompleteChatAsync` → if `FinishReason == ToolCalls`, append assistant tool-call message + parallel `ToolChatMessage` rows with JSON results → call again until a normal assistant text reply.
- **`Controllers/ChatController.cs`** — Thin HTTP layer around `OpenAiChatService`.
- **`frontend/app.js`** — Keeps `history` in memory, renders bubbles, `fetch`es `POST /api/chat` with `{ message, history }` each send.

## References

- [MySqlConnector](https://mysqlconnector.net/)
- [OpenAI .NET SDK](https://github.com/openai/openai-dotnet)
- [Heroku JawsDB](https://elements.heroku.com/addons/jawsdb)
- [Heroku ClearDB](https://elements.heroku.com/addons/cleardb)
