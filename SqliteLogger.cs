using System;
using System.IO;
using System.Reflection;
using Microsoft.Data.Sqlite;
using System.Collections.Generic;

namespace SimPEAly
{
    /// <summary>
    /// SQLite logger for OPC UA nodes.
    /// Maintains both latest values and dynamic attribute history.
    /// Fully compatible with JSON serialization and SignalR.
    /// </summary>
    public class SqliteLogger
    {
        private readonly string _dbPath;
        private bool _enabled = true;
        private bool _quarantined = false;
        private readonly List<OpcUaLogEntry> _memLogs = new();
        private readonly Dictionary<string, AmlOpcUaItem> _memLatest = new(StringComparer.OrdinalIgnoreCase);

        public SqliteLogger(string dbFileName = "opc_history.db")
        {
            var baseDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? ".";
            _dbPath = Path.Combine(baseDir, dbFileName);
            InitializeDatabase();
        }

        /// <summary>
        /// Creates necessary tables if they do not exist.
        /// </summary>
        private void InitializeDatabase()
        {
            try
            {
                // Attempt to (re)enable persistent mode for this initialization attempt.
                _enabled = true;
                using var conn = new SqliteConnection($"Data Source={_dbPath}");
                conn.Open();

            using var createHistoryCmd = conn.CreateCommand();
            createHistoryCmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS OpcUaHistory (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Identifier TEXT NOT NULL UNIQUE,
                    Name TEXT NOT NULL,
                    Namespace TEXT,
                    DataType TEXT,
                    Value TEXT,
                    AccessLevel INTEGER,
                    Timestamp DATETIME DEFAULT CURRENT_TIMESTAMP
                );";
            createHistoryCmd.ExecuteNonQuery();

            using var createAttributesCmd = conn.CreateCommand();
            createAttributesCmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS OpcUaAttributes (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    NodeIdentifier TEXT NOT NULL,
                    AttributeName TEXT NOT NULL,
                    AttributeValue TEXT,
                    Timestamp DATETIME DEFAULT CURRENT_TIMESTAMP
                );";
            createAttributesCmd.ExecuteNonQuery();

            using var createLogTableCmd = conn.CreateCommand();
            createLogTableCmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS OpcUaLogEntries (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Timestamp DATETIME NOT NULL,
                    Identifier TEXT NOT NULL,
                    Name TEXT NOT NULL,
                    Namespace TEXT,
                    DataType TEXT,
                    Value TEXT,
                    PreviousValue TEXT,
                    ChangeType TEXT,
                    ClientId TEXT,
                    Quality TEXT
                );";
            createLogTableCmd.ExecuteNonQuery();

            using var createIndexCmd = conn.CreateCommand();
            createIndexCmd.CommandText = @"
                CREATE INDEX IF NOT EXISTS IX_OpcUaLogEntries_Timestamp
                ON OpcUaLogEntries (Timestamp DESC);";
                createIndexCmd.ExecuteNonQuery();
            }
            catch (SqliteException se) when (IsCorruption(se))
            {
                DisableDueToCorruption(se);
            }
            catch (Exception ex)
            {
                _enabled = false;
                Console.WriteLine($"⚠️ SQLite unavailable, using in-memory logger only: {ex.Message}");
            }
        }

