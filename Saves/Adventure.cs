using System.Text;

namespace PokeRedSync;

public enum AdventureRelation { Same, Older, Newer, Diverged, DifferentAdventure }

public static class AdventureDelivery
{
    public static List<AdventureCopy> Plan(IReadOnlyList<AdventureSource> stored, AdventureUser user)
    {
        var owned = (user.Current == null ? Enumerable.Empty<AdventureSource>() : new[] { user.Current }).Concat(user.Kept).Select(x => x.Copy).ToList();
        if (user.Legacy) return new List<AdventureCopy>();
        return stored.GroupBy(x => x.Copy.AdventureId)
            .OrderByDescending(g => g.Key == user.Current?.Copy.AdventureId)
            .ThenByDescending(g => g.Max(x => x.SeenAt))
            .ThenBy(g => g.Key)
            .SelectMany(g => Adventure.Maximal(g.Select(x => x.Copy).ToList())
                .OrderByDescending(c => g.Where(x => x.Copy.Hash == c.Hash).Max(x => x.SeenAt))
                .ThenBy(c => c.Hash))
            .Where(c => !owned.Any(o => o.AdventureId == c.AdventureId && (Adventure.Compare(c, o) is AdventureRelation.Same or AdventureRelation.Older)))
            .Take(7).ToList();
    }
}

public sealed record AdventureCopy(uint AdventureId, uint DeviceId, uint Hash, Dictionary<uint, uint> Vector, string DeviceName, byte Flags, byte[][] Records)
{
    public byte[] SyncData()
    {
        if (AdventureId == 0 || DeviceId == 0 || Vector.Count is < 1 or > 8 || Flags > 1 || DeviceName.Length > 16 || DeviceName.Any(c => c > 127)) throw new InvalidDataException("Invalid adventure copy");
        byte[] name = Encoding.ASCII.GetBytes(DeviceName);
        byte[] data = new byte[28 + 8 * Vector.Count + name.Length];
        "PkSY"u8.CopyTo(data); Pdb.Put16(data, 4, 2); Pdb.Put16(data, 6, (ushort)Vector.Count);
        Pdb.Put32(data, 8, DeviceId); Pdb.Put32(data, 12, Hash); Pdb.Put32(data, 16, AdventureId);
        data[20] = (byte)name.Length; data[21] = Flags;
        int pos = 24;
        foreach (var entry in Vector) { Pdb.Put32(data, pos, entry.Key); Pdb.Put32(data, pos + 4, entry.Value); pos += 8; }
        name.CopyTo(data, pos); Pdb.Put32(data, data.Length - 4, Pdb.Crc(data.AsSpan(0, data.Length - 4)));
        return data;
    }
}

public static class Adventure
{
    public static AdventureCopy? ParseSync(byte[] data, string defaultName, byte[][] records)
    {
        if (data.Length < 24 || !data.AsSpan(0, 4).SequenceEqual("PkSY"u8)) return null;
        int version = Pdb.U16(data, 4), n = Pdb.U16(data, 6);
        if (n is < 1 or > 8 || Pdb.U32(data, 8) == 0) return null;
        int start; uint adventureId; byte flags; string name;
        if (version == 1)
        {
            int tombstones = Pdb.U16(data, 16);
            if (tombstones > 8 || Pdb.U16(data, 18) != 0 || data.Length != 24 + 8 * (n + tombstones)) return null;
            start = 20; adventureId = Pdb.U32(data, 8); flags = 0;
            name = defaultName.Any(c => c > 127) ? "" : defaultName[..Math.Min(16, defaultName.Length)];
        }
        else if (version == 2)
        {
            if (data.Length < 28) return null;
            int length = data[20];
            if (length > 16 || data[21] > 1 || Pdb.U16(data, 22) != 0 || data.Length != 28 + 8 * n + length || Pdb.U32(data, 16) == 0) return null;
            start = 24; adventureId = Pdb.U32(data, 16); flags = data[21];
            var bytes = data.AsSpan(start + 8 * n, length);
            foreach (byte b in bytes) if (b > 127) return null;
            name = Encoding.ASCII.GetString(bytes);
        }
        else return null;
        if (Pdb.U32(data, data.Length - 4) != Pdb.Crc(data.AsSpan(0, data.Length - 4))) return null;
        var vector = new Dictionary<uint, uint>();
        for (int i = 0; i < n; i++) if (!vector.TryAdd(Pdb.U32(data, start + 8 * i), Pdb.U32(data, start + 8 * i + 4))) return null;
        var slots = new byte[4][];
        for (int i = 0; i < 4; i++)
        {
            byte[] b = i < records.Length ? records[i] : Array.Empty<byte>();
            slots[i] = b.Length >= 20 && b.Length <= 32768 && b.AsSpan(0, 4).SequenceEqual("PkRS"u8) && Pdb.U16(b, 4) == 1 && Pdb.U16(b, 6) == (i < 2 ? 0 : 1) && Pdb.U32(b, 12) == b.Length - 20 && Pdb.U32(b, 16) == Pdb.Crc(b, 16) ? b.ToArray() : new byte[4];
        }
        return new(adventureId, Pdb.U32(data, 8), Pdb.U32(data, 12), vector, name, flags, slots);
    }

