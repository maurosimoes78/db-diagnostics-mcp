using System.Data.Common;

namespace DbDiagnostics.Core.Execution;

public static class DbCommandExtensions
{
    /// <summary>Reuses a command for a new parameterised statement.</summary>
    public static DbCommand WithQuery(this DbCommand command, string sql, params (string Name, object Value)[] parameters)
    {
        command.Parameters.Clear();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        return command;
    }

    /// <summary>Reuses a command for a statement with positional parameters ($1, $2, ...).</summary>
    public static DbCommand WithPositionalQuery(this DbCommand command, string sql, params object[] values)
    {
        command.Parameters.Clear();
        command.CommandText = sql;
        foreach (var value in values)
        {
            var parameter = command.CreateParameter();
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        return command;
    }

    /// <summary>Executes the current statement and maps every row.</summary>
    public static async Task<IReadOnlyList<T>> ReadListAsync<T>(this DbCommand command, Func<DbDataReader, T> map, CancellationToken cancellationToken)
    {
        var items = new List<T>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            items.Add(map(reader));
        }

        return items;
    }
}