        /// <summary>
        /// Handle a fatal SQLite error (e.g., corrupted DB) by quarantining the file and
        /// switching to in-memory mode to prevent repeated exceptions.
        /// </summary>
        private void DisableDueToCorruption(Exception ex)
        {
            if (_quarantined)
            {
                _enabled = false;
                return;
            }

            try
            {
                var dir = Path.GetDirectoryName(_dbPath) ?? ".";
                var nameNoExt = Path.GetFileNameWithoutExtension(_dbPath);
                var ext = Path.GetExtension(_dbPath);
                var ts = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                var quarantinePath = Path.Combine(dir, $"{nameNoExt}.corrupt-{ts}{ext}");

                if (File.Exists(_dbPath))
                {
                    // Best-effort move. If destination exists, append a random suffix.
                    try
                    {
                        File.Move(_dbPath, quarantinePath, overwrite: false);
                    }
                    catch (IOException)
                    {
                        var rnd = Guid.NewGuid().ToString("N").Substring(0, 8);
                        quarantinePath = Path.Combine(dir, $"{nameNoExt}.corrupt-{ts}-{rnd}{ext}");
                        File.Move(_dbPath, quarantinePath);
                    }
                }

                Console.WriteLine($"⚠️ SQLite database appears corrupt. Quarantined file to '{quarantinePath}'. Switching to in-memory logging. Details: {ex.Message}");
            }
            catch (Exception moveEx)
            {
                Console.WriteLine($"⚠️ Failed to quarantine corrupt SQLite DB: {moveEx.Message}");
            }
            finally
            {
                _enabled = false;
                _quarantined = true;
                // Try to create a fresh, empty database so future writes can persist again.
                try
                {
                    InitializeDatabase();
                    if (_enabled)
                    {
                        Console.WriteLine($"🆕 Fresh SQLite database created at '{_dbPath}'.");
                    }
                }
                catch
                {
                    // If this also fails, we'll continue with in-memory only.
                }
            }
        }

        private static bool IsCorruption(SqliteException ex)
        {
            // 11 = SQLITE_CORRUPT, 26 = SQLITE_NOTADB
            return ex.SqliteErrorCode == 11 || ex.SqliteErrorCode == 26;
        }

