using System.Globalization;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal static class SchemaInitializer
{
    internal static void Initialize(SqliteConnection connection, string root)
    {
        var directories = Directory.GetDirectories(root).Order(StringComparer.Ordinal).ToArray();
        if (directories.Length == 0 || directories.Any(path =>
            !DateTime.TryParseExact(Path.GetFileName(path), "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _) || !File.Exists(Path.Combine(path, "push.sql")) ||
            !File.Exists(Path.Combine(path, "rollback.sql"))))
            throw new InvalidOperationException("Expected timestamped migrations with push.sql and rollback.sql.");

        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "CREATE TABLE IF NOT EXISTS SchemaMigrations (Version TEXT PRIMARY KEY NOT NULL)";
        command.ExecuteNonQuery();
        command.CommandText = "SELECT Version FROM SchemaMigrations ORDER BY Version";
        var applied = 0;
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (applied >= directories.Length || reader.GetString(0) != Path.GetFileName(directories[applied]))
                    throw new InvalidOperationException("Database history does not match the packaged migrations.");
                applied++;
            }
        }
        foreach (var path in directories.Skip(applied))
        {
            command.CommandText = File.ReadAllText(Path.Combine(path, "push.sql"));
            command.ExecuteNonQuery();
            command.CommandText = "INSERT INTO SchemaMigrations (Version) VALUES ($version)";
            command.Parameters.AddWithValue("$version", Path.GetFileName(path));
            command.ExecuteNonQuery();
            command.Parameters.Clear();
        }
        transaction.Commit();
    }
}
