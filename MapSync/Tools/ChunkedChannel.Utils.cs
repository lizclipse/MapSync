using System;
using System.Linq;

using MapSync.Data;

using Vintagestory.API.Client;

namespace MapSync.Tools;

public static class ChunkedChannel
{
    public static INetworkChannel RegisterChunkedMessageTypes<T>(this INetworkChannel channel) => channel
            .RegisterMessageType<ChunkedMessageHeader<T>>()
            .RegisterMessageType<ChunkedMessage<T>>();

    public static bool TickOnce(params Func<bool>[] ticks)
    {
        foreach (var tick in ticks.Shuffle())
        {
            if (tick()) return true;
        }
        return false;
    }
}
