using System.IO.Compression;
using System.Runtime.CompilerServices;

using Microsoft.Data.Sqlite;

namespace MapSync;

public static partial class Extensions
{
    extension(string value)
    {
        public string AppendPath(params string[] path)
            => Path.Join([value, .. path]);
    }

    public const int DataSizeStep = 1024;
    private static readonly string[] Suffixes = ["B", "KiB", "MiB", "GiB", "TiB"];
    extension(double value)
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsZero(double epsilon = double.Epsilon)
            => Math.Abs(value) < epsilon;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsEqualTo(double other, double epsilon = double.Epsilon)
            => Math.Abs(value - other) < epsilon;

        public string ToSizeFormat()
        {
            var size = value;
            var suffix = Suffixes[0];
            foreach (var suf in Suffixes)
            {
                if (size < DataSizeStep)
                {
                    suffix = suf;
                    break;
                }
                size /= DataSizeStep;
            }

            return $"{size:N1} {suffix}";
        }
    }

    public static double DateSavingRate(double compressed, double uncompressed)
        => !uncompressed.IsZero() ? Math.Abs(1.0 - (compressed / uncompressed)) : 0.0;

    extension(float value)
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsZero(float epsilon = float.Epsilon)
            => Math.Abs(value) < epsilon;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsEqualTo(float other, float epsilon = float.Epsilon)
            => Math.Abs(value - other) < epsilon;

        public string ToSizeFormat() => ToSizeFormat((double)value);
    }

    extension(decimal value)
    {
        public string ToSizeFormat() => ToSizeFormat((double)value);
    }

    extension(int value)
    {
        public string ToSizeFormat() => ToSizeFormat((double)value);
    }

    extension(long value)
    {
        public string ToSizeFormat() => ToSizeFormat((double)value);
    }

    extension(ulong value)
    {
        public string ToSizeFormat() => ToSizeFormat((double)value);

        public FastVec2i ToFastVec2i()
        {
            // Shamelessly stolen from K's Cartography Table
            // https://github.com/kaisentlaia/KsCartographyTable/blob/ed7a028a51687cfe7d1d5293bdd68e3960f3400c/KsCartographyTable/src/GameContent/Systems/WorldMap/ChunkLayer/ServerMapDB.cs#L208-L222
            int x = (int)(value & 0x7FFFFFF);           // Lower 27 bits
            int z = (int)((value >> 27) & 0x7FFFFFF);   // Upper 27 bits

            // Sign extend for negative values (27-bit to 32-bit)
            if ((x & 0x4000000) != 0)  // If bit 26 is set (negative)
                x |= unchecked((int)0xF8000000);  // Set upper bits to 1

            if ((z & 0x4000000) != 0)  // If bit 26 is set (negative)
                z |= unchecked((int)0xF8000000);  // Set upper bits to 1

            return new FastVec2i(x, z);

        }
    }

    extension<TKey, TValue>(IDictionary<TKey, TValue> dict)
    {
        public TValue GetValueOrAdd(TKey key, TValue defaultValue)
        {
            if (dict.TryGetValue(key, out var value)) return value;
            value = defaultValue;
            dict.Add(key, value);
            return value;
        }
    }

    extension(SqliteDataReader reader)
    {
        public T GetFieldValue<T>(string column)
            => reader.GetFieldValue<T>(reader.GetOrdinal(column));
    }

    extension(byte[] bytes)
    {
        public byte[] Compress() => bytes.Compress(out var _);
        public byte[] Compress(out double dataSavingRate)
        {
            using var outputStream = new MemoryStream();
            using var deflateStream = new DeflateStream(outputStream, CompressionMode.Compress);
            deflateStream.Write(bytes);
            deflateStream.Flush();
            var compressed = outputStream.ToArray();
            dataSavingRate = DateSavingRate(compressed: compressed.Length, uncompressed: bytes.Length);
            return compressed;
        }

        public byte[] Decompress() => bytes.Decompress(out var _);
        public byte[] Decompress(out double dataSavingRate)
        {
            using var inputStream = new MemoryStream(bytes);
            using var outputStream = new MemoryStream();
            using var deflateStream = new DeflateStream(inputStream, CompressionMode.Decompress);
            deflateStream.CopyTo(outputStream);
            var decompressed = outputStream.ToArray();
            dataSavingRate = DateSavingRate(compressed: bytes.Length, uncompressed: decompressed.Length);
            return decompressed;
        }
    }

    // Derived from https://github.com/dotnet/runtime/issues/103509
    extension(SemaphoreSlim semaphore)
    {
        public Task<SemaphoreSlimScope> EnterScopeAsync()
            => semaphore.WaitAsync().ContinueWith((_) => new SemaphoreSlimScope(semaphore));
    }

    public readonly struct SemaphoreSlimScope(SemaphoreSlim semaphore) : IDisposable
    {
        public void Dispose()
        {
            semaphore.Release();
        }
    }
}
