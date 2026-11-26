using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace ChatGateway.Tests.Infrastructure;

// Runs a test action right before the first gateway SQL command that matches — to land a "concurrent" change exactly
// between a read and the write that depends on it (e.g. the manager closes the ticket while a turn is being routed).
public sealed class DbCommandHook : DbCommandInterceptor
{
    private readonly Lock _gate = new();
    private Func<string, bool>? _match;
    private Func<Task>? _action;

    public void Arm(Func<string, bool> match, Func<Task> action)
    {
        lock (_gate)
        {
            _match = match;
            _action = action;
        }
    }

    // Another connection, like another gateway request would use.
    public static async Task ExecuteAsync(string connectionString, string sql, params object[] args)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var arg in args)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = arg });
        }

        await command.ExecuteNonQueryAsync();
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
    {
        await FireAsync(command);
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    {
        await FireAsync(command);
        return result;
    }

    private async Task FireAsync(DbCommand command)
    {
        Func<Task>? action = null;
        lock (_gate)
        {
            if (_match is not null && _match(command.CommandText))
            {
                action = _action;
                _match = null;
                _action = null;
            }
        }

        if (action is not null)
        {
            await action();
        }
    }
}
