global using System.Diagnostics.CodeAnalysis;

global using MapSync.Data;
global using MapSync.Patches;
global using MapSync.Tools;

global using Vintagestory.API.Client;
global using Vintagestory.API.Common;
global using Vintagestory.API.Config;
global using Vintagestory.API.MathTools;
global using Vintagestory.API.Server;
global using Vintagestory.API.Util;
global using Vintagestory.GameContent;

global using Hash = byte[];
global using MapPieces = System.Collections.Generic.Dictionary<
    Vintagestory.API.MathTools.FastVec2i,
    Vintagestory.GameContent.MapPieceDB
>;
global using CompressedMapPieces = System.Collections.Generic.Dictionary<ulong, byte[]>;
