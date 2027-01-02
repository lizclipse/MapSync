using System.Security.Cryptography;

using Microsoft.Data.Sqlite;

namespace MapSync;

public class ServerMapDb(ILogger logger) : SQLiteDBConnection(logger)
{
    public override string DBTypeCode => "server worldmap database";

    private readonly CompositeDisposable _disposables = [];
    private readonly SemaphoreSlim _lock = new(1, 1);
    private SqliteCommand _cmdListPositions = null!;
    private SqliteCommand _cmdListPositionsSince = null!;
    private SqliteCommand _cmdGetPiece = null!;
    private SqliteCommand _cmdUpsert = null!;

    public override void OnOpened()
    {
        base.OnOpened();

        this._cmdListPositions = new()
        {
            Connection = this.sqliteConn,
            CommandTimeout = this.sqliteConn.DefaultTimeout,
            CommandText = $"""
                SELECT {ColumnPosition} FROM {TableMapPieces}
            """,
        };
        this._cmdListPositions.Prepare();
        this._disposables.Add(this._cmdListPositions);

        this._cmdListPositionsSince = new()
        {
            Connection = this.sqliteConn,
            CommandTimeout = this.sqliteConn.DefaultTimeout,
            CommandText = $"""
                SELECT {ColumnPosition} FROM {TableMapPieces}
                WHERE {ColumnLastUpdated} > {ParamLastUpdated}
            """,
            Parameters = {
                { ParamLastUpdated, SqliteType.Integer, 8 },
            }
        };
        this._cmdListPositionsSince.Prepare();
        this._disposables.Add(this._cmdListPositionsSince);

        this._cmdGetPiece = new()
        {
            Connection = this.sqliteConn,
            CommandTimeout = this.sqliteConn.DefaultTimeout,
            CommandText = $"""
                SELECT {ColumnData} FROM {TableMapPieces}
                WHERE {ColumnPosition} == {ParamPosition}
                    AND ({ParamHash} IS NULL OR {ColumnHash} != {ParamHash})
            """,
            Parameters = {
                { ParamPosition, SqliteType.Integer, 8 },
                { ParamHash, SqliteType.Blob, 16 },
            }
        };
        this._cmdGetPiece.Parameters[ParamHash].IsNullable = true;
        this._cmdGetPiece.Prepare();
        this._disposables.Add(this._cmdGetPiece);

        this._cmdUpsert = new()
        {
            Connection = this.sqliteConn,
            CommandTimeout = this.sqliteConn.DefaultTimeout,
            CommandText = $"""
                INSERT INTO {TableMapPieces}
                    ({ColumnPosition}, {ColumnData}, {ColumnHash}, {ColumnSourcePlayerUid}, {ColumnLastUpdated})
                VALUES
                    ({ParamPosition}, {ParamData}, {ParamHash}, {ParamSourcePlayerUid}, {ParamLastUpdated})
                ON CONFLICT({ColumnPosition}) DO UPDATE SET
                    {ColumnData} = {ParamData},
                    {ColumnHash} = {ParamHash},
                    {ColumnSourcePlayerUid} = {ParamSourcePlayerUid},
                    {ColumnLastUpdated} = {ParamLastUpdated}
                WHERE {ColumnHash} != {ParamHash}
            """,
            Parameters = {
                { ParamPosition, SqliteType.Integer, 8 },
                { ParamData, SqliteType.Blob },
                { ParamHash, SqliteType.Blob, 16 },
                { ParamSourcePlayerUid, SqliteType.Text },
                { ParamLastUpdated, SqliteType.Integer, 8 },
            }
        };
        this._cmdUpsert.Prepare();
        this._disposables.Add(this._cmdUpsert);
    }

    protected override void CreateTablesIfNotExists(SqliteConnection conn)
    {
        base.CreateTablesIfNotExists(conn);

        using SqliteCommand c = conn.CreateCommand();
        c.CommandText = $"""
            CREATE TABLE IF NOT EXISTS {TableMapPieces}
            (
                {ColumnPosition} INTEGER PRIMARY KEY NOT NULL,
                {ColumnData} BLOB NOT NULL,
                {ColumnHash} BLOB NOT NULL,
                {ColumnSourcePlayerUid} TEXT NOT NULL,
                {ColumnLastUpdated} INTEGER NOT NULL
            );
        """;
        c.ExecuteNonQuery();
    }

