using System.IO.Compression;
using GeoTime.Core.Engines;
using GeoTime.Core.Models;

namespace GeoTime.Core.Kernel;

/// <summary>
/// Compact binary form of all stratigraphic columns, for snapshots. Cells are split into blocks
/// that are packed and compressed in parallel; fields still at their default are left out.
/// </summary>
internal static class StratigraphyCodec
{
    private const int CellsPerBlock = 4096;

    [Flags]
    private enum Has : byte
    {
        Unconformity = 1, IsGlobal = 2, Dip = 4, Horizon = 8, Formation = 16, Chemistry = 32, EventId = 64,
    }

    public static void Write(BinaryWriter w, StratigraphyStack stack, int cellCount)
    {
        var blocks = new byte[BlockCount(cellCount)][];
        Parallel.For(0, blocks.Length, b => blocks[b] = PackBlock(stack, b * CellsPerBlock, BlockEnd(b, cellCount)));
        foreach (var block in blocks)
        {
            w.Write(block.Length);
            w.Write(block);
        }
    }

    public static List<StratigraphicLayer>?[] Read(BinaryReader r, int cellCount)
    {
        var blocks = new byte[BlockCount(cellCount)][];
        for (var b = 0; b < blocks.Length; b++)
        {
            var length = r.ReadInt32();
            blocks[b] = r.ReadBytes(length);
            if (blocks[b].Length != length) throw new EndOfStreamException("Snapshot is truncated.");
        }
        var columns = new List<StratigraphicLayer>?[cellCount];
        Parallel.For(0, blocks.Length, b => UnpackBlock(blocks[b], columns, b * CellsPerBlock, BlockEnd(b, cellCount)));
        return columns;
    }

    private static int BlockCount(int cellCount) => (cellCount + CellsPerBlock - 1) / CellsPerBlock;
    private static int BlockEnd(int block, int cellCount) => Math.Min((block + 1) * CellsPerBlock, cellCount);

    private static byte[] PackBlock(StratigraphyStack stack, int start, int end)
    {
        // Pack in memory first: the compressor is very slow when fed a few bytes at a time.
        using var raw = new MemoryStream();
        using var w = new BinaryWriter(raw);
        var ids = new Dictionary<string, int>();
        for (var i = start; i < end; i++)
        {
            var layers = stack.GetLayers(i);
            w.Write((byte)layers.Count);
            foreach (var l in layers) WriteLayer(w, ids, l);
        }

        using var packed = new MemoryStream();
        using (var deflate = new DeflateStream(packed, CompressionLevel.Fastest, leaveOpen: true))
            deflate.Write(raw.GetBuffer(), 0, (int)raw.Length);
        return packed.ToArray();
    }

    private static void UnpackBlock(byte[] block, List<StratigraphicLayer>?[] columns, int start, int end)
    {
        using var raw = new MemoryStream();
        using (var deflate = new DeflateStream(new MemoryStream(block), CompressionMode.Decompress))
            deflate.CopyTo(raw);
        raw.Position = 0;
        using var r = new BinaryReader(raw);
        var ids = new List<string>();
        for (var i = start; i < end; i++)
        {
            int count = r.ReadByte();
            if (count == 0) continue;
            var column = new List<StratigraphicLayer>(count);
            for (var k = 0; k < count; k++) column.Add(ReadLayer(r, ids));
            columns[i] = column;
        }
    }

    private static void WriteLayer(BinaryWriter w, Dictionary<string, int> ids, StratigraphicLayer l)
    {
        Has has = 0;
        if (l.Unconformity) has |= Has.Unconformity;
        if (l.IsGlobal) has |= Has.IsGlobal;
        if (l.DipAngle != 0 || l.DipDirection != 0) has |= Has.Dip;
        if (l.SoilHorizon != default) has |= Has.Horizon;
        if (l.FormationName != 0) has |= Has.Formation;
        if (l.IsotopeAnomaly != 0 || l.OrganicCarbonFraction != 0 || l.SootConcentrationPpm != 0) has |= Has.Chemistry;
        if (l.EventId != null) has |= Has.EventId;

        w.Write((byte)has);
        w.Write((byte)l.RockType);
        w.Write((byte)l.Deformation);
        w.Write((byte)l.EventType);
        w.Write(l.AgeDeposited);
        w.Write(l.Thickness);
        if (has.HasFlag(Has.Dip)) { w.Write(l.DipAngle); w.Write(l.DipDirection); }
        if (has.HasFlag(Has.Horizon)) w.Write((byte)l.SoilHorizon);
        if (has.HasFlag(Has.Formation)) w.Write(l.FormationName);
        if (has.HasFlag(Has.Chemistry))
        {
            w.Write(l.IsotopeAnomaly);
            w.Write(l.OrganicCarbonFraction);
            w.Write(l.SootConcentrationPpm);
        }
        if (!has.HasFlag(Has.EventId)) return;

        // Event ids repeat across most cells, so each distinct one is written once and then by number.
        if (ids.TryGetValue(l.EventId!, out var n)) { w.Write(n); return; }
        w.Write(ids.Count);
        w.Write(l.EventId!);
        ids[l.EventId!] = ids.Count;
    }

    private static StratigraphicLayer ReadLayer(BinaryReader r, List<string> ids)
    {
        var has = (Has)r.ReadByte();
        var l = new StratigraphicLayer
        {
            Unconformity = has.HasFlag(Has.Unconformity),
            IsGlobal = has.HasFlag(Has.IsGlobal),
            RockType = (RockType)r.ReadByte(),
            Deformation = (DeformationType)r.ReadByte(),
            EventType = (LayerEventType)r.ReadByte(),
            AgeDeposited = r.ReadDouble(),
            Thickness = r.ReadDouble(),
        };
        if (has.HasFlag(Has.Dip)) { l.DipAngle = r.ReadDouble(); l.DipDirection = r.ReadDouble(); }
        if (has.HasFlag(Has.Horizon)) l.SoilHorizon = (SoilOrder)r.ReadByte();
        if (has.HasFlag(Has.Formation)) l.FormationName = r.ReadInt32();
        if (has.HasFlag(Has.Chemistry))
        {
            l.IsotopeAnomaly = r.ReadSingle();
            l.OrganicCarbonFraction = r.ReadSingle();
            l.SootConcentrationPpm = r.ReadSingle();
        }
        if (!has.HasFlag(Has.EventId)) return l;

        var n = r.ReadInt32();
        if (n == ids.Count) ids.Add(r.ReadString());
        l.EventId = ids[n];
        return l;
    }
}
