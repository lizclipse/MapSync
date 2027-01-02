using System.Reflection;
using System.Security.Cryptography;

using Microsoft.Data.Sqlite;

namespace MapSync;

public class ClientMapDb : IDisposable
{
    public MapDB Underlying { get; }

    private readonly CompositeDisposable _disposables = [];
    private readonly SqliteConnection _conn;
    private readonly SqliteCommand _cmdListPositions;
    private readonly SqliteCommand _cmdGetPiece;
    private readonly SqliteCommand _cmdSetPiece;

    public static bool TryGetMapDb(ICoreAPI api, [NotNullWhen(true)] out MapDB? mapDb)
    {
        var worldMapManager = api.ModLoader.GetModSystem<WorldMapManager>();
        var chunkMapLayer = worldMapManager?.MapLayers.OfType<ChunkMapLayer>().FirstOrDefault();
        var mapDbField = typeof(ChunkMapLayer).GetField(
            MapDBFieldName,
            BindingFlags.NonPublic | BindingFlags.Instance
        );
        mapDb = mapDbField?.GetValue(chunkMapLayer) as MapDB;
        return mapDb is not null;
    }

    public ClientMapDb(MapDB mapDb)
    {
        this.Underlying = mapDb;
        MapDbSetMapPiecesPatch.ReplacementWhitelist.Add(mapDb);
        this._disposables.Add(() => MapDbSetMapPiecesPatch.ReplacementWhitelist.Remove(mapDb));

        var connField = typeof(MapDB).GetField(
            MapConnFieldName,
            BindingFlags.NonPublic | BindingFlags.Instance
        );
        this._conn = connField?.GetValue(this.Underlying) as SqliteConnection
            ?? throw new MissingFieldException(nameof(MapDB), MapConnFieldName);

        this._cmdListPositions = new()
        {
            Connection = this._conn,
            CommandTimeout = this._conn.DefaultTimeout,
            CommandText = $"""
                SELECT {ColumnPosition} FROM {TableMapPiece}
            """,
        };
        this._cmdListPositions.Prepare();
        this._disposables.Add(this._cmdListPositions);

        this._cmdGetPiece = new()
        {
            Connection = this._conn,
            CommandTimeout = this._conn.DefaultTimeout,
            CommandText = $"""
                SELECT {ColumnData} FROM {TableMapPiece}
                WHERE {ColumnPosition} == {ParamPosition}
            """,
            Parameters = {
                { ParamPosition, SqliteType.Integer, 8 }
            }
        };
        this._cmdGetPiece.Prepare();
        this._disposables.Add(this._cmdGetPiece);

        this._cmdSetPiece = new()
        {
            Connection = this._conn,
            CommandTimeout = this._conn.DefaultTimeout,
            CommandText = $"""
                INSERT OR REPLACE INTO mappiece
                    ({ColumnPosition}, {ColumnData})
                VALUES
                    ({ParamPosition}, {ParamData})
            """,
            Parameters = {
                { ParamPosition, SqliteType.Integer, 8 },
                { ParamData, SqliteType.Blob }
            }
        };
        this._cmdSetPiece.Prepare();
        this._disposables.Add(this._cmdSetPiece);
    }

    public HashSet<ulong> ListMapPiecePositions()
    {
        using var _ = MapDbThreadLockPatch.ThreadLock.EnterScope();
        var pos = new HashSet<ulong>();

        using var reader = this._cmdListPositions.ExecuteReader();

        while (reader.Read())
        {
            pos.Add(reader.GetFieldValue<ulong>(ColumnPosition));
        }

        return pos;
    }

    public Hash? GetMapPieceHash(ulong position)
    {
        using var _ = MapDbThreadLockPatch.ThreadLock.EnterScope();
        return this.getMapPieceHash(position);
    }

    public Dictionary<ulong, Hash> GetMapPieceHashes(IEnumerable<ulong> positions)
    {
        using var _ = MapDbThreadLockPatch.ThreadLock.EnterScope();
        var hashes = new Dictionary<ulong, Hash>();
        if (positions is ICollection<ulong> poss) hashes.EnsureCapacity(poss.Count);

        foreach (var pos in positions)
        {
            var hash = this.getMapPieceHash(pos);
            if (hash is not null) hashes.Add(pos, hash);
        }

        return hashes;
    }

    private Hash? getMapPieceHash(ulong position)
    {
        this._cmdGetPiece.Parameters[ParamPosition].Value = position;
        using var reader = this._cmdGetPiece.ExecuteReader();
        return reader.Read()
            ? MD5.HashData(reader.GetFieldValue<Hash>(ColumnData).Compress())
            : null;
    }

    public void SetCompressedMapPieces(CompressedMapPieces pieces)
    {
        using var _ = MapDbThreadLockPatch.ThreadLock.EnterScope();

        // In order to avoid building too much memory pressure this op is done in batches
        foreach (var chunk in pieces.Chunk(500))
        {
            using SqliteTransaction trans = this._conn.BeginTransaction();
            this._cmdSetPiece.Transaction = trans;
            foreach (var (idx, data) in chunk)
            {
                this._cmdSetPiece.Parameters["@pos"].Value = idx;
                this._cmdSetPiece.Parameters["@data"].Value = data.Decompress();
                this._cmdSetPiece.ExecuteNonQuery();
            }

            trans.Commit();
        }
    }

    public void Dispose() => this._disposables.Dispose();

    private static readonly string MapDBFieldName = "mapdb";
    private static readonly string MapConnFieldName = "sqliteConn";

    private static readonly string TableMapPiece = "mappiece";

    private static readonly string ColumnPosition = "position";
    private static readonly string ParamPosition = "@pos";

    private static readonly string ColumnData = "data";
    private static readonly string ParamData = "@data";
}
