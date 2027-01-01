using System.Text.Json;
using IdmClone.Core.Models;
using Microsoft.Data.Sqlite;

namespace IdmClone.Core.Persistence;

public sealed class SqliteDownloadRepository : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private readonly string _connectionString;
    private readonly object _dbLock = new();

    public string DatabasePath { get; }

    public SqliteDownloadRepository(string? databasePath = null)
    {
        DatabasePath = databasePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IdmClone",
            "idmclone.db");

        var dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InitializeSchema();
    }

    private void InitializeSchema()
    {
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
PRAGMA journal_mode=WAL;
PRAGMA synchronous=NORMAL;

CREATE TABLE IF NOT EXISTS Downloads (
    Id TEXT PRIMARY KEY,
    Url TEXT NOT NULL,
    FinalUrl TEXT NOT NULL,
    FileName TEXT NOT NULL,
    SaveDirectory TEXT NOT NULL,
    Category INTEGER NOT NULL,
    TotalBytes INTEGER NULL,
    DownloadedBytes INTEGER NOT NULL,
    Status INTEGER NOT NULL,
    SupportsRange INTEGER NOT NULL,
    MaxConnections INTEGER NOT NULL,
    SpeedLimitBytesPerSec INTEGER NULL,
    HeadersJson TEXT NOT NULL,
    Description TEXT NOT NULL,
    QueueName TEXT NOT NULL,
    MediaType TEXT NOT NULL,
    CreatedAt TEXT NOT NULL,
    LastTryAt TEXT NULL,
    CompletedAt TEXT NULL,
    LastError TEXT NULL
);

CREATE TABLE IF NOT EXISTS Segments (
    DownloadId TEXT NOT NULL,
    SegmentIndex INTEGER NOT NULL,
    StartByte INTEGER NOT NULL,
    EndByte INTEGER NOT NULL,
    DownloadedBytes INTEGER NOT NULL,
    Status INTEGER NOT NULL,
    TempFilePath TEXT NOT NULL,
    RetryCount INTEGER NOT NULL,
    LastError TEXT NULL,
    PRIMARY KEY (DownloadId, SegmentIndex),
    FOREIGN KEY (DownloadId) REFERENCES Downloads(Id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS Settings (
    Key TEXT PRIMARY KEY,
    Value TEXT NOT NULL
);
";
            cmd.ExecuteNonQuery();
        }
    }

    public List<DownloadItem> LoadAllDownloads()
    {
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            var items = new Dictionary<string, DownloadItem>(StringComparer.OrdinalIgnoreCase);

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
SELECT Id, Url, FinalUrl, FileName, SaveDirectory, Category, TotalBytes, DownloadedBytes,
       Status, SupportsRange, MaxConnections, SpeedLimitBytesPerSec, HeadersJson,
       Description, QueueName, MediaType, CreatedAt, LastTryAt, CompletedAt, LastError
FROM Downloads
ORDER BY CreatedAt DESC;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var headersJson = reader.GetString(12);
                    var headers = JsonSerializer.Deserialize<Dictionary<string, string>>(headersJson, JsonOpts)
                                  ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                    var status = (DownloadStatus)reader.GetInt32(8);
                    // Normalize interrupted active statuses back to Paused on cold restart
                    if (status is DownloadStatus.Connecting or DownloadStatus.Downloading or DownloadStatus.Merging)
                        status = DownloadStatus.Paused;

                    var item = new DownloadItem
                    {
                        Id = reader.GetString(0),
                        Url = reader.GetString(1),
                        FinalUrl = reader.GetString(2),
                        FileName = reader.GetString(3),
                        SaveDirectory = reader.GetString(4),
                        Category = (DownloadCategory)reader.GetInt32(5),
                        TotalBytes = reader.IsDBNull(6) ? null : reader.GetInt64(6),
                        DownloadedBytes = reader.GetInt64(7),
                        Status = status,
                        SupportsRange = reader.GetInt32(9) != 0,
                        MaxConnections = reader.GetInt32(10),
                        SpeedLimitBytesPerSec = reader.IsDBNull(11) ? null : reader.GetInt64(11),
                        Headers = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase),
                        Description = reader.GetString(13),
                        QueueName = reader.GetString(14),
                        MediaType = reader.GetString(15),
                        CreatedAt = DateTimeOffset.Parse(reader.GetString(16)),
                        LastTryAt = reader.IsDBNull(17) ? null : DateTimeOffset.Parse(reader.GetString(17)),
                        CompletedAt = reader.IsDBNull(18) ? null : DateTimeOffset.Parse(reader.GetString(18)),
                        LastError = reader.IsDBNull(19) ? null : reader.GetString(19)
                    };
                    items[item.Id] = item;
                }
            }

            using (var segCmd = conn.CreateCommand())
            {
                segCmd.CommandText = @"
SELECT DownloadId, SegmentIndex, StartByte, EndByte, DownloadedBytes, Status, TempFilePath, RetryCount, LastError
FROM Segments
ORDER BY DownloadId, SegmentIndex;";
                using var segReader = segCmd.ExecuteReader();
                while (segReader.Read())
                {
                    var downloadId = segReader.GetString(0);
                    if (!items.TryGetValue(downloadId, out var parent))
                        continue;

                    var segStatus = (SegmentStatus)segReader.GetInt32(5);
                    if (segStatus is SegmentStatus.Connecting or SegmentStatus.Receiving)
                        segStatus = SegmentStatus.Paused;

                    parent.Segments.Add(new DownloadSegment
                    {
                        Index = segReader.GetInt32(1),
                        StartByte = segReader.GetInt64(2),
                        EndByte = segReader.GetInt64(3),
                        DownloadedBytes = segReader.GetInt64(4),
                        Status = segStatus,
                        TempFilePath = segReader.GetString(6),
                        RetryCount = segReader.GetInt32(7),
                        LastError = segReader.IsDBNull(8) ? null : segReader.GetString(8)
                    });
                }
            }

            return items.Values.ToList();
        }
    }

    public void UpsertDownload(DownloadItem item)
    {
        List<DownloadSegment> segmentsSnapshot;
        lock (item.Segments)
        {
            segmentsSnapshot = item.Segments.Select(s => s.Clone()).ToList();
        }

        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
INSERT INTO Downloads (
    Id, Url, FinalUrl, FileName, SaveDirectory, Category, TotalBytes, DownloadedBytes,
    Status, SupportsRange, MaxConnections, SpeedLimitBytesPerSec, HeadersJson,
    Description, QueueName, MediaType, CreatedAt, LastTryAt, CompletedAt, LastError
) VALUES (
    $Id, $Url, $FinalUrl, $FileName, $SaveDirectory, $Category, $TotalBytes, $DownloadedBytes,
    $Status, $SupportsRange, $MaxConnections, $SpeedLimitBytesPerSec, $HeadersJson,
    $Description, $QueueName, $MediaType, $CreatedAt, $LastTryAt, $CompletedAt, $LastError
)
ON CONFLICT(Id) DO UPDATE SET
    Url = excluded.Url,
    FinalUrl = excluded.FinalUrl,
    FileName = excluded.FileName,
    SaveDirectory = excluded.SaveDirectory,
    Category = excluded.Category,
    TotalBytes = excluded.TotalBytes,
    DownloadedBytes = excluded.DownloadedBytes,
    Status = excluded.Status,
    SupportsRange = excluded.SupportsRange,
    MaxConnections = excluded.MaxConnections,
    SpeedLimitBytesPerSec = excluded.SpeedLimitBytesPerSec,
    HeadersJson = excluded.HeadersJson,
    Description = excluded.Description,
    QueueName = excluded.QueueName,
    MediaType = excluded.MediaType,
    CreatedAt = excluded.CreatedAt,
    LastTryAt = excluded.LastTryAt,
    CompletedAt = excluded.CompletedAt,
    LastError = excluded.LastError;";

                cmd.Parameters.AddWithValue("$Id", item.Id);
                cmd.Parameters.AddWithValue("$Url", item.Url);
                cmd.Parameters.AddWithValue("$FinalUrl", item.FinalUrl ?? string.Empty);
                cmd.Parameters.AddWithValue("$FileName", item.FileName);
                cmd.Parameters.AddWithValue("$SaveDirectory", item.SaveDirectory);
                cmd.Parameters.AddWithValue("$Category", (int)item.Category);
                cmd.Parameters.AddWithValue("$TotalBytes", (object?)item.TotalBytes ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$DownloadedBytes", item.DownloadedBytes);
                cmd.Parameters.AddWithValue("$Status", (int)item.Status);
                cmd.Parameters.AddWithValue("$SupportsRange", item.SupportsRange ? 1 : 0);
                cmd.Parameters.AddWithValue("$MaxConnections", item.MaxConnections);
                cmd.Parameters.AddWithValue("$SpeedLimitBytesPerSec", (object?)item.SpeedLimitBytesPerSec ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$HeadersJson", JsonSerializer.Serialize(item.Headers, JsonOpts));
                cmd.Parameters.AddWithValue("$Description", item.Description ?? string.Empty);
                cmd.Parameters.AddWithValue("$QueueName", item.QueueName ?? "Main Download Queue");
                cmd.Parameters.AddWithValue("$MediaType", item.MediaType ?? "Direct");
                cmd.Parameters.AddWithValue("$CreatedAt", item.CreatedAt.ToString("O"));
                cmd.Parameters.AddWithValue("$LastTryAt", item.LastTryAt.HasValue ? item.LastTryAt.Value.ToString("O") : DBNull.Value);
                cmd.Parameters.AddWithValue("$CompletedAt", item.CompletedAt.HasValue ? item.CompletedAt.Value.ToString("O") : DBNull.Value);
                cmd.Parameters.AddWithValue("$LastError", (object?)item.LastError ?? DBNull.Value);
                cmd.ExecuteNonQuery();
            }

            using (var delSeg = conn.CreateCommand())
            {
                delSeg.Transaction = tx;
                delSeg.CommandText = "DELETE FROM Segments WHERE DownloadId = $DownloadId;";
                delSeg.Parameters.AddWithValue("$DownloadId", item.Id);
                delSeg.ExecuteNonQuery();
            }

            if (segmentsSnapshot.Count > 0)
            {
                using var insSeg = conn.CreateCommand();
                insSeg.Transaction = tx;
                insSeg.CommandText = @"
INSERT INTO Segments (
    DownloadId, SegmentIndex, StartByte, EndByte, DownloadedBytes, Status, TempFilePath, RetryCount, LastError
) VALUES (
    $DownloadId, $SegmentIndex, $StartByte, $EndByte, $DownloadedBytes, $Status, $TempFilePath, $RetryCount, $LastError
);";

                var pId = insSeg.Parameters.Add("$DownloadId", SqliteType.Text);
                var pIdx = insSeg.Parameters.Add("$SegmentIndex", SqliteType.Integer);
                var pStart = insSeg.Parameters.Add("$StartByte", SqliteType.Integer);
                var pEnd = insSeg.Parameters.Add("$EndByte", SqliteType.Integer);
                var pDown = insSeg.Parameters.Add("$DownloadedBytes", SqliteType.Integer);
                var pStatus = insSeg.Parameters.Add("$Status", SqliteType.Integer);
                var pPath = insSeg.Parameters.Add("$TempFilePath", SqliteType.Text);
                var pRetry = insSeg.Parameters.Add("$RetryCount", SqliteType.Integer);
                var pErr = insSeg.Parameters.Add("$LastError", SqliteType.Text);

                foreach (var seg in segmentsSnapshot)
                {
                    pId.Value = item.Id;
                    pIdx.Value = seg.Index;
                    pStart.Value = seg.StartByte;
                    pEnd.Value = seg.EndByte;
                    pDown.Value = seg.DownloadedBytes;
                    pStatus.Value = (int)seg.Status;
                    pPath.Value = seg.TempFilePath ?? string.Empty;
                    pRetry.Value = seg.RetryCount;
                    pErr.Value = (object?)seg.LastError ?? DBNull.Value;
                    insSeg.ExecuteNonQuery();
                }
            }

            tx.Commit();
        }
    }

    public void DeleteDownload(string id)
    {
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            using var pragma = conn.CreateCommand();
            pragma.CommandText = "PRAGMA foreign_keys = ON;";
            pragma.ExecuteNonQuery();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Downloads WHERE Id = $Id;";
            cmd.Parameters.AddWithValue("$Id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public AppSettings LoadSettings()
    {
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Value FROM Settings WHERE Key = 'app_settings';";
            var raw = cmd.ExecuteScalar() as string;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(raw, JsonOpts);
                if (loaded != null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.BridgeToken))
                        loaded.BridgeToken = AppSettings.GenerateToken();
                    return loaded;
                }
            }
        }

        var defaults = new AppSettings();
        SaveSettings(defaults);
        return defaults;
    }

    public List<DownloadQueue> LoadQueues()
    {
        List<DownloadQueue>? queues = null;
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Value FROM Settings WHERE Key = 'download_queues';";
            var raw = cmd.ExecuteScalar() as string;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                try
                {
                    queues = JsonSerializer.Deserialize<List<DownloadQueue>>(raw, JsonOpts);
                }
                catch
                {
                    queues = null;
                }
            }
        }

        queues ??= new List<DownloadQueue>();
        var main = queues.FirstOrDefault(q => string.Equals(q.Name, DownloadQueue.MainQueueName, StringComparison.OrdinalIgnoreCase));
        if (main == null)
        {
            queues.Insert(0, new DownloadQueue
            {
                Name = DownloadQueue.MainQueueName,
                IsSystemQueue = true
            });
            SaveQueues(queues);
        }
        else
        {
            main.Name = DownloadQueue.MainQueueName;
            main.IsSystemQueue = true;
        }

        return queues;
    }

    public void SaveQueues(IReadOnlyList<DownloadQueue> queues)
    {
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO Settings (Key, Value) VALUES ('download_queues', $Value)
ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;";
            cmd.Parameters.AddWithValue("$Value", JsonSerializer.Serialize(queues, JsonOpts));
            cmd.ExecuteNonQuery();
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO Settings (Key, Value) VALUES ('app_settings', $Value)
ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;";
            cmd.Parameters.AddWithValue("$Value", JsonSerializer.Serialize(settings, JsonOpts));
            cmd.ExecuteNonQuery();
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
    }
}