    public static AdventureCopy? ReadSave(byte[][] records, string defaultName) => records.Length < 5 ? null : ParseSync(records[4], defaultName, records.Take(4).ToArray());

    public static List<AdventureCopy> ReadKeep(byte[][] records, string defaultName)
    {
        var result = new List<AdventureCopy>();
        if (records.Length == 0) return result;
        byte[] h = records[0];
        if (h.Length != 12 || !h.AsSpan(0, 4).SequenceEqual("PkKP"u8) || Pdb.U16(h, 4) != 1 || Pdb.U32(h, 8) != Pdb.Crc(h.AsSpan(0, 8))) return result;
        int count = Pdb.U16(h, 6);
        for (int i = 0; i < count && 5 * i + 5 < records.Length; i++)
        {
            var copy = ParseSync(records[1 + 5 * i], defaultName, records.Skip(2 + 5 * i).Take(4).ToArray());
            if (copy != null) result.Add(copy);
        }
        return result;
    }

    static bool LessOrEqual(AdventureCopy a, AdventureCopy b) => a.Vector.All(x => x.Value <= b.Vector.GetValueOrDefault(x.Key));
    public static AdventureRelation Compare(AdventureCopy a, AdventureCopy b)
    {
        if (a.AdventureId != b.AdventureId) return AdventureRelation.DifferentAdventure;
        if (a.Hash == b.Hash) return AdventureRelation.Same;
        bool ab = LessOrEqual(a, b), ba = LessOrEqual(b, a);
        if (ab) return AdventureRelation.Older;
        if (ba) return AdventureRelation.Newer;
        return AdventureRelation.Diverged;
    }
    public static List<AdventureCopy> Maximal(IReadOnlyList<AdventureCopy> copies)
    {
        if (copies.Count > 0 && copies.Any(x => x.AdventureId != copies[0].AdventureId)) throw new ArgumentException("Different adventures", nameof(copies));
        return copies.Where((x, i) => !copies.Any(y => Compare(x, y) == AdventureRelation.Older) && !copies.Take(i).Any(y => y.Hash == x.Hash && !copies.Any(z => Compare(y, z) == AdventureRelation.Older))).ToList();
    }
    // Slots are in save order (0 to 3); invalid slots are 4 bytes long. Slot 2 wins, otherwise the highest sequence.
    public static byte[]? DisplayRecord(byte[][] records)
    {
        byte[]? best = null;
        for (int i = 0; i < Math.Min(4, records.Length); i++)
        {
            if (records[i].Length < 20) continue;
            if (i == 2) return records[i];
            if (best == null || Pdb.U32(records[i], 8) > Pdb.U32(best, 8)) best = records[i];
        }
        return best;
    }
    public static byte[] Receive(IReadOnlyList<AdventureCopy> copies)
    {
        if (copies.Count > 7) throw new ArgumentOutOfRangeException(nameof(copies));
        var records = new List<byte[]>(); byte[] h = new byte[12];
        "PkRV"u8.CopyTo(h); Pdb.Put16(h, 4, 1); Pdb.Put16(h, 6, (ushort)copies.Count); Pdb.Put32(h, 8, Pdb.Crc(h.AsSpan(0, 8))); records.Add(h);
        foreach (var copy in copies) { if (copy.Records.Length != 4) throw new InvalidDataException("Expected four save records"); records.Add(copy.SyncData()); records.AddRange(copy.Records); }
        return Pdb.Write("PokeRedRecv-PkRd", "recv", records);
    }
}