        /// <summary>
        /// Logs an OPC UA change into the log table and updates the latest-value cache.
        /// </summary>
        public void LogChange(OpcUaLogEntry entry, AmlOpcUaItem? metadata = null)
        {
            if (entry == null) return;

            if (!_enabled)
            {
                _memLogs.Add(entry);
                if (!string.IsNullOrWhiteSpace(entry.Identifier))
                {
                    if (!_memLatest.TryGetValue(entry.Identifier, out var item))
                    {
                        item = new AmlOpcUaItem
                        {
                            Identifier = entry.Identifier,
                            Name = entry.Name,
                            Namespace = entry.Namespace,
                            DataType = entry.DataType,
                            Access = metadata?.Access ?? 3
                        };
                    }
                    item.Value = entry.Value ?? item.Value;
                    item.Timestamp = entry.Timestamp;
                    _memLatest[entry.Identifier] = item;
                }
                return;
            }

            try
            {
                using var conn = new SqliteConnection($"Data Source={_dbPath}");
                conn.Open();

                using var tx = conn.BeginTransaction();

                using (var logCmd = conn.CreateCommand())
                {
                    logCmd.Transaction = tx;
                    logCmd.CommandText = @"
                        INSERT INTO OpcUaLogEntries (Timestamp, Identifier, Name, Namespace, DataType, Value, PreviousValue, ChangeType, ClientId, Quality)
                        VALUES ($ts, $id, $name, $ns, $dt, $val, $prev, $change, $client, $quality);";
                    logCmd.Parameters.AddWithValue("$ts", entry.Timestamp);
                    logCmd.Parameters.AddWithValue("$id", entry.Identifier);
                    logCmd.Parameters.AddWithValue("$name", entry.Name);
                    logCmd.Parameters.AddWithValue("$ns", entry.Namespace ?? string.Empty);
                    logCmd.Parameters.AddWithValue("$dt", entry.DataType ?? string.Empty);
                    logCmd.Parameters.AddWithValue("$val", entry.Value ?? string.Empty);
                    logCmd.Parameters.AddWithValue("$prev", (object?)entry.PreviousValue ?? DBNull.Value);
                    logCmd.Parameters.AddWithValue("$change", entry.ChangeType ?? "subscription");
                    logCmd.Parameters.AddWithValue("$client", (object?)entry.ClientId ?? DBNull.Value);
                    logCmd.Parameters.AddWithValue("$quality", entry.Quality ?? "Good");
                    logCmd.ExecuteNonQuery();
                }

                using (var latestCmd = conn.CreateCommand())
                {
                    latestCmd.Transaction = tx;
                    latestCmd.CommandText = @"
                        INSERT INTO OpcUaHistory (Identifier, Name, Namespace, DataType, Value, AccessLevel, Timestamp)
                        VALUES ($id, $name, $ns, $dt, $val, $access, $ts)
                        ON CONFLICT(Identifier) DO UPDATE SET
                            Name = excluded.Name,
                            Namespace = excluded.Namespace,
                            DataType = excluded.DataType,
                            Value = excluded.Value,
                            AccessLevel = excluded.AccessLevel,
                            Timestamp = excluded.Timestamp;";
                    latestCmd.Parameters.AddWithValue("$id", entry.Identifier);
                    latestCmd.Parameters.AddWithValue("$name", entry.Name);
                    latestCmd.Parameters.AddWithValue("$ns", entry.Namespace ?? string.Empty);
                    latestCmd.Parameters.AddWithValue("$dt", entry.DataType ?? string.Empty);
                    latestCmd.Parameters.AddWithValue("$val", entry.Value ?? string.Empty);
                    latestCmd.Parameters.AddWithValue("$access", metadata?.Access ?? 3);
                    latestCmd.Parameters.AddWithValue("$ts", entry.Timestamp);
                    latestCmd.ExecuteNonQuery();
                }

                if (metadata != null)
                {
                    using var attrCmd = conn.CreateCommand();
                    attrCmd.Transaction = tx;
                    foreach (var prop in metadata.GetType().GetProperties())
                    {
                        attrCmd.Parameters.Clear();
                        attrCmd.CommandText = @"
                            INSERT INTO OpcUaAttributes (NodeIdentifier, AttributeName, AttributeValue, Timestamp)
                            VALUES ($id, $attr, $val, $ts);";
                        attrCmd.Parameters.AddWithValue("$id", metadata.Identifier);
                        attrCmd.Parameters.AddWithValue("$attr", prop.Name);
                        var val = prop.GetValue(metadata);
                        attrCmd.Parameters.AddWithValue("$val", val?.ToString() ?? string.Empty);
                        attrCmd.Parameters.AddWithValue("$ts", entry.Timestamp);
                        attrCmd.ExecuteNonQuery();
                    }
                }

                tx.Commit();
            }
            catch (SqliteException se) when (IsCorruption(se))
            {
                DisableDueToCorruption(se);
                // Fallback to in-memory so we don't lose this entry entirely
                _memLogs.Add(entry);
                if (!string.IsNullOrWhiteSpace(entry.Identifier))
                {
                    if (!_memLatest.TryGetValue(entry.Identifier, out var item))
                    {
                        item = new AmlOpcUaItem
                        {
                            Identifier = entry.Identifier,
                            Name = entry.Name,
                            Namespace = entry.Namespace,
                            DataType = entry.DataType,
                            Access = metadata?.Access ?? 3
                        };
                    }
                    item.Value = entry.Value ?? item.Value;
                    item.Timestamp = entry.Timestamp;
                    _memLatest[entry.Identifier] = item;
                }
            }
            catch (SqliteException se)
            {
                Console.WriteLine($"⚠️ Logger error: {se.Message}");
            }
        }

        /// <summary>
        /// Queries the most recent N history rows ordered by Timestamp descending.
        /// </summary>
        public AmlOpcUaItem[] QueryRecent(int limit = 100)
        {
            if (!_enabled)
            {
                var resultMem = new List<AmlOpcUaItem>(_memLatest.Values);
                resultMem.Sort((a, b) => Nullable.Compare<DateTime>(b.Timestamp, a.Timestamp));
                return resultMem.Count > limit ? resultMem.GetRange(0, limit).ToArray() : resultMem.ToArray();
            }

            try
            {
                var result = new List<AmlOpcUaItem>();
                using var conn = new SqliteConnection($"Data Source={_dbPath}");
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"SELECT Identifier, Name, Namespace, DataType, Value, AccessLevel, Timestamp
                                     FROM OpcUaHistory ORDER BY Timestamp DESC LIMIT $limit";
                cmd.Parameters.AddWithValue("$limit", limit);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    result.Add(new AmlOpcUaItem
                    {
                        Identifier = reader.GetString(0),
                        Name = reader.GetString(1),
                        Namespace = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                        DataType = reader.IsDBNull(3) ? "String" : reader.GetString(3),
                        Value = reader.IsDBNull(4) ? "" : reader.GetString(4),
                        Access = reader.IsDBNull(5) ? (byte)3 : (byte)reader.GetInt32(5),
                        Timestamp = reader.IsDBNull(6) ? DateTime.UtcNow : reader.GetDateTime(6)
                    });
                }
                return result.ToArray();
            }
            catch (SqliteException se) when (IsCorruption(se))
            {
                DisableDueToCorruption(se);
                var resultMem = new List<AmlOpcUaItem>(_memLatest.Values);
                resultMem.Sort((a, b) => Nullable.Compare<DateTime>(b.Timestamp, a.Timestamp));
                return resultMem.Count > limit ? resultMem.GetRange(0, limit).ToArray() : resultMem.ToArray();
            }
        }

