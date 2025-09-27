using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Microsoft.Data.Sqlite;

namespace SimPEAly
{
    /// <summary>
    /// Persists OPC UA telemetry and metadata to a lightweight SQLite database.
    /// </summary>
    public sealed class SqliteLogger
    {
        private readonly string _connectionString;

        public SqliteLogger(string dbFileName = "opc_history.db")
        {
            var baseDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? ".";
            var dbPath = Path.Combine(baseDir, dbFileName);
            _connectionString = $"Data Source={dbPath}";
            InitializeDatabase();
        }

        public void LogChange(OpcUaLogEntry entry, AmlOpcUaItem? metadata)
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            using var transaction = connection.BeginTransaction();

            UpsertHistory(connection, transaction, entry, metadata);
            InsertLog(connection, transaction, entry);

            transaction.Commit();
        }

        public IReadOnlyList<OpcUaLogEntry> QueryRecent(int take = 100)
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();

            using var command = connection.CreateCommand();
            command.CommandText = @"
                SELECT Timestamp, Identifier, Name, Namespace, DataType, Value, PreviousValue, ChangeType, ClientId, Quality, ModuleId
                FROM OpcUaLogs
                ORDER BY Timestamp DESC
                LIMIT $take;";
            command.Parameters.AddWithValue("$take", take);

            using var reader = command.ExecuteReader();
            var result = new List<OpcUaLogEntry>();
            while (reader.Read())
            {
                result.Add(ReadLog(reader));
            }

