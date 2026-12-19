using System.Globalization;
using Microsoft.Data.Sqlite;
using StuNetwork.Core.Classification;
using StuNetwork.Core.Flows;

namespace StuNetwork.Core.Persistence;

public sealed class SqliteFlowStore : IAsyncDisposable
{
    private const string DateFormat = "yyyy-MM-dd";

    private const string CreateTableSql = """
        CREATE TABLE IF NOT EXISTS flows (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            pid INTEGER NOT NULL,
            protocol TEXT NOT NULL,
            local_address TEXT NOT NULL,
            local_port INTEGER NOT NULL,
            remote_address TEXT NOT NULL,
            remote_port INTEGER NOT NULL,
            conn_id INTEGER NOT NULL,
            category INTEGER NOT NULL,
            process_name TEXT NOT NULL,
            bytes_in INTEGER NOT NULL,
            bytes_out INTEGER NOT NULL,
            packets_in INTEGER NOT NULL,
            packets_out INTEGER NOT NULL,
            first_seen TEXT NOT NULL,
            last_seen TEXT NOT NULL,
            closed_at TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS idx_flows_category ON flows(category);
        """;

    private readonly string _directory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<DateOnly, SqliteConnection> _connections = new();
    private bool _disposed;

    public SqliteFlowStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(_directory);
    }

    public string DirectoryPath => _directory;

    public string GetDatabasePath(DateOnly date)
        => Path.Combine(_directory, date.ToString(DateFormat, CultureInfo.InvariantCulture) + ".db");

    public IReadOnlyList<DateOnly> GetAvailableDates()
    {
        var dates = new List<DateOnly>();
        if (!Directory.Exists(_directory)) return dates;

        foreach (var path in Directory.EnumerateFiles(_directory, "*.db"))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (DateOnly.TryParseExact(name, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                dates.Add(date);
            }
        }

        dates.Sort();
        dates.Reverse();
        return dates;
    }

    // 辅助：把DateOnly转成绑定用的字符串 yyyy-MM-dd（给ViewModel用）
    public static string DateToString(DateOnly d) => d.ToString(DateFormat, CultureInfo.InvariantCulture);
    // 辅助：字符串转回DateOnly
    public static bool TryStringToDate(string s, out DateOnly d)
        => DateOnly.TryParseExact(s, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out d);

    public Task InitializeAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Directory.CreateDirectory(_directory);
        return Task.CompletedTask;
    }

    public async Task SaveAsync(IReadOnlyList<FlowSnapshot> flows)
    {
        ArgumentNullException.ThrowIfNull(flows);
        if (flows.Count == 0) return;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            foreach (var group in flows.GroupBy(GetFlowDate))
            {
                var connection = await GetConnectionAsync(group.Key, createIfMissing: true).ConfigureAwait(false);
                await SaveGroupAsync(connection!, group).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyDictionary<LinkCategory, long>> GetCategoryTotalsAsync(DateOnly date)
    {
        var totals = new Dictionary<LinkCategory, long>();

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var connection = await GetConnectionAsync(date, createIfMissing: false).ConfigureAwait(false);
            if (connection is null) return totals;

            await AddCategoryTotalsAsync(connection, totals).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        return totals;
    }

    public async Task<IReadOnlyDictionary<LinkCategory, long>> GetTotalCategoryTotalsAsync()
    {
        var totals = new Dictionary<LinkCategory, long>();

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            foreach (var date in GetAvailableDates())
            {
                var connection = await GetConnectionAsync(date, createIfMissing: false).ConfigureAwait(false);
                if (connection is not null) await AddCategoryTotalsAsync(connection, totals).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }

        return totals;
    }

    public async Task<IReadOnlyList<FlowSnapshot>> QueryFlowsAsync(DateOnly date)
    {
        var result = new List<FlowSnapshot>();

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var connection = await GetConnectionAsync(date, createIfMissing: false).ConfigureAwait(false);
            if (connection is null) return result;

            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT pid, protocol, local_address, local_port, remote_address, remote_port,
                       conn_id, category, process_name, bytes_in, bytes_out, packets_in, packets_out,
                       first_seen, last_seen, closed_at
                FROM flows
                ORDER BY last_seen DESC;
                """;

            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                var key = new FlowKey(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.GetString(4),
                    reader.GetInt32(5),
                    unchecked((ulong)reader.GetInt64(6)));

                result.Add(new FlowSnapshot(
                    key,
                    (LinkCategory)reader.GetInt32(7),
                    reader.GetString(8),
                    reader.GetInt64(9),
                    reader.GetInt64(10),
                    reader.GetInt64(11),
                    reader.GetInt64(12),
                    ParseTimestamp(reader.GetString(13)),
                    ParseTimestamp(reader.GetString(14)),
                    reader.IsDBNull(15) ? null : ParseTimestamp(reader.GetString(15))));
            }
        }
        finally
        {
            _gate.Release();
        }

        return result;
    }

    #region 【新增：导出全部历史记录，遍历所有分库，和QueryFlowsAsync签名对齐】
    /// <summary>
    /// 查询全部日期库里面所有流量记录，统一按last_seen倒序返回
    /// </summary>
    public async Task<IReadOnlyList<FlowSnapshot>> QueryAllAsync()
    {
        var all = new List<FlowSnapshot>();

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var dates = GetAvailableDates();
            foreach (var date in dates)
            {
                var connection = await GetConnectionAsync(date, createIfMissing: false).ConfigureAwait(false);
                if (connection is null) continue;

                await using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT pid, protocol, local_address, local_port, remote_address, remote_port,
                           conn_id, category, process_name, bytes_in, bytes_out, packets_in, packets_out,
                           first_seen, last_seen, closed_at
                    FROM flows
                    ORDER BY last_seen DESC;
                    """;

                await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
                while (await reader.ReadAsync().ConfigureAwait(false))
                {
                    var key = new FlowKey(
                        reader.GetInt32(0),
                        reader.GetString(1),
                        reader.GetString(2),
                        reader.GetInt32(3),
                        reader.GetString(4),
                        reader.GetInt32(5),
                        unchecked((ulong)reader.GetInt64(6)));

                    var snap = new FlowSnapshot(
                        key,
                        (LinkCategory)reader.GetInt32(7),
                        reader.GetString(8),
                        reader.GetInt64(9),
                        reader.GetInt64(10),
                        reader.GetInt64(11),
                        reader.GetInt64(12),
                        ParseTimestamp(reader.GetString(13)),
                        ParseTimestamp(reader.GetString(14)),
                        reader.IsDBNull(15) ? null : ParseTimestamp(reader.GetString(15)));
                    all.Add(snap);
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        // 全部记录统一按最后时间倒序
        return all.OrderByDescending(x => x.LastSeen).ToList();
    }
    #endregion

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _disposed = true;

            foreach (var connection in _connections.Values)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }

            _connections.Clear();
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private async Task<SqliteConnection?> GetConnectionAsync(DateOnly date, bool createIfMissing)
    {
        if (_connections.TryGetValue(date, out var existing)) return existing;

        var path = GetDatabasePath(date);
        if (!createIfMissing && !File.Exists(path)) return null;

        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private
        }.ToString());

        await connection.OpenAsync().ConfigureAwait(false);
        await ExecuteAsync(connection, "PRAGMA journal_mode=WAL;").ConfigureAwait(false);
        await ExecuteAsync(connection, "PRAGMA synchronous=NORMAL;").ConfigureAwait(false);
        await ExecuteAsync(connection, "PRAGMA busy_timeout=3000;").ConfigureAwait(false);
        if (createIfMissing) await ExecuteAsync(connection, CreateTableSql).ConfigureAwait(false);

        _connections[date] = connection;
        return connection;
    }

    private static async Task SaveGroupAsync(SqliteConnection connection, IEnumerable<FlowSnapshot> flows)
    {
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO flows (
                pid, protocol, local_address, local_port, remote_address, remote_port, conn_id,
                category, process_name, bytes_in, bytes_out, packets_in, packets_out,
                first_seen, last_seen, closed_at)
            VALUES (
                $pid, $protocol, $local_address, $local_port, $remote_address, $remote_port, $conn_id,
                $category, $process_name, $bytes_in, $bytes_out, $packets_in, $packets_out,
                $first_seen, $last_seen, $closed_at);
            """;

        var pid = command.Parameters.Add("$pid", SqliteType.Integer);
        var protocol = command.Parameters.Add("$protocol", SqliteType.Text);
        var localAddress = command.Parameters.Add("$local_address", SqliteType.Text);
        var localPort = command.Parameters.Add("$local_port", SqliteType.Integer);
        var remoteAddress = command.Parameters.Add("$remote_address", SqliteType.Text);
        var remotePort = command.Parameters.Add("$remote_port", SqliteType.Integer);
        var connId = command.Parameters.Add("$conn_id", SqliteType.Integer);
        var category = command.Parameters.Add("$category", SqliteType.Integer);
        var processName = command.Parameters.Add("$process_name", SqliteType.Text);
        var bytesIn = command.Parameters.Add("$bytes_in", SqliteType.Integer);
        var bytesOut = command.Parameters.Add("$bytes_out", SqliteType.Integer);
        var packetsIn = command.Parameters.Add("$packets_in", SqliteType.Integer);
        var packetsOut = command.Parameters.Add("$packets_out", SqliteType.Integer);
        var firstSeen = command.Parameters.Add("$first_seen", SqliteType.Text);
        var lastSeen = command.Parameters.Add("$last_seen", SqliteType.Text);
        var closedAt = command.Parameters.Add("$closed_at", SqliteType.Text);

        foreach (var flow in flows)
        {
            pid.Value = flow.Key.Pid;
            protocol.Value = flow.Key.Protocol;
            localAddress.Value = flow.Key.LocalAddress;
            localPort.Value = flow.Key.LocalPort;
            remoteAddress.Value = flow.Key.RemoteAddress;
            remotePort.Value = flow.Key.RemotePort;
            connId.Value = unchecked((long)flow.Key.ConnId);
            category.Value = (int)flow.Category;
            processName.Value = flow.ProcessName;
            bytesIn.Value = flow.BytesIn;
            bytesOut.Value = flow.BytesOut;
            packetsIn.Value = flow.PacketsIn;
            packetsOut.Value = flow.PacketsOut;
            firstSeen.Value = flow.FirstSeen.ToString("O");
            lastSeen.Value = flow.LastSeen.ToString("O");
            closedAt.Value = (flow.ClosedAt ?? flow.LastSeen).ToString("O");

            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        await transaction.CommitAsync().ConfigureAwait(false);
    }

    private static async Task AddCategoryTotalsAsync(
        SqliteConnection connection,
        Dictionary<LinkCategory, long> totals)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT category, COALESCE(SUM(bytes_in + bytes_out), 0) FROM flows GROUP BY category;";
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);

        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            var category = (LinkCategory)reader.GetInt32(0);
            totals.TryGetValue(category, out var current);
            totals[category] = current + reader.GetInt64(1);
        }
    }

    private static DateOnly GetFlowDate(FlowSnapshot flow)
        => DateOnly.FromDateTime((flow.ClosedAt ?? flow.LastSeen).ToLocalTime().DateTime);

    private static DateTimeOffset ParseTimestamp(string value)
        => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static async Task ExecuteAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }
}
