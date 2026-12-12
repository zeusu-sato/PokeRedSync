namespace PokeRedSync;

public enum DeliveryStatus { Ready, None, Error }
public sealed record SaveOverviewRow(string Device, string? Player, string? Location, string? Pokemon,
    DateTime? SyncedAt, DeliveryStatus Status, string Message);

public static class SaveOverview
{
    const string Receive = "PokeRedRecv-PkRd.pdb";
    public static IReadOnlyList<SaveOverviewRow> Build(string root, string? dataFolder = null)
    {
        string data = dataFolder ?? AdventureStore.DataFolder;
        var users = AdventureStore.Collect(root, data);
        var stored = AdventureStore.ReadStored(data);
        var rows = new List<SaveOverviewRow>();
        foreach (var user in users)
            foreach (var error in user.Errors)
                rows.Add(new(Path.GetFileName(user.Folder), null, null, null, null, DeliveryStatus.Error, $"{Path.GetFileName(user.Folder)}：{error.Message}"));
        foreach (var group in stored.GroupBy(x => x.Copy.AdventureId))
        {
            var sources = users.SelectMany(u => (u.Current == null ? Enumerable.Empty<(AdventureUser User, AdventureSource Source, string Kind)>() : new[] { (User: u, Source: u.Current, Kind: "遊んでいる") })
                .Concat(u.Kept.Select(s => (User: u, Source: s, Kind: "保存")))).Where(x => x.Source.Copy.AdventureId == group.Key).ToList();
            var latest = group.Concat(sources.Select(x => x.Source)).OrderByDescending(x => x.SeenAt).First();
            var origin = sources.Where(x => x.Source.Copy.Hash == latest.Copy.Hash).OrderByDescending(x => x.Source.SeenAt).FirstOrDefault();
            string device = string.IsNullOrWhiteSpace(latest.Copy.DeviceName) ? (origin.User == null ? "不明" : Path.GetFileName(origin.User.Folder)) : latest.Copy.DeviceName;
            string? player = null, location = null, pokemon = null;
            var record = Adventure.DisplayRecord(latest.Copy.Records);
            var summary = record == null ? null : SaveSummary.Read(record);
            var messages = new List<string>();
            if (summary == null) messages.Add("セーブが読めません（壊れているか、ほかのアプリのファイルです）");
            else
            {
                player = GameText.Decode(summary.Name);
                GameNames? names = null;
                try { names = GameNames.Find(root, origin.User?.Folder ?? root); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                var map = names?.Map(summary.Map); var mon = names?.Mon(summary.Species);
                location = map == null ? "（場所が分かりません）" : GameText.Decode(map);
                pokemon = summary.Species == 0 ? "なし" : mon == null ? "（ポケモンの名前が分かりません）" : GameText.Decode(mon) + (summary.Level == 100 ? "　100" : $"　:L{summary.Level}");
            }
            var maxima = Adventure.Maximal(group.Select(x => x.Copy).ToList());
            string places = string.Join("、", sources.Select(x => $"{Path.GetFileName(x.User.Folder)}（{x.Kind}{(maxima.Any(m => Adventure.Compare(x.Source.Copy, m) == AdventureRelation.Older) ? "、古い写し" : "")}）"));
            messages.Add("ある場所：" + (places.Length == 0 ? "PC のみ" : places));
            if (maxima.Count > 1)
                messages.Add("2 台で別々に進めた写しがあります。ゲームの起動時か [セーブ] の一覧で選んでください：" + string.Join("、", maxima.Select(c => string.IsNullOrWhiteSpace(c.DeviceName) ? sources.FirstOrDefault(x => x.Source.Copy.Hash == c.Hash).User is { } u ? Path.GetFileName(u.Folder) : "不明" : c.DeviceName)));
            string branches = Path.Combine(data, group.Key.ToString("X8"), "branches");
            int count = Directory.Exists(branches) ? Directory.GetFiles(branches, "*.pdb").Length : 0;
            if (count > 0) messages.Add($"選ばなかった写しを PC に残しています（{count} 件）");
            DeliveryStatus status = DeliveryStatus.None;
            foreach (var user in users)
            {
                var selected = AdventureDelivery.Plan(stored, user);
                if (!selected.Any(c => c.AdventureId == group.Key))
                {
                    var owned = (user.Current == null ? Enumerable.Empty<AdventureSource>() : new[] { user.Current }).Concat(user.Kept);
                    if (maxima.Any(c => !owned.Any(o => o.Copy.AdventureId == c.AdventureId && Adventure.Compare(c, o.Copy) is AdventureRelation.Same or AdventureRelation.Older)))
                        messages.Add(user.Legacy ? $"{Path.GetFileName(user.Folder)}：古い版のゲームなので届けません（新しい版を入れて一度起動し、もう一度 HotSync すると届きます）" : $"{Path.GetFileName(user.Folder)}：ほかの冒険を先に届けています");
                    continue;
                }
                byte[] desired = Adventure.Receive(selected); Pdb.Put32(desired, 48, 0x50525359);
                bool received = false, ready = false, blocked = false;
                try
                {
                    string backup = Path.Combine(user.Folder, "Backup", Receive);
                    if (File.Exists(backup))
                        try { var a = Pdb.Read(File.ReadAllBytes(backup), "PokeRedRecv-PkRd", "recv"); var b = Pdb.Read(desired, "PokeRedRecv-PkRd", "recv"); received = a.Length == b.Length && a.Zip(b).All(p => p.First.SequenceEqual(p.Second)); } catch (InvalidDataException) { }
                    string install = Path.Combine(user.Folder, "Install", Receive);
                    if (!received && File.Exists(install)) { byte[] existing = File.ReadAllBytes(install); ready = existing.SequenceEqual(desired); blocked = !ready && !Program.IsOurs(existing); }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { blocked = true; }
                string message = blocked ? "このツールが作っていない同じ名前のファイルがあるため置けません" : received ? "届いています。ゲームの [セーブ] の一覧から選べます" : ready ? "用意しました。次の HotSync で届きます" : "まだ用意できていません（「今すぐ処理」で用意します）";
                var next = blocked || (!received && !ready) ? DeliveryStatus.Error : DeliveryStatus.Ready;
                if (status != DeliveryStatus.Error) status = next;
                messages.Add($"{Path.GetFileName(user.Folder)}：{message}");
            }
            rows.Add(new(device, player, location, pokemon, latest.SeenAt.ToLocalTime(), status, string.Join(Environment.NewLine, messages)));
        }
        return rows;
    }
}

