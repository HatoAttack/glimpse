// ファイラとしての移動（戻る / 進むの履歴・サブフォルダの一覧・アドレスバーの入力）の動作確認
using ImageViewer.Core.Navigation;
using ImageViewer.Core.Ordering;

static class NavigationTests
{
    public static void Run(Action<bool, string> check, string dir)
    {
        // ---- 戻る / 進む ----
        var h = new NavigationHistory(limit: 3);
        check(!h.CanGoBack && !h.CanGoForward && h.GoBack() == null, "最初は戻れない・進めない");
        h.Navigate(@"C:\a");
        h.Navigate(@"C:\b");
        h.Navigate(@"C:\B"); // 同じ場所（大文字小文字違い）は履歴に積まない
        h.Navigate(@"C:\c");
        check(h.GoBack() == @"C:\b" && h.GoBack() == @"C:\a" && !h.CanGoBack, "戻る");
        check(h.GoForward() == @"C:\b" && h.CanGoForward, "進む");
        h.Navigate(@"C:\x");
        check(!h.CanGoForward && h.Current == @"C:\x", "戻ってから別の場所へ行くと 進む は消える");
        foreach (var p in new[] { @"C:\1", @"C:\2", @"C:\3", @"C:\4" }) h.Navigate(p);
        int backs = 0;
        while (h.GoBack() != null) backs++;
        check(backs == 3, $"履歴は上限（3）まで。古いものから捨てる（戻れた回数 {backs}）");

        var hr = new NavigationHistory();
        foreach (var p in new[] { @"C:\写真\旅行", @"C:\写真", @"C:\写真2", @"C:\写真\家族" }) hr.Navigate(p);
        hr.GoBack(); // 進む に C:\写真\家族
        hr.Retarget(@"C:\写真", @"C:\画像");
        check(hr.Current == @"C:\写真2" && hr.GoBack() == @"C:\画像" && hr.GoBack() == @"C:\画像\旅行", "フォルダー名の変更で戻るの履歴を付け替える");
        hr.GoForward();
        check(hr.GoForward() == @"C:\写真2" && hr.GoForward() == @"C:\画像\家族", "進むの履歴も付け替える（似た名前の「写真2」は変えない）");

        var hd = new NavigationHistory();
        foreach (var p in new[] { @"C:\写真", @"C:\写真\旅行", @"C:\写真\旅行\1日目", @"C:\写真\旅行2", @"C:\写真" }) hd.Navigate(p);
        hd.Remove(new[] { @"C:\写真\旅行\", @"C:\写真\a.jpg" });
        check(hd.Current == @"C:\写真" && hd.GoBack() == @"C:\写真\旅行2" && hd.GoBack() == @"C:\写真" && !hd.CanGoBack,
            "フォルダーを消したら、そのフォルダとその中を戻るの履歴から外す（似た名前の「旅行2」は残す）");

        // ---- フォルダの読み込み: 続けて別のフォルダを開いたら、最後に頼んだ読み込みの結果だけを返す ----
        using var started = new SemaphoreSlim(0);
        using var release = new ManualResetEventSlim();
        var loader = new FolderLoader((folder, _, mode, _, _) =>
        {
            if (folder.StartsWith("slow"))
            {
                started.Release();
                release.Wait(); // 打ち切りを見ないまま進む遅い読み込み
                if (folder == "slow-broken") throw new IOException("読めません");
            }
            return new FolderContents(new() { new DirectoryInfo(Path.Combine(dir, folder)) }, new(), mode, false);
        });
        check(!loader.Started, "読み込み: まだ何も頼んでいない");
        var slow = loader.LoadAsync("slow", false, SortMode.Name);
        started.Wait();
        var broken = loader.LoadAsync("slow-broken", false, SortMode.Name);
        started.Wait();
        var latest = loader.LoadAsync("B", false, SortMode.Size).GetAwaiter().GetResult();
        release.Set(); // B を開いた後で、前の読み込みが終わる
        check(loader.Started && latest is { Mode: SortMode.Size } && latest.Folders[0].Name == "B", "読み込み: 最後に頼んだフォルダの結果が返る");
        check(slow.GetAwaiter().GetResult() == null, "読み込み: 後から別のフォルダを開いていたら、遅れて読み終えた古い結果は返さない");
        bool staleThrew = false;
        try { staleThrew = broken.GetAwaiter().GetResult() != null; } catch (IOException) { staleThrew = true; }
        check(!staleThrew, "読み込み: 古い読み込みの失敗も知らせない（エラーを出さない）");
        bool latestThrew = false;
        try { loader.LoadAsync("slow-broken", false, SortMode.Name).GetAwaiter().GetResult(); } catch (IOException) { latestThrew = true; }
        check(latestThrew, "読み込み: 最後に頼んだ読み込みの失敗は例外で知らせる");

        // ---- フォルダの読み込み: 別のフォルダは覚えた並び順と向きで、手動の並びを保存したフォルダは手動で開く ----
        string sortRoot = Path.Combine(Path.GetDirectoryName(dir)!, Path.GetFileName(dir) + "_sort"); // dir はこの後サブフォルダの一覧に使うので別の所に作る
        if (Directory.Exists(sortRoot)) Directory.Delete(sortRoot, recursive: true);
        string sortDir = Directory.CreateDirectory(Path.Combine(sortRoot, "sort")).FullName;
        string manualDir = Directory.CreateDirectory(Path.Combine(sortRoot, "sort-manual")).FullName;
        foreach (var d in new[] { sortDir, manualDir })
            foreach (var name in new[] { "a.jpg", "b.jpg", "c.jpg" }) File.WriteAllBytes(Path.Combine(d, name), new byte[] { 0 });
        var sortStore = new FolderOrderStore(Path.Combine(sortRoot, "store"));
        sortStore.Save(manualDir, new[] { "b.jpg", "c.jpg", "a.jpg" });
        var realLoader = new FolderLoader(sortStore);
        string Names(FolderContents? c) => c == null ? "null" : $"{c.Mode}:{string.Join(",", c.Files.Select(f => f.Name))}";
        var byPreference = realLoader.LoadAsync(sortDir, false, SortMode.Manual, new SortPreference(SortMode.Name, true)).GetAwaiter().GetResult();
        check(Names(byPreference) == "Name:c.jpg,b.jpg,a.jpg", $"読み込み: 別のフォルダは覚えた並び順と向きで開く（前のフォルダが手動でも） ({Names(byPreference)})");
        var manualOpened = realLoader.LoadAsync(manualDir, false, SortMode.Name, new SortPreference(SortMode.Name, true)).GetAwaiter().GetResult();
        check(Names(manualOpened) == "Manual:b.jpg,c.jpg,a.jpg", $"読み込み: 手動の並びを保存したフォルダは手動で開く（向きは見ない） ({Names(manualOpened)})");
        var reloaded = realLoader.LoadAsync(manualDir, true, SortMode.Size, new SortPreference(SortMode.Size, false)).GetAwaiter().GetResult();
        check(reloaded?.Mode == SortMode.Size, $"読み込み: 読み直しは今の並び順のまま ({Names(reloaded)})");

        // ---- サブフォルダの一覧 ----
        Directory.CreateDirectory(dir);
        foreach (var name in new[] { "img10", "img2", "Album" }) Directory.CreateDirectory(Path.Combine(dir, name));
        var hidden = Directory.CreateDirectory(Path.Combine(dir, ".cache"));
        hidden.Attributes |= FileAttributes.Hidden;
        File.WriteAllText(Path.Combine(dir, "file.jpg"), "x");
        var subs = FolderListing.ListSubfolders(dir).Select(d => d.Name).ToArray();
        check(subs.SequenceEqual(new[] { "Album", "img2", "img10" }), $"サブフォルダは名前順・隠しフォルダとファイルは除く ({string.Join(",", subs)})");
        check(FolderListing.ListSubfolders(Path.Combine(dir, "nothing")).Count == 0, "存在しないフォルダは空（例外にしない）");

        // ---- 画像以外のファイル・隠しファイルの表示（設定） ----
        File.WriteAllText(Path.Combine(dir, "memo.txt"), "x");
        File.WriteAllText(Path.Combine(dir, "secret.txt"), "x");
        File.SetAttributes(Path.Combine(dir, "secret.txt"), FileAttributes.Hidden);
        File.WriteAllText(Path.Combine(dir, "desktop.ini"), "x");
        File.SetAttributes(Path.Combine(dir, "desktop.ini"), FileAttributes.Hidden | FileAttributes.System);
        using (var zip = System.IO.Compression.ZipFile.Open(Path.Combine(dir, "book.zip"), System.IO.Compression.ZipArchiveMode.Create))
        {
            zip.CreateEntry("001.jpg");
            zip.CreateEntry("readme.txt");
        }
        string[] Files() => FolderListing.ListFiles(dir).Select(f => f.Name).ToArray();
        string[] InZip() => ImageViewer.Core.Archives.ZipStore.List(Path.Combine(dir, "book.zip"), "").Images.Select(f => f.Name).ToArray();
        try
        {
            check(Files().SequenceEqual(new[] { "file.jpg" }) && InZip().SequenceEqual(new[] { "001.jpg" }), "一覧: いつもは画像だけ（ZIP の中も）");
            FolderListing.ShowOtherFiles = true;
            var all = FolderListing.ListFiles(dir);
            check(all.Select(f => f.Name).SequenceEqual(new[] { "file.jpg", "memo.txt" }) && all[0].IsImage && !all[1].IsImage,
                $"一覧: 画像以外のファイルも出す設定（隠しファイル・ZIP は出さない。画像かどうかを見分ける） ({string.Join(",", Files())})");
            check(InZip().OrderBy(n => n).SequenceEqual(new[] { "001.jpg", "readme.txt" }), "一覧: ZIP の中も画像以外のファイルを出す");
            check(ImageViewer.App.Filer.FolderWatcher.Relevant("memo.txt") && ImageViewer.App.Filer.FolderWatcher.Relevant("notes.tmp"),
                "見張り: 画像以外のファイルも出す設定なら、その変化でも読み直す（ほかのアプリの .tmp も）");
            check(!ImageViewer.App.Filer.FolderWatcher.Relevant($"a.jpg.{Guid.NewGuid():N}.tmp") && !ImageViewer.App.Filer.FolderWatcher.Relevant("~ivren_ab12_0.tmp"),
                "見張り: このアプリが保存・名前の変更の途中に置く一時ファイルでは読み直さない");
            FolderListing.ShowHidden = true;
            check(Files().SequenceEqual(new[] { "file.jpg", "memo.txt", "secret.txt" }), $"一覧: 隠しファイルも出す設定（システムファイルは出さない） ({string.Join(",", Files())})");
            check(FolderListing.ListSubfolders(dir).Any(d => d.Name == ".cache"), "一覧: 隠しフォルダも出す設定");
            FolderListing.ShowOtherFiles = false;
            check(Files().SequenceEqual(new[] { "file.jpg" }), "一覧: 隠しファイルの設定だけでは、画像以外のファイルは出さない");
        }
        finally
        {
            FolderListing.ShowOtherFiles = FolderListing.ShowHidden = false;
            ImageViewer.Core.Archives.ZipStore.CloseAll();
        }

        // ---- 削除の確認（フォルダは中身ごと消えるので 1 つでも聞く） ----
        string Confirm(params string[] names) => ImageViewer.App.Commands.DeleteCommand.ConfirmMessage(names.Select(n => Path.Combine(dir, n)).ToList()) ?? "";
        check(Confirm("file.jpg") == "" && Confirm("book.zip") == "", "削除: 画像 1 枚・ZIP 1 つは聞かずにごみ箱へ");
        check(Confirm("file.jpg", "memo.txt").Contains("2 件のファイル"), $"削除: 複数なら聞く（{Confirm("file.jpg", "memo.txt")}）");
        check(Confirm("img2").Contains("フォルダー「img2」を中身ごと"), $"削除: フォルダーは 1 つでも聞く（{Confirm("img2")}）");
        check(Confirm("img2", "Album", "file.jpg").Contains("3 件（フォルダー 2 個を含む）"), $"削除: フォルダーを含む複数（{Confirm("img2", "Album", "file.jpg")}）");

        check(FolderListing.Parent(Path.Combine(dir, "img2")) == Path.GetFullPath(dir).TrimEnd('\\'), "上のフォルダ");
        check(FolderListing.Parent(@"C:\") == null, "ドライブのルートの上は無い");

        // ---- アドレスバーの入力 ----
        check(FolderListing.Normalize($"  \"{Path.Combine(dir, "img2")}\"  ") == Path.Combine(dir, "img2"), "前後の空白・引用符を除く");
        check(FolderListing.Normalize("%TEMP%")?.TrimEnd('\\') == Path.GetTempPath().TrimEnd('\\'), "環境変数を展開");
        check(FolderListing.Normalize("c:") == @"c:\", "ドライブ名だけ（C:）はルート");
        check(FolderListing.Normalize("img2") == null, "相対パスは受け付けない");
        check(FolderListing.Normalize(Path.Combine(dir, "nope")) == null && FolderListing.Normalize(Path.Combine(dir, "file.jpg")) == null,
            "無いフォルダ・ファイルは null");
        check(FolderListing.Normalize("C:\\a<b") == null && FolderListing.Normalize("") == null, "不正な文字・空は null");

        // ---- 設定（ホームフォルダ） ----
        string settingsPath = Path.Combine(dir, "conf", "settings.json");
        var store = new ImageViewer.Core.Settings.SettingsStore(settingsPath);
        check(store.Load().HomeFolder == null, "設定ファイルが無ければ初期値（ホーム未設定）");
        store.Save(new ImageViewer.Core.Settings.AppSettings { HomeFolder = @"D:\写真" });
        check(store.Load().HomeFolder == @"D:\写真" && !File.Exists(settingsPath + ".tmp"), "保存して読める（一時ファイルは残らない）");
        store.Save(new ImageViewer.Core.Settings.AppSettings { HomeFolder = @"E:\" });
        check(store.Load().HomeFolder == @"E:\", "上書き保存");
        check(store.Load().OpenLastFolder == null && store.Load().LastFolder == null, "前回のフォルダを開く設定は既定でオフ");
        store.Save(new ImageViewer.Core.Settings.AppSettings { OpenLastFolder = true, LastFolder = @"D:\写真\2024" });
        check(store.Load() is { OpenLastFolder: true, LastFolder: @"D:\写真\2024" }, "前回のフォルダとその設定を保存して読める");
        File.WriteAllText(settingsPath, "{ 壊れた");
        check(store.Load().HomeFolder == null, "壊れた設定ファイルは初期値で読む（起動できなくならない）");

        // ---- フォルダー名の変更に合わせたパスの付け替え ----
        check(FolderListing.Retarget(@"C:\写真", @"c:\写真\", @"C:\画像") == @"C:\画像"
              && FolderListing.Retarget(@"C:\写真\2024\旅行", @"C:\写真", @"C:\画像\") == @"C:\画像\2024\旅行",
            "付け替え: 自分自身と中（大文字小文字・末尾の区切りは無視）");
        check(FolderListing.Retarget(@"C:\写真2", @"C:\写真", @"C:\画像") == null && FolderListing.Retarget(@"D:\x", @"C:\写真", @"C:\画像") == null,
            "付け替え: 名前の前方一致だけのもの・関係ないものは null");

        // ---- 移動 / コピー先の判定 ----
        check(FolderListing.IsDirectlyIn(@"C:\写真\a.jpg", @"c:\写真\") && !FolderListing.IsDirectlyIn(@"C:\写真\sub\a.jpg", @"C:\写真"),
            "直下にあるか（大文字小文字・末尾の区切りは無視、孫は含まない）");
        check(FolderListing.IsDirectlyIn(@"C:\a.jpg", @"C:\"), "ドライブのルート直下");
        check(FolderListing.IsSameOrInside(@"C:\写真\sub", @"C:\写真") && FolderListing.IsSameOrInside(@"C:\写真", @"C:\写真\")
              && !FolderListing.IsSameOrInside(@"C:\写真2", @"C:\写真"), "自分自身・自分の中か（名前の前方一致だけでは中と見なさない）");
        check(FolderListing.SameVolume(@"C:\a\b.jpg", @"c:\x") && !FolderListing.SameVolume(@"C:\a.jpg", @"D:\x"), "同じドライブか");
        check(FolderListing.LooksLikePath(@"C:\x") && FolderListing.LooksLikePath(@"\\server\share") && !FolderListing.LooksLikePath("旅行"),
            "パスらしい入力か");

        // ---- 最近の移動先 ----
        var recent = new ImageViewer.Core.Settings.AppSettings();
        for (int i = 0; i < 12; i++) recent = recent.WithRecentDestination($@"C:\f{i}");
        recent = recent.WithRecentDestination(@"c:\F5");
        check(recent.RecentDestinations!.Count == ImageViewer.Core.Settings.AppSettings.MaxRecentDestinations
              && recent.RecentDestinations[0] == @"c:\F5" && recent.RecentDestinations.Count(f => f.Equals(@"C:\f5", StringComparison.OrdinalIgnoreCase)) == 1
              && recent.RecentDestinations[1] == @"C:\f11",
            "最近の移動先: 新しい順・同じものは 1 つ・上限 10 件");

        // ---- お気に入り ----
        var fav = FavoriteFolders.Add(null, @"C:\写真\")!;
        fav = FavoriteFolders.Add(fav, @"D:\仕事")!;
        fav = FavoriteFolders.Add(fav, @"E:\")!;
        check(fav.SequenceEqual(new[] { @"C:\写真", @"D:\仕事", @"E:\" }), "お気に入り: 登録した順に末尾へ（末尾の区切りは外す。ドライブのルートはそのまま）");
        check(FavoriteFolders.Add(fav, @"c:\写真") == null && FavoriteFolders.Contains(fav, @"C:\写真\") && FavoriteFolders.IndexOf(fav, @"d:\仕事") == 1,
            "お気に入り: 同じフォルダ（大文字小文字・末尾の区切りは無視）は 2 つ入れない");
        check(FavoriteFolders.Move(fav, @"E:\", -1)!.SequenceEqual(new[] { @"C:\写真", @"E:\", @"D:\仕事" })
              && FavoriteFolders.Move(fav, @"C:\写真", -1) == null && FavoriteFolders.Move(fav, @"E:\", +1) == null
              && FavoriteFolders.Move(fav, @"C:\無い", +1) == null,
            "お気に入り: 上へ / 下へ（端より先・入っていないものは動かさない）");
        check(FavoriteFolders.Remove(fav, @"D:\仕事\")!.SequenceEqual(new[] { @"C:\写真", @"E:\" }) && FavoriteFolders.Remove(fav, @"C:\無い") == null,
            "お気に入り: 外す（入っていなければ null）");
        check(FavoriteFolders.Retarget(fav, @"C:\写真", @"C:\画像")!.SequenceEqual(new[] { @"C:\画像", @"D:\仕事", @"E:\" })
              && FavoriteFolders.Retarget(new[] { @"C:\写真\2024" }, @"C:\写真", @"C:\画像")!.Single() == @"C:\画像\2024"
              && FavoriteFolders.Retarget(fav, @"C:\写", @"C:\x") == null,
            "お気に入り: フォルダー名の変更で付け替える（自分自身と中。関係なければ null）");
        var full = Enumerable.Range(0, FavoriteFolders.Max).Select(i => $@"C:\f{i}").ToList();
        check(FavoriteFolders.Add(full, @"C:\もう1つ") == null, $"お気に入り: 上限（{FavoriteFolders.Max} 件）を超えては入れない");
        check(FavoriteFolders.Label(@"C:\写真\旅行\") == "旅行" && FavoriteFolders.Label(@"E:\") == @"E:\", "お気に入り: 名前はフォルダ名（ドライブはパスのまま）");
        store.Save(new ImageViewer.Core.Settings.AppSettings { Favorites = fav, Terminal = "wt" });
        check(store.Load() is { Favorites: { Count: 3 } loaded, Terminal: "wt" } && loaded.SequenceEqual(fav), "お気に入りと PowerShell の開き方を保存して読める");
    }
}
