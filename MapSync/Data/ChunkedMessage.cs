using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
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
    public int RawSize { get; set; }
    /// <summary>
    /// The size of the compressed data.
    /// </summary>
    /// <remarks>
    /// If this message wasn't compressed then this will be identical to <see cref="RawSize" />.
    /// </remarks>
    [ProtoMember(5)]
    public int TransmitSize { get; set; }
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

public static class ChunkedMessage
{
    public static bool TryIntoChunks<T>(
        T message,
        [NotNullWhen(true)] out ChunkedMessageHeader<T>? header,
        [NotNullWhen(true)] out ChunkedMessage<T>[]? chunks,
        [NotNullWhen(false)] out string? error,
        out double dataSavingRate,
        bool compression = false
    )
    {
        var data = SerializerUtil.Serialize(message);
        var rawSize = data.Length;
        var transmitSize = rawSize;
        dataSavingRate = 0;
        if (compression)
        {
            try
            {
                using var outputStream = new MemoryStream();
                using var deflateStream = new DeflateStream(outputStream, CompressionMode.Compress);
                deflateStream.Write(data);
                deflateStream.Close();
                data = outputStream.ToArray();

                transmitSize = data.Length;
                dataSavingRate = Extensions.DateSavingRate(compressed: transmitSize, uncompressed: rawSize);
            }
            catch (Exception ex)
            {
                header = null;
                chunks = null;
                error = $"Failed to compress data: {ex}";
                return false;
            }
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
            RawSize = rawSize,
            TransmitSize = transmitSize,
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

        // It's best not to rely on the received sizes since we might not be able to trust them.
        var data = new byte[cnks.Sum(c => c.Data.Length)];
        int offset = 0;
        foreach (var ch in cnks)
        {
            Buffer.BlockCopy(ch.Data, 0, data, offset, ch.Data.Length);
            offset += ch.Data.Length;
        }

        if (header.Compressed)
        {
            try
            {
                using var inputStream = new MemoryStream(data);
                using var deflateStream = new DeflateStream(inputStream, CompressionMode.Decompress);
                using var outputStream = new MemoryStream();
                deflateStream.CopyTo(outputStream);
                deflateStream.Close();
                data = outputStream.ToArray();
            }
            catch (Exception ex)
            {
                message = null;
                error = $"Failed to decompress data for {header.Id}: {ex}";
                return false;
            }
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
