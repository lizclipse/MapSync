using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;

using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace MapSync.Integrations;

public class FastMap
{
    public static bool TryGetSystem(ICoreAPI api, [NotNullWhen(true)] out FastMap? fastMap)
    {
        var sys = api.ModLoader.GetModSystem(SysFullName);
        if (sys is null || !api.ModLoader.IsModSystemEnabled(SysFullName))
        {
            fastMap = null;
            return false;
        }

        var importMapPiecesMethod = sys.GetType().GetMethod(
            MethodImportMapPieces,
            BindingFlags.Public | BindingFlags.Instance,
            [typeof(IReadOnlyDictionary<FastVec2i, MapPieceDB>), typeof(string)]
        );
        if (importMapPiecesMethod is null)
        {
            fastMap = null;
            return false;
        }

        fastMap = new FastMap(sys, importMapPiecesMethod);
        return true;
    }

    public static bool TryGetMapDb(ICoreAPI api, [NotNullWhen(true)] out MapDB? mapDb)
    {
        var worldMapManager = api.ModLoader.GetModSystem<WorldMapManager>();
        var layer = worldMapManager?.MapLayers.FirstOrDefault(l => l.GetType().FullName == LayerFullName);
        var mapDbField = layer?.GetType().GetField(
            MapDBFieldName,
            BindingFlags.NonPublic | BindingFlags.Instance
        );
        mapDb = mapDbField?.GetValue(layer) as MapDB;
        return mapDb is not null;
    }

    private readonly ModSystem _sys;
    private readonly MethodInfo _importMapPiecesMethod;

    private FastMap(ModSystem sys, MethodInfo importMapPiecesMethod)
    {
        this._sys = sys;
        this._importMapPiecesMethod = importMapPiecesMethod;
    }

    public FastMapMapPieceImportResult ImportMapPieces(IReadOnlyDictionary<FastVec2i, MapPieceDB> pieces)
    {
        var res = this._importMapPiecesMethod.Invoke(this._sys, [pieces, Source]);
        return tryCastImportResult(res);
    }

    private static FastMapMapPieceImportResult tryCastImportResult(object? val)
    {
        if (val is null) return FastMapMapPieceImportResult.NotHandled;
        try
        {
            return (FastMapMapPieceImportResult)(int)val;
        }
        catch
        {
            return FastMapMapPieceImportResult.NotHandled;
        }
    }

    private static readonly string Namespace = "FastMap";
    private static readonly string SysFullName = $"{Namespace}.FastMapModSystem";
    private static readonly string MapDBFieldName = "mapdb";
    private static readonly string LayerFullName = $"{Namespace}.Map.FastPageMapLayer";
    private static readonly string MethodImportMapPieces = "ImportMapPieces";
    private static readonly string Source = "Map Sync";
}

/// <summary>
/// This is a copy of the enum from Fast Map that we can use to check result values without
/// having to import the entire mod.
/// </summary>
public enum FastMapMapPieceImportResult
{
    NotHandled = 0,
    Imported = 1,
    ImportedWithoutVanillaWriteback = 2
}
