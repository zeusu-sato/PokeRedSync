using PokeRedSync;
using Xunit;

public class SaveOverviewTests
{
    static AdventureCopy Copy(uint adventure, uint device, uint hash, string name, Dictionary<uint, uint>? vector = null) =>
        new(adventure, device, hash, vector ?? new() { [device] = 1 }, name, 0, new[] { Record(0), Record(0), Record(1), Record(1) });
    static byte[] Record(int kind)
    {
        byte[] r = new byte[20]; "PkRS"u8.CopyTo(r); Pdb.Put16(r, 4, 1); Pdb.Put16(r, 6, (ushort)kind); Pdb.Put32(r, 16, Pdb.Crc(r, 16)); return r;
    }
    static void Save(string root, string user, AdventureCopy copy)
    {
        string dir = Path.Combine(root, user, "Backup"); Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "PokeRedSave-PkRd.pdb"), Pdb.Write("PokeRedSave-PkRd", "save", copy.Records.Append(copy.SyncData()).ToArray()));
    }
    static void Keep(string root, string user, AdventureCopy copy)
    {
        string dir = Path.Combine(root, user, "Backup"); Directory.CreateDirectory(dir);
        byte[] h = new byte[12]; "PkKP"u8.CopyTo(h); Pdb.Put16(h, 4, 1); Pdb.Put16(h, 6, 1); Pdb.Put32(h, 8, Pdb.Crc(h.AsSpan(0, 8)));
        File.WriteAllBytes(Path.Combine(dir, "PokeRedKeep-PkRd.pdb"), Pdb.Write("PokeRedKeep-PkRd", "keep", new[] { h, copy.SyncData() }.Concat(copy.Records).ToArray()));
    }
    [Fact]
    public void AdventuresShowLocationsAndDeliveryStates()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); string data = Path.Combine(root, "data"); string palms = Path.Combine(root, "palms");
        try
        {
            var a = Copy(1, 1, 11, "DeviceA"); var b = Copy(2, 2, 22, "DeviceB");
            Save(palms, "UserA", a); Keep(palms, "UserB", b);
            var rows = SaveOverview.Build(palms, data); Assert.Equal(2, rows.Count);
            var first = Assert.Single(rows, x => x.Device == "DeviceA"); var second = Assert.Single(rows, x => x.Device == "DeviceB");
            Assert.Contains("UserA（遊んでいる）", first.Message); Assert.Contains("UserB：まだ用意できていません", first.Message);
            Assert.Contains("UserB（保存）", second.Message); Assert.Contains("UserA：まだ用意できていません", second.Message);
            Assert.NotNull(first.SyncedAt);
            var users = AdventureStore.Collect(palms, data); var selected = AdventureDelivery.Plan(AdventureStore.ReadStored(data), users.Single(u => Path.GetFileName(u.Folder) == "UserB"));
            byte[] receive = Adventure.Receive(selected); Pdb.Put32(receive, 48, 0x50525359);
            string install = Path.Combine(palms, "UserB", "Install"); Directory.CreateDirectory(install); string path = Path.Combine(install, "PokeRedRecv-PkRd.pdb");
            File.WriteAllBytes(path, receive); Assert.Contains("用意しました", SaveOverview.Build(palms, data).Single(x => x.Device == "DeviceA").Message);
            File.Delete(path); File.WriteAllBytes(Path.Combine(palms, "UserB", "Backup", "PokeRedRecv-PkRd.pdb"), receive);
            Assert.Contains("届いています", SaveOverview.Build(palms, data).Single(x => x.Device == "DeviceA").Message);
            File.Delete(Path.Combine(palms, "UserB", "Backup", "PokeRedRecv-PkRd.pdb")); File.WriteAllBytes(path, new byte[] { 1 });
            Assert.Contains("置けません", SaveOverview.Build(palms, data).Single(x => x.Device == "DeviceA").Message);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact]
    public void ReportsBranchesAndUnreadableFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); string data = Path.Combine(root, "data"); string palms = Path.Combine(root, "palms");
        try
        {
            Save(palms, "A", Copy(1, 1, 11, "One")); Save(palms, "B", Copy(1, 2, 22, "Two"));
            string bad = Path.Combine(palms, "C", "Backup"); Directory.CreateDirectory(bad); File.WriteAllBytes(Path.Combine(bad, "PokeRedSave-PkRd.pdb"), new byte[] { 1 });
            var rows = SaveOverview.Build(palms, data); Assert.Equal(2, rows.Count);
            Assert.Contains(rows, x => x.Message.Contains("C：セーブが読めません"));
            var row = Assert.Single(rows, x => x.Message.Contains("別々に進めた写し"));
            Assert.Contains("One", row.Message); Assert.Contains("Two", row.Message); Assert.Contains("PC に残しています（2 件）", row.Message);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void ListCellsMatchColumns()
    {
        var at = new DateTime(2026, 1, 2, 3, 4, 0);
        Assert.Equal(SaveListForm.Columns.Length, SaveListForm.Cells(new SaveOverviewRow("A", "P", "L", "M", at, DeliveryStatus.Ready, "")).Length);
        Assert.Equal(new[] { "A", "P", "L", "M", "2026/01/02 03:04", "用意済み" }, SaveListForm.Cells(new SaveOverviewRow("A", "P", "L", "M", at, DeliveryStatus.Ready, "")));
        Assert.Equal(new[] { "A", "—", "—", "—", "不明", "届け物なし" }, SaveListForm.Cells(new SaveOverviewRow("A", null, " ", null, null, DeliveryStatus.None, "")));
        Assert.Equal("確認が必要", SaveListForm.Cells(new SaveOverviewRow("A", null, null, null, null, DeliveryStatus.Error, ""))[5]);
    }
}
