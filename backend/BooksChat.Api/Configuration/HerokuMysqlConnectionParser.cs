namespace BooksChat.Api.Configuration;

/// <summary>
/// Heroku add-ons expose MySQL as a <c>mysql://user:pass@host:port/dbname</c> URL.
/// MySqlConnector expects a classic ADO.NET connection string; this helper bridges the two.
/// </summary>
public static class HerokuMysqlConnectionParser
{
    /// <summary>
    /// If <paramref name="value"/> looks like a Heroku-style MySQL URL, converts it to a
    /// MySqlConnector connection string (SSL on, common Heroku/JawsDB defaults). Otherwise
    /// returns <paramref name="value"/> unchanged so you can still use a normal connection string.
    /// </summary>
    public static string Resolve(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("Database connection string is missing.");

        var trimmed = value.Trim();
        if (!trimmed.StartsWith("mysql://", StringComparison.OrdinalIgnoreCase))
            return trimmed;

        var uri = new Uri(trimmed);
        var userInfo = uri.UserInfo.Split(':', 2);
        var user = Uri.UnescapeDataString(userInfo[0]);
        var password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : string.Empty;
        var database = uri.AbsolutePath.TrimStart('/');
        if (string.IsNullOrEmpty(database))
            throw new InvalidOperationException("DATABASE_URL must include a database name in the path.");

        var port = uri.Port > 0 ? uri.Port : 3306;

        // Heroku remote MySQL requires TLS. MySqlConnector maps SslMode=Required to VERIFY_CA on some clouds;
        // Heroku/JawsDB typically work with Required + default CA bundle.
        return $"Server={uri.Host};Port={port};Database={database};User ID={user};Password={password};"
               + "SslMode=Required;TreatTinyAsBoolean=true;";
    }
}
