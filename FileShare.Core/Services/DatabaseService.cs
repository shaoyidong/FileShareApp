using Dapper;
using FileShare.Core.Models;
using FileShare.Core.Models.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Data;
using System.IO;

namespace FileShare.Core.Services;

/// <summary>
/// 数据库服务实现
/// </summary>
[DapperAot]
public class DatabaseService : IDatabaseService
{
    private readonly ILogger<DatabaseService> _logger;
    private readonly string _connectionString;
  
    /// <summary>
    /// 构造函数
    /// </summary>
    /// <param name="databasePath">数据库文件路径</param>
    public DatabaseService(string databasePath, Microsoft.Extensions.Logging.ILoggerFactory? loggerFactory = null)
    {
        _logger = loggerFactory?.CreateLogger<DatabaseService>() ?? NullLogger<DatabaseService>.Instance;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Default
        }.ToString();
        InitializeDatabase(databasePath);
    }
    
    /// <summary>
    /// 初始化数据库
    /// </summary>
    private void InitializeDatabase(string databasePath)
    {
        // 确保目录存在
        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }
        
        // 创建表
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        
        const string createTableSql = @"
            CREATE TABLE IF NOT EXISTS DeviceId (
                ID INTEGER PRIMARY KEY AUTOINCREMENT,
                DeviceId TEXT NOT NULL UNIQUE,
                CreatedAt DATETIME NOT NULL
            );
            
            CREATE TABLE IF NOT EXISTS ReceiveHistory (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                FileName TEXT NOT NULL,
                FileSize INTEGER NOT NULL,
                SavePath TEXT NOT NULL,
                CreatedAt DATETIME NOT NULL,
                Direction INTEGER NOT NULL DEFAULT 0,
                PeerId TEXT NOT NULL,
                PeerName TEXT,
                FilePath TEXT,
                Status INTEGER NOT NULL DEFAULT 2,
                ErrorMessage TEXT,
                Message TEXT
            );";
        
        connection.Execute(createTableSql);

        // 老版本数据库缺少的列按需补齐；随后重建仍带旧列名的表并删除它们。
        EnsureColumn(connection, "ReceiveHistory", "Direction", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(connection, "ReceiveHistory", "PeerId", "TEXT");
        EnsureColumn(connection, "ReceiveHistory", "PeerName", "TEXT");
        EnsureColumn(connection, "ReceiveHistory", "FilePath", "TEXT");
        EnsureColumn(connection, "ReceiveHistory", "Status", "INTEGER NOT NULL DEFAULT 2");
        EnsureColumn(connection, "ReceiveHistory", "ErrorMessage", "TEXT");
        // 文本消息记录：完整内容直接入库（不落盘），旧库自动补列
        EnsureColumn(connection, "ReceiveHistory", "Message", "TEXT");

        RemoveLegacyPeerColumns(connection);
    }

    /// <summary>
    /// 旧版表使用 SenderId / SenderDeviceName 作为对端字段。这里把数据合并到
    /// PeerId / PeerName 后重建表，彻底删除两个历史遗留列（SQLite 旧版本也能执行）。
    /// </summary>
    private void RemoveLegacyPeerColumns(SqliteConnection connection)
    {
        var columns = GetColumnNames(connection, "ReceiveHistory");
        var hasSenderId = columns.Contains("SenderId");
        var hasSenderName = columns.Contains("SenderDeviceName");
        if (!hasSenderId && !hasSenderName)
        {
            return;
        }

        var peerIdExpr = hasSenderId
            ? "COALESCE(NULLIF(TRIM(PeerId), ''), NULLIF(TRIM(SenderId), ''), '')"
            : "COALESCE(NULLIF(TRIM(PeerId), ''), '')";
        var peerNameExpr = hasSenderName
            ? "COALESCE(NULLIF(TRIM(PeerName), ''), NULLIF(TRIM(SenderDeviceName), ''), NULL)"
            : "NULLIF(TRIM(PeerName), '')";

        using var transaction = connection.BeginTransaction();
        try
        {
            connection.Execute(@"
                CREATE TABLE ReceiveHistory_Migrated (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    FileName TEXT NOT NULL,
                    FileSize INTEGER NOT NULL,
                    SavePath TEXT NOT NULL,
                    CreatedAt DATETIME NOT NULL,
                    Direction INTEGER NOT NULL DEFAULT 0,
                    PeerId TEXT NOT NULL,
                    PeerName TEXT,
                    FilePath TEXT,
                    Status INTEGER NOT NULL DEFAULT 2,
                    ErrorMessage TEXT,
                    Message TEXT
                );", transaction: transaction);
            connection.Execute($@"
                INSERT INTO ReceiveHistory_Migrated
                    (Id, FileName, FileSize, SavePath, CreatedAt, Direction, PeerId, PeerName, FilePath, Status, ErrorMessage, Message)
                SELECT
                    Id, FileName, FileSize, SavePath, CreatedAt, Direction,
                    {peerIdExpr},
                    {peerNameExpr},
                    FilePath, Status, ErrorMessage, Message
                FROM ReceiveHistory;", transaction: transaction);
            connection.Execute("DROP TABLE ReceiveHistory;", transaction: transaction);
            connection.Execute("ALTER TABLE ReceiveHistory_Migrated RENAME TO ReceiveHistory;", transaction: transaction);
            transaction.Commit();
            _logger.LogInformation("已迁移 ReceiveHistory 表结构并删除旧的 SenderId / SenderDeviceName 列");
        }
        catch (Exception ex)
        {
            transaction.Rollback();
            _logger.LogError(ex, "迁移 ReceiveHistory 表结构失败");
            throw;
        }
    }

    private static HashSet<string> GetColumnNames(SqliteConnection connection, string table)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in connection.Query<TableColumnInfo>($"PRAGMA table_info({table});"))
        {
            columns.Add(info.Name);
        }

        return columns;
    }

    /// <summary>
    /// 如果表缺少某列则补上（SQLite 不支持 ADD COLUMN IF NOT EXISTS，用 PRAGMA 判断）。
    /// </summary>
    private void EnsureColumn(SqliteConnection connection, string table, string column, string definition)
    {
        try
        {
            var columns = connection.Query<TableColumnInfo>($"PRAGMA table_info({table});");
            foreach (var info in columns)
            {
                if (string.Equals(info.Name, column, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            connection.Execute($"ALTER TABLE {table} ADD COLUMN {column} {definition};");
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException)
        {
            _logger.LogError(ex, "Failed to add column {Column} to table {Table}", column, table);
            // 迁移失败不应阻止应用启动：旧库仍可读写（只是缺少新字段）
        }
    }

    /// <summary>PRAGMA table_info 的结果行。</summary>
    public sealed class TableColumnInfo
    {
        public string Name { get; set; } = string.Empty;
    }
    
    /// <summary>
    /// 获取或创建设备ID
    /// </summary>
    /// <returns>设备ID</returns>
    public string GetOrCreateDeviceId()
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        
        const string selectSql = "SELECT * FROM DeviceId ORDER BY CreatedAt DESC LIMIT 1;";
        var deviceIdEntity = connection.QueryFirstOrDefault<DeviceIdEntity>(selectSql);
        
        if (deviceIdEntity != null)
        {
            return deviceIdEntity.DeviceId;
        }
        
        // 创建新设备ID
        var newDeviceId = Guid.NewGuid().ToString();
        var newEntity = new DeviceIdEntity
        {
            DeviceId = newDeviceId,
            CreatedAt = DateTime.UtcNow
        };
        
        const string insertSql = "INSERT INTO DeviceId (DeviceId, CreatedAt) VALUES (@DeviceId, @CreatedAt);";
        connection.Execute(insertSql, newEntity);
        
        return newDeviceId;
    }
    
    /// <summary>
    /// 增加一条传输历史（接收/发送共用）
    /// </summary>
    /// <param name="receiveHistory">历史记录</param>
    /// <returns>是否写入成功</returns>
    public async Task<bool> AddSingleReceiveHistoryAsync(ReceiveHistoryEntity receiveHistory)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        
        const string insertSql = @"INSERT INTO ReceiveHistory (FileName, FileSize, SavePath, CreatedAt, Direction, PeerId, PeerName, FilePath, Status, ErrorMessage, Message)
                                   VALUES (@FileName, @FileSize, @SavePath, @CreatedAt, @Direction, @PeerId, @PeerName, @FilePath, @Status, @ErrorMessage, @Message);";
        var result = await connection.ExecuteAsync(insertSql, receiveHistory);
        
        return result > 0;
    }
    
    /// <summary>
    /// 删除一条历史
    /// </summary>
    /// <param name="id"></param>
    /// <returns></returns>
    public async Task<bool> DeleteSingleReceiveHistoryAsync(int id)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        
        const string deleteSql = "DELETE FROM ReceiveHistory WHERE Id = @Id;";
        var result = await connection.ExecuteAsync(deleteSql, new { Id = id });
        
        return result > 0;
    }
    
    /// <summary>
    /// 清空历史
    /// </summary>
    /// <returns></returns>
    public async Task<bool> ClearReceiveHistoryAsync()
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        // SQLite 不支持 TRUNCATE，使用 DELETE 清空表
        const string deleteSql = @"DELETE FROM ReceiveHistory;
                                   DELETE FROM sqlite_sequence WHERE name = 'ReceiveHistory';";
        await connection.ExecuteAsync(deleteSql);
        return true;
    }
    
    /// <summary>
    /// 获取所有历史（接收 + 发送），按时间倒序
    /// </summary>
    /// <returns></returns>
    public async Task<IEnumerable<ReceiveHistoryEntity>> GetAllReceiveHistoryAsync()
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        const string selectSql = "SELECT * FROM ReceiveHistory ORDER BY CreatedAt DESC;";
        var result = await connection.QueryAsync<ReceiveHistoryEntity>(selectSql);

        return result;
    }

    /// <summary>
    /// 键集分页取历史：Id 自增与 CreatedAt 递增一致，按 Id 倒序即新的在前，
    /// 游标（beforeId）走索引区间扫描，深分页也不会像 OFFSET 那样越来越慢。
    /// </summary>
    public async Task<IReadOnlyList<ReceiveHistoryEntity>> GetReceiveHistoryPageAsync(
        int pageSize, int? beforeId, FileShare.Core.Models.TransferDirection? direction)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        var sql = "SELECT * FROM ReceiveHistory WHERE (@BeforeId IS NULL OR Id < @BeforeId)";
        if (direction is not null)
        {
            sql += " AND Direction = @Direction";
        }

        sql += " ORDER BY Id DESC LIMIT @PageSize;";
        var result = await connection.QueryAsync<ReceiveHistoryEntity>(
            sql, new { BeforeId = beforeId, Direction = direction, PageSize = pageSize });

        return result.ToList();
    }

    /// <summary>
    /// 统计历史总条数（可按方向筛选）。
    /// </summary>
    public async Task<int> CountReceiveHistoryAsync(FileShare.Core.Models.TransferDirection? direction)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        var sql = "SELECT COUNT(*) FROM ReceiveHistory";
        if (direction is not null)
        {
            sql += " WHERE Direction = @Direction";
        }

        var count = await connection.ExecuteScalarAsync<int>(sql, new { Direction = direction });
        return count;
    }
}
