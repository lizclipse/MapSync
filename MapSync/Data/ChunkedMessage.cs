using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Linq;

using ProtoBuf;

using Vintagestory.API.Util;

namespace MapSync.Data;

[ProtoContract]
public class ChunkedMessageHeader<T>
{
    /// <summary>
    /// The ID of the overall message so that all the chunks can be re-combined later.
    /// </summary>
    [ProtoMember(1)]
    public Guid Id { get; set; }
    /// <summary>
    /// The total number of chunks this message is comprised of.
    /// </summary>
    [ProtoMember(2)]
    public int Total { get; set; }
    /// <summary>
    /// Whether the data in this message has been compressed.
    /// </summary>
    [ProtoMember(3)]
    public bool Compressed { get; set; } = false;
    /// <summary>
    /// The total size of the uncompressed data.
    /// </summary>
    [ProtoMember(4)]
    public int Size { get; set; }

}

[ProtoContract]
public class ChunkedMessage<T> : IComparable<ChunkedMessage<T>>
{
    /// <summary>
    /// The ID of the overall message so that all the chunks can be re-combined later.
    /// </summary>
    [ProtoMember(1)]
    public Guid Id { get; set; }
    /// <summary>
    /// The index of the current chunk.
    /// </summary>
    [ProtoMember(2)]
    public int Index { get; set; }
    /// <summary>
    /// The data of this chunk.
    /// </summary>
    [ProtoMember(3)]
    public byte[] Data { get; set; } = [];

    public int CompareTo(ChunkedMessage<T>? other)
    {
        return this.Index.CompareTo(other?.Index);
    }
}

public static class ChunkedMessageExtensions
{
    public static bool TryIntoChunks<T>(
        this T message,
        [NotNullWhen(true)] out ChunkedMessageHeader<T>? header,
        [NotNullWhen(true)] out ChunkedMessage<T>[]? chunks,
        [NotNullWhen(false)] out string? error,
        bool compression = false
    )
    {
        var data = SerializerUtil.Serialize(message);
        var size = data.Length;
        if (compression)
        {
            var cdata = new byte[BrotliEncoder.GetMaxCompressedLength(data.Length)];
            if (!BrotliEncoder.TryCompress(data, cdata, out var _))
            {
                header = null;
                chunks = null;
                error = "Failed to compress data";
                return false;
            }

            data = cdata;
        }

        var msgId = Guid.CreateVersion7();
        chunks = data
            .Chunk(MaxChunkSize)
            .Select((d, i) => new ChunkedMessage<T>
            {
                Id = msgId,
                Index = i,
                Data = d,
            })
            .ToArray();

        header = new()
        {
            Id = msgId,
            Compressed = compression,
            Total = chunks.Length,
            Size = size,
        };
        error = null;
        return true;
    }

    public static bool TryFromChunks<T>(
        ChunkedMessageHeader<T> header,
        IEnumerable<ChunkedMessage<T>> chunks,
        [NotNullWhen(true)] out T? message,
        [NotNullWhen(false)] out string? error
    ) where T : class
    {
        var cnks = chunks.ToArray();
        cnks.Sort();

        var data = new byte[cnks.Sum(c => c.Data.Length)];
        int offset = 0;
        foreach (var ch in cnks)
        {
            Buffer.BlockCopy(ch.Data, 0, data, offset, ch.Data.Length);
            offset += ch.Data.Length;
        }

        if (header.Compressed)
        {
            var ucdata = new byte[header.Size];
            if (!BrotliDecoder.TryDecompress(data, ucdata, out var _))
            {
                message = null;
                error = $"Failed to decompress data for {header.Id}";
                return false;
            }

            data = ucdata;
        }

        try
        {
            message = SerializerUtil.Deserialize<T>(data);
        }
        catch (Exception ex)
        {
            message = null;
            error = $"Failed to deserialise message {header.Id}: {ex.Message}";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>
    /// The maximum size for each chunk data.
    /// </summary>
    /// <remarks>
    /// This is slightly lower than the actual packet max size (64KiB) to allow for overhead.
    /// </remarks>
    private const int MaxChunkSize = 62 * 1024;
}