        /// <summary>
        /// Returns recent log entries ordered by timestamp descending.
        /// </summary>
        public OpcUaLogEntry[] QueryLogs(int limit = 200)
        {
            if (!_enabled)
            {
                var list = new List<OpcUaLogEntry>(_memLogs);
                list.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));
                return list.Count > limit ? list.GetRange(0, limit).ToArray() : list.ToArray();
            }

            try
            {
                var result = new List<OpcUaLogEntry>();
                using var conn = new SqliteConnection($"Data Source={_dbPath}");
                conn.Open();

                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT Id, Timestamp, Identifier, Name, Namespace, DataType, Value, PreviousValue, ChangeType, ClientId, Quality
                    FROM OpcUaLogEntries
                    ORDER BY Timestamp DESC
                    LIMIT $limit;";
                cmd.Parameters.AddWithValue("$limit", limit);

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    result.Add(new OpcUaLogEntry
                    {
                        Id = reader.GetInt64(0),
                        Timestamp = reader.GetDateTime(1),
                        Identifier = reader.GetString(2),
                        Name = reader.GetString(3),
                        Namespace = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                        DataType = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                        Value = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                        PreviousValue = reader.IsDBNull(7) ? null : reader.GetString(7),
                        ChangeType = reader.IsDBNull(8) ? "subscription" : reader.GetString(8),
                        ClientId = reader.IsDBNull(9) ? null : reader.GetString(9),
                        Quality = reader.IsDBNull(10) ? "Good" : reader.GetString(10)
                    });
                }

                return result.ToArray();
            }
            catch (SqliteException se) when (IsCorruption(se))
            {
                DisableDueToCorruption(se);
                var list = new List<OpcUaLogEntry>(_memLogs);
                list.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));
                return list.Count > limit ? list.GetRange(0, limit).ToArray() : list.ToArray();
            }
        }

        /// <summary>
        /// Retrieves all logged node values from history table.
        /// </summary>
        public AmlOpcUaItem[] GetAllNodes()
        {
            if (!_enabled)
            {
                return new List<AmlOpcUaItem>(_memLatest.Values).ToArray();
            }

            try
            {
                var result = new List<AmlOpcUaItem>();

                using var conn = new SqliteConnection($"Data Source={_dbPath}");
                conn.Open();

                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Identifier, Name, Namespace, DataType, Value, AccessLevel, Timestamp FROM OpcUaHistory";

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    result.Add(new AmlOpcUaItem
                    {
                        Identifier = reader.GetString(0),
                        Name = reader.GetString(1),
                        Namespace = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        DataType = reader.IsDBNull(3) ? "String" : reader.GetString(3),
                        Value = reader.IsDBNull(4) ? "0.0" : reader.GetString(4),
                        Access = reader.IsDBNull(5) ? (byte)3 : (byte)reader.GetInt32(5),
                        Timestamp = reader.IsDBNull(6) ? DateTime.UtcNow : reader.GetDateTime(6)
                    });
                }

                return result.ToArray();
            }
            catch (SqliteException se) when (IsCorruption(se))
            {
                DisableDueToCorruption(se);
                return new List<AmlOpcUaItem>(_memLatest.Values).ToArray();
            }
        }
    }
}