            return result;
        }

        public IReadOnlyList<OpcUaLogEntry> QueryLogs(int take = 500) => QueryRecent(take);

        public AmlOpcUaItem[] GetAllNodes()
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();

            using var command = connection.CreateCommand();
            command.CommandText = @"
                SELECT Identifier, Name, Namespace, DataType, Value, AccessLevel, Timestamp
                FROM OpcUaHistory
                ORDER BY Identifier;";

            using var reader = command.ExecuteReader();
            var items = new List<AmlOpcUaItem>();
            while (reader.Read())
            {
                items.Add(new AmlOpcUaItem
                {
                    Identifier = reader.GetString(0),
                    Name = reader.GetString(1),
                    Namespace = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                    DataType = reader.IsDBNull(3) ? "String" : reader.GetString(3),
                    Value = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                    Access = reader.IsDBNull(5) ? (byte)3 : (byte)reader.GetInt32(5),
                    Timestamp = reader.IsDBNull(6) ? DateTime.UtcNow : DateTime.SpecifyKind(reader.GetDateTime(6), DateTimeKind.Utc)
                });
            }

            return items.ToArray();
        }

        private void InitializeDatabase()
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();

            using (var history = connection.CreateCommand())
            {
                history.CommandText = @"
                    CREATE TABLE IF NOT EXISTS OpcUaHistory (
                        Identifier TEXT PRIMARY KEY,
                        Name TEXT,
                        Namespace TEXT,
                        DataType TEXT,
                        Value TEXT,
                        AccessLevel INTEGER,
                        Timestamp DATETIME
                    );";
                history.ExecuteNonQuery();
            }

            using (var logs = connection.CreateCommand())
            {
                logs.CommandText = @"
                    CREATE TABLE IF NOT EXISTS OpcUaLogs (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        Timestamp DATETIME NOT NULL,
                        Identifier TEXT NOT NULL,
                        Name TEXT,
                        Namespace TEXT,
                        DataType TEXT,
                        Value TEXT,
                        PreviousValue TEXT,
                        ChangeType TEXT,
                        ClientId TEXT,
                        Quality TEXT,
                        ModuleId TEXT
                    );";
                logs.ExecuteNonQuery();
            }

            using (var index = connection.CreateCommand())
            {
                index.CommandText = "CREATE INDEX IF NOT EXISTS IX_OpcUaLogs_Identifier ON OpcUaLogs(Identifier);";
                index.ExecuteNonQuery();
            }
        }

        private void UpsertHistory(SqliteConnection connection, SqliteTransaction transaction, OpcUaLogEntry entry, AmlOpcUaItem? metadata)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = @"
                INSERT INTO OpcUaHistory (Identifier, Name, Namespace, DataType, Value, AccessLevel, Timestamp)
                VALUES ($id, $name, $ns, $dt, $val, $access, $ts)
                ON CONFLICT(Identifier) DO UPDATE SET
                    Name = excluded.Name,
                    Namespace = excluded.Namespace,
                    DataType = excluded.DataType,
                    Value = excluded.Value,
                    AccessLevel = excluded.AccessLevel,
                    Timestamp = excluded.Timestamp;";

            command.Parameters.AddWithValue("$id", entry.Identifier);
            command.Parameters.AddWithValue("$name", metadata?.Name ?? entry.Name ?? entry.Identifier);
            command.Parameters.AddWithValue("$ns", metadata?.Namespace ?? entry.Namespace ?? string.Empty);
            command.Parameters.AddWithValue("$dt", metadata?.DataType ?? entry.DataType ?? "String");
            command.Parameters.AddWithValue("$val", entry.Value ?? string.Empty);
            command.Parameters.AddWithValue("$access", metadata is null ? 1 : Convert.ToInt32(metadata.Access));
            command.Parameters.AddWithValue("$ts", entry.Timestamp.ToUniversalTime());

            command.ExecuteNonQuery();
        }

        private void InsertLog(SqliteConnection connection, SqliteTransaction transaction, OpcUaLogEntry entry)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = @"
                INSERT INTO OpcUaLogs (Timestamp, Identifier, Name, Namespace, DataType, Value, PreviousValue, ChangeType, ClientId, Quality, ModuleId)
                VALUES ($ts, $id, $name, $ns, $dt, $val, $prev, $change, $client, $quality, $module);";

            command.Parameters.AddWithValue("$ts", entry.Timestamp.ToUniversalTime());
            command.Parameters.AddWithValue("$id", entry.Identifier);
            command.Parameters.AddWithValue("$name", entry.Name ?? string.Empty);
            command.Parameters.AddWithValue("$ns", entry.Namespace ?? string.Empty);
            command.Parameters.AddWithValue("$dt", entry.DataType ?? string.Empty);
            command.Parameters.AddWithValue("$val", entry.Value ?? string.Empty);
            command.Parameters.AddWithValue("$prev", entry.PreviousValue ?? string.Empty);
            command.Parameters.AddWithValue("$change", entry.ChangeType ?? string.Empty);
            command.Parameters.AddWithValue("$client", entry.ClientId ?? string.Empty);
            command.Parameters.AddWithValue("$quality", entry.Quality ?? string.Empty);
            command.Parameters.AddWithValue("$module", entry.ModuleId ?? string.Empty);

            command.ExecuteNonQuery();
        }

        private static OpcUaLogEntry ReadLog(SqliteDataReader reader)
        {
            return new OpcUaLogEntry
            {
                Timestamp = DateTime.SpecifyKind(reader.GetDateTime(0), DateTimeKind.Utc),
                Identifier = reader.GetString(1),
                Name = reader.IsDBNull(2) ? null : reader.GetString(2),
                Namespace = reader.IsDBNull(3) ? null : reader.GetString(3),
                DataType = reader.IsDBNull(4) ? null : reader.GetString(4),
                Value = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                PreviousValue = reader.IsDBNull(6) ? null : reader.GetString(6),
                ChangeType = reader.IsDBNull(7) ? null : reader.GetString(7),
                ClientId = reader.IsDBNull(8) ? null : reader.GetString(8),
                Quality = reader.IsDBNull(9) ? null : reader.GetString(9),
                ModuleId = reader.IsDBNull(10) ? null : reader.GetString(10)
            };
        }
    }
}
