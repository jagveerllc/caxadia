using Npgsql;

namespace Caxadia.Api.Startup;

/// <summary>What a process that didn't start says about it.</summary>
public static class StartupFailure
{
    /// <summary>
    /// One line for a startup that failed: the exception's message and its inner ones down to the base exception,
    /// outermost first, so the cause ("Connection refused") shows behind wrappers. A database failure that doesn't
    /// name the server ends with the host and port from the connection string (never its password).
    /// </summary>
    public static string Describe(Exception exception, IConfiguration? configuration = null)
    {
        var messages = new List<string>();
        var database = false;
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            database |= ex is NpgsqlException;
            var message = string.Join(' ', ex.Message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.');
            if (message.Length > 0 && !messages.Contains(message))
                messages.Add(message);
        }
        var line = messages.Count == 0 ? exception.GetType().Name : string.Join(": ", messages);
        if (database && configuration is not null && DatabaseServer(configuration) is { } server
            && !line.Contains(server.Host, StringComparison.OrdinalIgnoreCase))
            line += $" (database {server.Host}:{server.Port})";
        return line + ".";
    }

    /// <summary>The database host and port the connection string names, or null when it can't be read.</summary>
    private static (string Host, int Port)? DatabaseServer(IConfiguration configuration)
    {
        try
        {
            var server = configuration.GetConnectionString("Database") is { Length: > 0 } whole
                ? new NpgsqlConnectionStringBuilder(whole)
                : new NpgsqlConnectionStringBuilder { Host = configuration["Database:Host"], Port = configuration.GetValue("Database:Port", 5432) };
            return string.IsNullOrWhiteSpace(server.Host) ? null : (server.Host, server.Port);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}