    public async Task<HashSet<ulong>> ListMapPiecePositionsAsync(long? updatedAfter = null)
    {
        var pos = new HashSet<ulong>();

        SqliteCommand cmd;
        if (updatedAfter is long timestamp)
        {
            cmd = this._cmdListPositionsSince;
            cmd.Parameters[ParamLastUpdated].Value = timestamp;
        }
        else cmd = this._cmdListPositions;

        using var reader = await cmd.ExecuteReaderAsync();
        while (reader.Read())
        {
            pos.Add(reader.GetFieldValue<ulong>(ColumnPosition));
        }

        return pos;
    }

    public async Task<byte[]?> GetMapPieceAsync(ulong position, Hash? hash = null)
    {
        using var _ = await this._lock.EnterScopeAsync();
        return await this.getMapPieceAsync(position, hash);
    }

    public Task<CompressedMapPieces> GetMapPiecesAsync(IEnumerable<ulong> positions)
        => this.GetMapPiecesAsync(positions, []);

    public Task<CompressedMapPieces> GetMapPiecesAsync(IEnumerable<KeyValuePair<ulong, Hash>> refreshPositions)
        => this.GetMapPiecesAsync([], refreshPositions);

    public Task<CompressedMapPieces> GetMapPiecesAsync(
        IEnumerable<ulong> positions,
        IEnumerable<KeyValuePair<ulong, Hash>> refreshPositions
    ) => this.getMapPiecesAsync(
        positions
            .Select(pos => KeyValuePair.Create<ulong, Hash?>(pos, null))
            .Concat(refreshPositions.Cast<KeyValuePair<ulong, Hash?>>())
        );

    private async Task<CompressedMapPieces> getMapPiecesAsync(IEnumerable<KeyValuePair<ulong, Hash?>> positions)
    {
        using var _ = await this._lock.EnterScopeAsync();
        var pieces = new CompressedMapPieces();
        if (positions is ICollection<ulong> poss) pieces.EnsureCapacity(poss.Count);

        foreach (var (pos, hash) in positions)
        {
            var piece = await this.getMapPieceAsync(pos, hash);
            if (piece is not null) pieces.Add(pos, piece);
        }

        return pieces;
    }

    private async Task<byte[]?> getMapPieceAsync(ulong position, Hash? hash = null)
    {
        this._cmdGetPiece.Parameters[ParamPosition].Value = position;
        this._cmdGetPiece.Parameters[ParamHash].Value = hash ?? (object)DBNull.Value;

        using var reader = await this._cmdGetPiece.ExecuteReaderAsync();
        return reader.Read()
            ? reader.GetFieldValue<byte[]>(ColumnData)
            : null;
    }

    public async Task<HashSet<ulong>> SetMapPiecesAsync(CompressedMapPieces mapPieces, string sourcePlayerUid)
    {
        using var _ = await this._lock.EnterScopeAsync();
        using var trans = this.sqliteConn.BeginTransaction();
        this._cmdUpsert.Transaction = trans;

        var updated = new HashSet<ulong>();
        foreach (var (pos, piece) in mapPieces)
        {
            this._cmdUpsert.Parameters[ParamPosition].Value = pos;
            this._cmdUpsert.Parameters[ParamData].Value = piece;
            this._cmdUpsert.Parameters[ParamHash].Value = MD5.HashData(piece);
            this._cmdUpsert.Parameters[ParamSourcePlayerUid].Value = sourcePlayerUid;
            this._cmdUpsert.Parameters[ParamLastUpdated].Value = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            var changes = await this._cmdUpsert.ExecuteNonQueryAsync();
            if (changes > 0) updated.Add(pos);
        }

        trans.Commit();

        return updated;
    }

    public override void Close()
    {
        this._disposables.Dispose();
        base.Close();
    }

    public override void Dispose()
    {
        this.Close();
        base.Dispose();
    }

    private static readonly string TableMapPieces = "map_pieces";

    private static readonly string ColumnPosition = "position";
    private static readonly string ParamPosition = $"@{ColumnPosition}";

    private static readonly string ColumnData = "data";
    private static readonly string ParamData = $"@{ColumnData}";

    private static readonly string ColumnHash = "hash";
    private static readonly string ParamHash = $"@{ColumnHash}";

    private static readonly string ColumnSourcePlayerUid = "sourcePlayerUid";
    private static readonly string ParamSourcePlayerUid = $"@{ColumnSourcePlayerUid}";

    private static readonly string ColumnLastUpdated = "lastUpdated";
    private static readonly string ParamLastUpdated = $"@{ColumnLastUpdated}";
}
