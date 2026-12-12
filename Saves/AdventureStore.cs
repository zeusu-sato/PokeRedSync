namespace PokeRedSync;

public sealed record AdventureSource(AdventureCopy Copy, DateTime SeenAt);
public sealed record AdventureFileError(string Path, string Message);
public sealed record AdventureUser(string Folder, AdventureSource? Current, IReadOnlyList<AdventureSource> Kept,
    IReadOnlyList<AdventureSource> Marked, IReadOnlyList<AdventureFileError> Errors, bool Legacy = false);

public static class AdventureStore
{
    public static string DataFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PokeRedSync", "saves");
    const string Name = "PokeRedSave-PkRd", Keep = "PokeRedKeep-PkRd";
    const string Error = "セーブが読めません（壊れているか、ほかのアプリのファイルです）";
    const string Old = "同期の情報がない古い版のセーブです（ゲームを新しい版にして、もう一度セーブしてください）";

    public static IReadOnlyList<AdventureSource> ReadStored(string? dataFolder = null, Action<string>? log = null)
    {
        string root = dataFolder ?? DataFolder;
        var result = new List<AdventureSource>();
        if (!Directory.Exists(root)) return result;
        foreach (string dir in Directory.GetDirectories(root).OrderBy(x => x, StringComparer.Ordinal))
        foreach (string path in Directory.GetFiles(dir, "*.pdb").OrderBy(x => x, StringComparer.Ordinal))
        {
            try
            {
                var copy = Adventure.ReadSave(Pdb.Read(File.ReadAllBytes(path), Name, "save"), "");
                if (copy == null || copy.Flags != 0) throw new InvalidDataException();
                result.Add(new(copy, File.GetLastWriteTimeUtc(path)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { log?.Invoke($"{path}: {Error}"); }
        }
        return result;
    }

    public static IReadOnlyList<AdventureUser> Collect(string root, string? dataFolder = null, Action<string>? log = null)
    {
        var users = new List<AdventureUser>();
        if (!Directory.Exists(root)) return users;
        foreach (string folder in Directory.GetDirectories(root).Where(d => Directory.Exists(Path.Combine(d, "Backup"))).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            AdventureSource? current = null; var kept = new List<AdventureSource>(); var marked = new List<AdventureSource>(); var errors = new List<AdventureFileError>(); bool legacy = false;
            foreach (bool isKeep in new[] { false, true })
            {
                string name = isKeep ? Keep : Name, path = Path.Combine(folder, "Backup", name + ".pdb");
                if (!File.Exists(path)) continue;
                try
                {
                    DateTime seen = File.GetLastWriteTimeUtc(path);
                    var records = Pdb.Read(File.ReadAllBytes(path), name, isKeep ? "keep" : "save");
                    if (isKeep)
                    {
                        if (records.Length == 0 || records[0].Length != 12 || !records[0].AsSpan(0, 4).SequenceEqual("PkKP"u8) || Pdb.U16(records[0], 4) != 1 || Pdb.U32(records[0], 8) != Pdb.Crc(records[0].AsSpan(0, 8)) || records.Length != 1 + 5 * Pdb.U16(records[0], 6)) throw new InvalidDataException();
                        var copies = Adventure.ReadKeep(records, Path.GetFileName(folder));
                        if (copies.Count != Pdb.U16(records[0], 6)) { errors.Add(new(path, Error)); log?.Invoke($"{path}: {Error}"); }
                        foreach (var copy in copies) (copy.Flags == 0 ? kept : marked).Add(new(copy, seen));
                    }
                    else
                    {
                        legacy = records.Length < 5 || records[4].Length < 6 || Pdb.U16(records[4], 4) != 2;
                        var copy = Adventure.ReadSave(records, Path.GetFileName(folder));
                        if (copy == null) { errors.Add(new(path, Old)); log?.Invoke($"{path}: {Old}"); }
                        else current = new(copy, seen);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
                { errors.Add(new(path, Error)); log?.Invoke($"{path}: {Error}"); if (!isKeep) legacy = true; }
            }
            users.Add(new(folder, current, kept, marked, errors, legacy));
        }
        string destination = dataFolder ?? DataFolder;
        var sources = users.SelectMany(u => (u.Current == null ? Enumerable.Empty<AdventureSource>() : new[] { u.Current }).Concat(u.Kept).Concat(u.Marked)).ToList();
        foreach (var group in sources.GroupBy(s => s.Copy.AdventureId))
        {
            string dir = Path.Combine(destination, group.Key.ToString("X8")); Directory.CreateDirectory(dir);
            var all = new List<AdventureSource>(group.Where(s => s.Copy.Flags == 0));
            foreach (string path in Directory.GetFiles(dir, "*.pdb"))
            {
                try { var copy = Adventure.ReadSave(Pdb.Read(File.ReadAllBytes(path), Name, "save"), ""); if (copy == null) throw new InvalidDataException(); all.Add(new(copy, File.GetLastWriteTimeUtc(path))); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { log?.Invoke($"{path}: {Error}"); }
            }
            var maxima = Adventure.Maximal(all.Select(s => s.Copy).ToList());
            foreach (var copy in maxima)
            {
                var seen = all.Where(s => s.Copy.Hash == copy.Hash).Max(s => s.SeenAt);
                Write(dir, copy, seen);
            }
            if (maxima.Count > 1) foreach (var copy in maxima) Write(Path.Combine(dir, "branches"), copy, all.Where(s => s.Copy.Hash == copy.Hash).Max(s => s.SeenAt));
            foreach (var source in group.Where(s => s.Copy.Flags != 0)) Write(Path.Combine(dir, "branches"), source.Copy, source.SeenAt);
            foreach (string path in Directory.GetFiles(dir, "*.pdb"))
            {
                try { var copy = Adventure.ReadSave(Pdb.Read(File.ReadAllBytes(path), Name, "save"), ""); if (copy != null && maxima.Any(m => Adventure.Compare(copy, m) == AdventureRelation.Older)) File.Delete(path); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { log?.Invoke($"{path}: {Error}"); }
            }
        }
        return users;
    }
    static void Write(string dir, AdventureCopy copy, DateTime seen)
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"{copy.DeviceId:X8}-{copy.Hash:X8}.pdb");
        if (Path.GetFileName(dir).Equals("branches", StringComparison.OrdinalIgnoreCase) && File.Exists(path)) { if (File.GetLastWriteTimeUtc(path) < seen) File.SetLastWriteTimeUtc(path, seen); return; }
        byte[] data = Pdb.Write(Name, "save", copy.Records.Append(copy.SyncData()).ToArray());
        if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(data)) { if (File.GetLastWriteTimeUtc(path) < seen) File.SetLastWriteTimeUtc(path, seen); return; }
        string temp = Path.Combine(dir, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try { File.WriteAllBytes(temp, data); File.SetLastWriteTimeUtc(temp, seen); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
