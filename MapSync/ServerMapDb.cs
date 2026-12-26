using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Security.Cryptography;

using MapSync.Tools;

using Microsoft.Data.Sqlite;

using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace MapSync;

public class ServerMapDb(ILogger logger) : SQLiteDBConnection(logger)
{
    public override string DBTypeCode => "server worldmap database";

    private readonly CompositeDisposable _disposables = [];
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
                    {ColumnSourcePlayerUid} = {ParamSourcePlayerUid},
                    {ColumnLastUpdated} = {ParamLastUpdated}
                WHERE {ColumnData} != {ParamData}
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

    public HashSet<ulong> ListMapPiecePositions(long? updatedAfter = null)
    {
        var pos = new HashSet<ulong>();

        SqliteCommand cmd;
        if (updatedAfter is long timestamp)
        {
            cmd = this._cmdListPositionsSince;
            cmd.Parameters[ParamLastUpdated].Value = timestamp;
        }
        else cmd = this._cmdListPositions;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            pos.Add(reader.GetFieldValue<ulong>(ColumnPosition));
        }

        return pos;
    }

    public MapPieceDB? GetMapPiece(FastVec2i position, byte[]? hash = null)
        => this.GetMapPiece(position.ToChunkIndex(), hash);

    public MapPieceDB? GetMapPiece(ulong position, byte[]? hash = null)
    {
        this._cmdGetPiece.Parameters[ParamPosition].Value = position;
        this._cmdGetPiece.Parameters[ParamHash].Value = hash ?? (object)DBNull.Value;

        using var reader = this._cmdGetPiece.ExecuteReader();
        return reader.Read()
            ? SerializerUtil.Deserialize<MapPieceDB>(reader.GetFieldValue<byte[]>(ColumnData))
            : null;
    }

    public MapPieces GetMapPieces(IEnumerable<FastVec2i> positions)
        => this.GetMapPieces(positions.Select(p => p.ToChunkIndex()));

    public MapPieces GetMapPieces(IEnumerable<ulong> positions)
        => this.getMapPieces(positions.Select(pos => KeyValuePair.Create<ulong, byte[]?>(pos, null)));

    public MapPieces GetMapPieces(IEnumerable<KeyValuePair<ulong, byte[]>> refreshPositions)
        => this.getMapPieces(refreshPositions.Cast<KeyValuePair<ulong, byte[]?>>());

    private MapPieces getMapPieces(IEnumerable<KeyValuePair<ulong, byte[]?>> positions)
    {
        var pieces = new MapPieces();
        if (positions is ICollection<ulong> poss) pieces.EnsureCapacity(poss.Count);

        foreach (var (pos, hash) in positions)
        {
            var piece = this.GetMapPiece(pos, hash);
            if (piece is not null) pieces.Add(pos.ToFastVec2i(), piece);
        }

        return pieces;
    }

    public HashSet<ulong> SetMapPieces(MapPieces mapPieces, string sourcePlayerUid)
    {

        using var trans = this.sqliteConn.BeginTransaction();
        this._cmdUpsert.Transaction = trans;

        var updated = new HashSet<ulong>();
        foreach (var (pos, piece) in mapPieces)
        {
            var idx = pos.ToChunkIndex();
            var data = SerializerUtil.Serialize(piece);
            this._cmdUpsert.Parameters[ParamPosition].Value = idx;
            this._cmdUpsert.Parameters[ParamData].Value = data;
            this._cmdUpsert.Parameters[ParamHash].Value = MD5.HashData(data);
            this._cmdUpsert.Parameters[ParamSourcePlayerUid].Value = sourcePlayerUid;
            this._cmdUpsert.Parameters[ParamLastUpdated].Value = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            if (this._cmdUpsert.ExecuteNonQuery() > 0) updated.Add(idx);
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
