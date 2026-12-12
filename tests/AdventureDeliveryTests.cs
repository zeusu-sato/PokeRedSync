using System.Diagnostics;
using PokeRedSync;
using Xunit;

public class AdventureDeliveryTests
{
    static AdventureCopy Copy(uint adventure, uint device, uint hash, params (uint, uint)[] vector) =>
        new(adventure, device, hash, vector.ToDictionary(x => x.Item1, x => x.Item2), "Device", 0, Enumerable.Range(0, 4).Select(_ => new byte[4]).ToArray());
    static AdventureSource Source(AdventureCopy copy, int day = 1) => new(copy, new DateTime(2020, 1, day, 0, 0, 0, DateTimeKind.Utc));
    static AdventureUser User(AdventureCopy? current = null, AdventureCopy[]? kept = null, AdventureCopy[]? marked = null) =>
        new("UserA", current == null ? null : Source(current), (kept ?? []).Select(x => Source(x)).ToList(), (marked ?? []).Select(x => Source(x)).ToList(), []);

    [Fact] public void PlansNewerBranchesAndMarkedCopies()
    {
        var a = Copy(1, 1, 10, (1, 1)); var newer = Copy(1, 1, 11, (1, 2)); var branch = Copy(1, 2, 12, (2, 1));
        var stored = new[] { Source(newer), Source(branch) };
        Assert.Equal(new uint[] { 11, 12 }, AdventureDelivery.Plan(stored, User(a)).Select(x => x.Hash).Order());
        Assert.Equal(new uint[] { 12 }, AdventureDelivery.Plan(stored, User(newer)).Select(x => x.Hash));
        Assert.Empty(AdventureDelivery.Plan(stored, User(newer, [branch])));
        Assert.Equal(2, AdventureDelivery.Plan(stored, User(marked: [newer, branch])).Count);
    }

    [Fact] public void PrioritizesCurrentAdventureThenMostRecentlySeenAndLimitsSeven()
    {
        var copies = Enumerable.Range(1, 9).Select(i => Source(Copy((uint)i, (uint)i, (uint)i, ((uint)i, 1)), i)).ToArray();
        var oldCurrent = Copy(1, 20, 30, (20, 1));
        Assert.Equal(new uint[] { 1, 9, 8, 7, 6, 5, 4 }, AdventureDelivery.Plan(copies, User(oldCurrent)).Select(x => x.AdventureId));
    }

    [Fact] public void RunMigratesAndDistributesStoredAdventuresIdempotently()
    {
        string temp = Path.Combine(Path.GetTempPath(), "delivery-" + Guid.NewGuid().ToString("N")), root = Path.Combine(temp, "root"), data = Path.Combine(temp, "data");
        string PathFor(string user, string folder, string name) => Path.Combine(root, user, folder, name + "-PkRd.pdb");
        void Save(string user, AdventureCopy copy, byte[]? sync = null) { string p = PathFor(user, "Backup", "PokeRedSave"); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, Pdb.Write("PokeRedSave-PkRd", "save", copy.Records.Append(sync ?? copy.SyncData()).ToArray())); }
        void Keep(string user, params AdventureCopy[] copies) { byte[] h = new byte[12]; "PkKP"u8.CopyTo(h); Pdb.Put16(h, 4, 1); Pdb.Put16(h, 6, (ushort)copies.Length); Pdb.Put32(h, 8, Pdb.Crc(h.AsSpan(0, 8))); File.WriteAllBytes(PathFor(user, "Backup", "PokeRedKeep"), Pdb.Write("PokeRedKeep-PkRd", "keep", new[] { h }.Concat(copies.SelectMany(copy => new[] { copy.SyncData() }.Concat(copy.Records))).ToArray())); }
        byte[] Legacy(uint id, uint hash, uint tomb) { byte[] b = new byte[40]; "PkSY"u8.CopyTo(b); Pdb.Put16(b, 4, 1); Pdb.Put16(b, 6, 1); Pdb.Put32(b, 8, id); Pdb.Put32(b, 12, hash); Pdb.Put16(b, 16, 1); Pdb.Put32(b, 20, id); Pdb.Put32(b, 24, 1); Pdb.Put32(b, 28, tomb); Pdb.Put32(b, 32, 22); Pdb.Put32(b, 36, Pdb.Crc(b.AsSpan(0, 36))); return b; }
        void Run() { using var p = Process.Start(new ProcessStartInfo("dotnet") { ArgumentList = { typeof(Adventure).Assembly.Location, "--root", root, "--data", data, "--log", Path.Combine(temp, "log"), "--once" }, UseShellExecute = false })!; p.WaitForExit(); Assert.Equal(0, p.ExitCode); }
        byte[][] Receive(string user) => Pdb.Read(File.ReadAllBytes(PathFor(user, "Install", "PokeRedRecv")), "PokeRedRecv-PkRd", "recv");
        try
        {
            var x = Copy(1, 1, 11, (1, 1)); var z = Copy(2, 2, 22, (2, 1)); var y = Copy(3, 1, 33, (1, 1));
            Save("UserA", x, Legacy(1, 11, 2)); Save("UserB", z, Legacy(2, 22, 1)); Run();
            Assert.False(File.Exists(PathFor("UserA", "Install", "PokeRedRecv"))); Assert.False(File.Exists(PathFor("UserB", "Install", "PokeRedRecv")));
            Save("UserA", x); Save("UserB", z); Run();
            Assert.Equal(2u, Pdb.U32(Receive("UserA")[1], 16)); Assert.Equal(1u, Pdb.U32(Receive("UserB")[1], 16)); Assert.Equal(2, Pdb.U16(Receive("UserA")[1], 4));
            string bInstall = PathFor("UserB", "Install", "PokeRedRecv"), received = PathFor("UserB", "Backup", "PokeRedRecv");
            var backedUp = File.ReadAllBytes(bInstall); Pdb.Put32(backedUp, 40, 123); Pdb.Put32(backedUp, 48, 456); File.WriteAllBytes(received, backedUp);
            Run(); Assert.False(File.Exists(bInstall));
            backedUp[^1] ^= 1; File.WriteAllBytes(received, backedUp); Run(); Assert.True(File.Exists(bInstall)); File.Delete(received);
            File.WriteAllBytes(bInstall, [1, 2, 3]); Run(); Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(bInstall)); File.Delete(bInstall);
            Keep("UserA", y); Run(); Assert.Equal(new uint[] { 1, 3 }, Receive("UserB").Skip(1).Where((_, i) => i % 5 == 0).Select(b => Pdb.U32(b, 16)).Order());
            string install = PathFor("UserB", "Install", "PokeRedRecv"); var bytes = File.ReadAllBytes(install); var stamp = File.GetLastWriteTimeUtc(install); Run(); Assert.Equal(bytes, File.ReadAllBytes(install)); Assert.Equal(stamp, File.GetLastWriteTimeUtc(install));
            Keep("UserB", x); Run(); Assert.Equal(3u, Pdb.U32(Receive("UserB")[1], 16));
            Keep("UserB", x, y); Run(); Assert.False(File.Exists(install));
            File.WriteAllBytes(install, [1, 2, 3]); Run(); Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(install));
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }
}
