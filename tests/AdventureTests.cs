using PokeRedSync;
using Xunit;

public class AdventureTests
{
    static AdventureCopy Copy(uint hash = 1, uint count = 1, byte flags = 0) => new(9, 1, hash, new() { [1] = count }, "UserA", flags, Enumerable.Range(0, 4).Select(_ => new byte[4]).ToArray());
    static AdventureCopy Parse(byte[] bytes, string name = "UserA") => Adventure.ParseSync(bytes, name, Array.Empty<byte[]>())!;
    static void Crc(byte[] b) => Pdb.Put32(b, b.Length - 4, Pdb.Crc(b.AsSpan(0, b.Length - 4)));
    static byte[] Header(string magic, int count) { var b = new byte[12]; System.Text.Encoding.ASCII.GetBytes(magic).CopyTo(b, 0); Pdb.Put16(b, 4, 1); Pdb.Put16(b, 6, (ushort)count); Pdb.Put32(b, 8, Pdb.Crc(b.AsSpan(0, 8))); return b; }
    static byte[] Legacy() { var b = new byte[40]; "PkSY"u8.CopyTo(b); Pdb.Put16(b, 4, 1); Pdb.Put16(b, 6, 1); Pdb.Put32(b, 8, 7); Pdb.Put32(b, 12, 42); Pdb.Put16(b, 16, 1); Pdb.Put32(b, 20, 7); Pdb.Put32(b, 24, 3); Pdb.Put32(b, 28, 4); Pdb.Put32(b, 32, 5); Crc(b); return b; }

    [Fact] public void Version2RoundTrip()
    {
        var a = Copy(flags: 1); var b = Parse(a.SyncData());
        Assert.Equal(a.AdventureId, b.AdventureId); Assert.Equal(a.DeviceId, b.DeviceId); Assert.Equal(a.Hash, b.Hash); Assert.Equal(a.Vector, b.Vector); Assert.Equal(a.DeviceName, b.DeviceName); Assert.Equal(a.Flags, b.Flags);
    }
    [Theory] [InlineData("crc")] [InlineData("length")] [InlineData("n")] [InlineData("name")] [InlineData("reserved")] [InlineData("flags")] [InlineData("duplicate")]
    public void RejectsInvalidSync(string kind)
    {
        var a = Copy(); a.Vector.Add(2, 1); byte[] b = a.SyncData();
        switch (kind) { case "crc": b[^1] ^= 1; break; case "length": b = b[..^1]; break; case "n": Pdb.Put16(b, 6, 0); Crc(b); break; case "name": b[20] = 17; Crc(b); break; case "reserved": b[22] = 1; Crc(b); break; case "flags": b[21] = 2; Crc(b); break; case "duplicate": Pdb.Put32(b, 32, 1); Crc(b); break; }
        Assert.Null(Adventure.ParseSync(b, "UserA", Array.Empty<byte[]>()));
    }
    [Fact] public void LegacyConversion()
    {
        var b = Parse(Legacy(), "UserABCDEFGHIJKLMNOP"); Assert.Equal(7u, b.AdventureId); Assert.Equal("UserABCDEFGHIJKL", b.DeviceName); Assert.Equal(0, b.Flags); Assert.Equal(2, Pdb.U16(b.SyncData(), 4));
        Assert.Equal("", Parse(Legacy(), "User\u3042").DeviceName);
    }
    [Fact] public void SaveAndKeep()
    {
        var a = Copy(); var b = Copy(2, 2, 1);
        var valid = new byte[20]; "PkRS"u8.CopyTo(valid); Pdb.Put16(valid, 4, 1); Pdb.Put32(valid, 16, Pdb.Crc(valid, 16)); a.Records[0] = valid; a.Records[1] = new byte[] { 1, 2, 3 }; var save = a.Records.Append(a.SyncData()).ToArray(); var read = Adventure.ReadSave(save, "UserA")!; Assert.Equal(a.Hash, read.Hash); Assert.Equal(valid, read.Records[0]); Assert.Equal(new byte[4], read.Records[1]);
        var records = new[] { Header("PkKP", 2), a.SyncData() }.Concat(a.Records).Concat(new[] { b.SyncData() }).Concat(b.Records).ToArray();
        var result = Adventure.ReadKeep(records, "UserA"); Assert.Equal(2, result.Count); Assert.Equal(1, result[1].Flags); Assert.Equal(valid, result[0].Records[0]); Assert.Equal(new byte[4], result[0].Records[1]);
        records[0][8] ^= 1; Assert.Empty(Adventure.ReadKeep(records, "UserA"));
    }
    [Fact] public void RelationsAndMaxima()
    {
        var a = Copy(); var b = Copy(2, 2); var c = Copy(3); c.Vector[2] = 1; c.Vector[1] = 0;
        Assert.Equal(AdventureRelation.Same, Adventure.Compare(a, a with { Vector = new() { [3] = 5 } }));
        Assert.Equal(AdventureRelation.Older, Adventure.Compare(a, b)); Assert.Equal(AdventureRelation.Newer, Adventure.Compare(b, a)); Assert.Equal(AdventureRelation.Diverged, Adventure.Compare(b, c));
        Assert.Equal(AdventureRelation.DifferentAdventure, Adventure.Compare(a, b with { AdventureId = 10 }));
        Assert.Equal(new[] { b, c }, Adventure.Maximal(new[] { a, b, c, b with { } }));
    }
    [Fact] public void ReceiveLayout()
    {
        var a = Copy(); var b = Copy(2, 2, 1); var records = Pdb.Read(Adventure.Receive(new[] { a, b }), "PokeRedRecv-PkRd", "recv");
        Assert.Equal(11, records.Length); Assert.Equal("PkRV"u8.ToArray(), records[0][..4]); Assert.Equal(2, Pdb.U16(records[0], 6)); Assert.Equal(Pdb.Crc(records[0].AsSpan(0, 8)), Pdb.U32(records[0], 8));
        Assert.Equal(2, Pdb.U16(records[1], 4)); Assert.Equal(2, Pdb.U16(records[6], 4)); Assert.Equal(b.Hash, Parse(records[6]).Hash); Assert.Equal(a.Records[0], records[2]); Assert.Equal(b.Records[3], records[10]);
    }
}
