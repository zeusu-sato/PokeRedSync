using System.Diagnostics;
using PokeRedSync;
using Xunit;

public class LegacyDeviceTests
{
    const string Recv = "PokeRedRecv-PkRd.pdb";
    static byte[] Record(int kind) { byte[] r = new byte[20]; "PkRS"u8.CopyTo(r); Pdb.Put16(r, 4, 1); Pdb.Put16(r, 6, (ushort)kind); Pdb.Put32(r, 16, Pdb.Crc(r, 16)); return r; }
    static byte[][] Slots() => new[] { Record(0), Record(0), Record(1), Record(1) };
    // Version 1 sync record: no tombstones, adventure id = device id.
    static byte[] V1(uint device, uint hash)
    {
        byte[] b = new byte[32]; "PkSY"u8.CopyTo(b); Pdb.Put16(b, 4, 1); Pdb.Put16(b, 6, 1); Pdb.Put32(b, 8, device); Pdb.Put32(b, 12, hash);
        Pdb.Put32(b, 20, device); Pdb.Put32(b, 24, 1); Pdb.Put32(b, 28, Pdb.Crc(b.AsSpan(0, 28))); return b;
    }
    static byte[] V2(uint device, uint hash) => new AdventureCopy(device, device, hash, new() { [device] = 1 }, "Dev" + device, 0, Slots()).SyncData();
    static string Backup(string root, string user) { string d = Path.Combine(root, user, "Backup"); Directory.CreateDirectory(d); return Path.Combine(d, "PokeRedSave-PkRd.pdb"); }
    static void Save(string root, string user, byte[] sync) => File.WriteAllBytes(Backup(root, user), Pdb.Write("PokeRedSave-PkRd", "save", Slots().Append(sync).ToArray()));
    static byte[] Ours() { byte[] r = Adventure.Receive(Array.Empty<AdventureCopy>()); Pdb.Put32(r, 48, 0x50525359); return r; }
    static string Install(string root, string user) => Path.Combine(root, user, "Install", Recv);
    static byte[][] Delivered(string root, string user) => Pdb.Read(File.ReadAllBytes(Install(root, user)), "PokeRedRecv-PkRd", "recv");
    static Dictionary<string, byte[]> Snapshot(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories).Where(p => p.Contains("Backup")).ToDictionary(p => p, File.ReadAllBytes);

    static void Run(Action<string, string> body)
    {
        string temp = Path.Combine(Path.GetTempPath(), "legacy-" + Guid.NewGuid().ToString("N"));
        try { body(Path.Combine(temp, "root"), Path.Combine(temp, "data")); }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }
    static void Sync(string root, string data)
    {
        string log = Path.Combine(Path.GetDirectoryName(data)!, "log");
        using var p = Process.Start(new ProcessStartInfo("dotnet") { ArgumentList = { typeof(Adventure).Assembly.Location, "--root", root, "--data", data, "--log", log, "--once" }, UseShellExecute = false })!;
        p.WaitForExit(); Assert.Equal(0, p.ExitCode);
    }

    [Fact] public void LegacyDevicesGetNothingAndOthersGetTheirAdventuresWithoutBackupChanges() => Run((root, data) =>
    {
        Save(root, "Old", V1(1, 11)); Save(root, "Foreign", V1(3, 33)); Save(root, "Ours", V1(4, 44)); Save(root, "New", V2(2, 22));
        Directory.CreateDirectory(Path.Combine(root, "Empty", "Backup"));
        Directory.CreateDirectory(Path.GetDirectoryName(Install(root, "Foreign"))!); File.WriteAllBytes(Install(root, "Foreign"), new byte[] { 1, 2, 3 });
        Directory.CreateDirectory(Path.GetDirectoryName(Install(root, "Ours"))!); File.WriteAllBytes(Install(root, "Ours"), Ours());
        var before = Snapshot(root);
        Sync(root, data);
        Assert.False(File.Exists(Install(root, "Old")));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Install(root, "Foreign")));
        Assert.False(File.Exists(Install(root, "Ours")));
        foreach (string user in new[] { "New", "Empty" })
        {
            var recv = Delivered(root, user);
            var versions = recv.Skip(1).Where((r, i) => i % 5 == 0).Select(r => (int)Pdb.U16(r, 4)).ToList();
            Assert.All(versions, v => Assert.Equal(2, v));
            Assert.Contains(recv.Skip(1).Where((r, i) => i % 5 == 0), r => Pdb.U32(r, 12) == 11);
        }
        Assert.Equal(before.Keys.Order(), Snapshot(root).Keys.Order());
        Assert.All(before, p => Assert.Equal(p.Value, File.ReadAllBytes(p.Key)));
    });

    [Fact] public void MissingOrUnreadableSyncRecordIsLegacy() => Run((root, data) =>
    {
        Save(root, "New", V2(2, 22));
        File.WriteAllBytes(Backup(root, "NoRecord"), Pdb.Write("PokeRedSave-PkRd", "save", Slots()));
        Save(root, "BadSync", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        File.WriteAllBytes(Backup(root, "Broken"), new byte[] { 1 });
        Sync(root, data);
        foreach (string user in new[] { "NoRecord", "BadSync", "Broken" }) Assert.False(File.Exists(Install(root, user)), user);
        Assert.All(AdventureStore.Collect(root, data).Where(u => Path.GetFileName(u.Folder) != "New"), u => Assert.True(u.Legacy));
    });

    [Fact] public void DeviceRewrittenToVersion2ReceivesAgain() => Run((root, data) =>
    {
        Save(root, "Old", V1(1, 11)); Save(root, "New", V2(2, 22));
        Sync(root, data); Assert.False(File.Exists(Install(root, "Old")));
        Save(root, "Old", V2(1, 11));
        Sync(root, data);
        Assert.Contains(Delivered(root, "Old").Skip(1).Where((r, i) => i % 5 == 0), r => Pdb.U32(r, 12) == 22);
    });

    [Fact] public void OverviewExplainsLegacyDevicesWithoutError() => Run((root, data) =>
    {
        Save(root, "Old", V1(1, 11)); Save(root, "New", V2(2, 22));
        Sync(root, data);
        var rows = SaveOverview.Build(root, data);
        Assert.Contains(rows, r => r.Message.Contains("Old：古い版のゲームなので届けません（新しい版を入れて一度起動し、もう一度 HotSync すると届きます）"));
        Assert.DoesNotContain(rows, r => r.Message.Contains("Old：ほかの冒険を先に届けています"));
        Assert.All(rows, r => Assert.NotEqual(DeliveryStatus.Error, r.Status));
    });
}
