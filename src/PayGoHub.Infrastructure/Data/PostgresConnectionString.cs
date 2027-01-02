using Npgsql;

namespace PayGoHub.Infrastructure.Data;

/// <summary>
/// Hosted Postgres providers (Neon and others) hand out postgresql:// URLs, which Npgsql
/// does not parse. URLs are converted; keyword connection strings pass through unchanged.
/// </summary>
public static class PostgresConnectionString
{
    private const int DefaultPort = 5432;

    public static string? Normalize(string? value)
    {
        if (value is null) return null;

        var trimmed = value.Trim();
        if (!trimmed.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        // The exception message must never carry the input: it contains the password.
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            throw new FormatException("The database URL is not a valid postgresql:// URL.");
        }

        var userInfo = uri.UserInfo.Split(':', 2);
        var query = uri.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(pair => pair.Length == 2)
            .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]), StringComparer.OrdinalIgnoreCase);

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : DefaultPort,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = Uri.UnescapeDataString(userInfo[0]),
            // Certificate verification unless the URL explicitly asks for less.
            SslMode = query.GetValueOrDefault("sslmode") switch
            {
                "disable" => SslMode.Disable,
                "verify-ca" => SslMode.VerifyCA,
                _ => SslMode.VerifyFull
            }
        };

        if (userInfo.Length == 2)
        {
            builder.Password = Uri.UnescapeDataString(userInfo[1]);
        }

        if (query.GetValueOrDefault("channel_binding") == "require")
        {
            builder.ChannelBinding = ChannelBinding.Require;
        }

        return builder.ConnectionString;
    }
}
