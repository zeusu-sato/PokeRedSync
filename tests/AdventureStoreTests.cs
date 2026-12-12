using PokeRedSync;
using Xunit;

public class AdventureStoreTests
{
    static AdventureCopy Copy(uint adventure, uint device, uint hash, params (uint, uint)[] vector) =>
        new(adventure, device, hash, vector.ToDictionary(x => x.Item1, x => x.Item2), "Device", 0, Enumerable.Range(0, 4).Select(_ => new byte[4]).ToArray());
    static byte[] Legacy(uint id, uint hash, uint tomb)
    {
        byte[] b = new byte[40]; "PkSY"u8.CopyTo(b); Pdb.Put16(b, 4, 1); Pdb.Put16(b, 6, 1); Pdb.Put32(b, 8, id); Pdb.Put32(b, 12, hash); Pdb.Put16(b, 16, 1); Pdb.Put32(b, 20, id); Pdb.Put32(b, 24, 1); Pdb.Put32(b, 28, tomb); Pdb.Put32(b, 32, 22); Pdb.Put32(b, 36, Pdb.Crc(b.AsSpan(0, 36))); return b;
    }
    [Fact] public void CollectsAndPreservesBranches()
    {
        string temp = Path.Combine(Path.GetTempPath(), "adventures-" + Guid.NewGuid().ToString("N")), root = Path.Combine(temp, "root"), data = Path.Combine(temp, "data");
        string Backup(string user, string name) { string dir = Path.Combine(root, user, "Backup"); Directory.CreateDirectory(dir); return Path.Combine(dir, name + "-PkRd.pdb"); }
        void Save(string user, AdventureCopy c, byte[]? sync = null) => File.WriteAllBytes(Backup(user, "PokeRedSave"), Pdb.Write("PokeRedSave-PkRd", "save", c.Records.Append(sync ?? c.SyncData()).ToArray()));
        void Keep(string user, params AdventureCopy[] copies) { byte[] h = new byte[12]; "PkKP"u8.CopyTo(h); Pdb.Put16(h, 4, 1); Pdb.Put16(h, 6, (ushort)copies.Length); Pdb.Put32(h, 8, Pdb.Crc(h.AsSpan(0, 8))); var records = new List<byte[]> { h }; foreach (var c in copies) { records.Add(c.SyncData()); records.AddRange(c.Records); } File.WriteAllBytes(Backup(user, "PokeRedKeep"), Pdb.Write("PokeRedKeep-PkRd", "keep", records)); }
        string Dir(uint id) => Path.Combine(data, id.ToString("X8"));
        try
        {
            var a = Copy(1, 1, 11, (1, 1)); var b = Copy(2, 2, 22, (2, 1));
            Save("UserA", a, Legacy(1, 11, 2)); Save("UserB", b, Legacy(2, 22, 1));
            var users = AdventureStore.Collect(root, data); Assert.Equal(2, users.Count); Assert.Equal("UserA", users[0].Current!.Copy.DeviceName); Assert.Single(Directory.GetFiles(Dir(1))); Assert.Single(Directory.GetFiles(Dir(2)));
            var y = Copy(3, 1, 33, (1, 1)); Keep("UserA", y); users = AdventureStore.Collect(root, data); Assert.Single(users[0].Kept); Assert.Single(Directory.GetFiles(Dir(3)));
            var newer = Copy(1, 1, 12, (1, 2)); Save("UserA", newer); AdventureStore.Collect(root, data); Assert.Single(Directory.GetFiles(Dir(1))); Assert.Contains("0000000C", Directory.GetFiles(Dir(1))[0]);
            var branch = Copy(1, 2, 13, (2, 1)); Save("UserB", branch); AdventureStore.Collect(root, data); Assert.Equal(2, Directory.GetFiles(Path.Combine(Dir(1), "branches")).Length);
            var merged = Copy(1, 1, 14, (1, 3), (2, 1)); Save("UserA", merged); Save("UserB", merged); AdventureStore.Collect(root, data); Assert.Single(Directory.GetFiles(Dir(1))); Assert.Equal(2, Directory.GetFiles(Path.Combine(Dir(1), "branches")).Length);
            Keep("UserA", y, branch with { Flags = 1 }); users = AdventureStore.Collect(root, data); Assert.Single(users[0].Marked); Assert.Equal(2, Directory.GetFiles(Path.Combine(Dir(1), "branches")).Length);
            string saved = Directory.GetFiles(Dir(1))[0]; var stamp = File.GetLastWriteTimeUtc(saved); var bytes = File.ReadAllBytes(saved); AdventureStore.Collect(root, data); Assert.Equal(stamp, File.GetLastWriteTimeUtc(saved)); Assert.Equal(bytes, File.ReadAllBytes(saved));
            File.WriteAllBytes(Backup("UserA", "PokeRedSave"), new byte[] { 1 }); File.WriteAllBytes(Backup("UserB", "PokeRedKeep"), Pdb.Write("Other", "keep", Array.Empty<byte[]>())); var logs = new List<string>(); users = AdventureStore.Collect(root, data, logs.Add); Assert.Single(users[0].Errors); Assert.Single(users[1].Errors); Assert.Equal(2, logs.Count);
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }
}
