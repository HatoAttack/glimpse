// 外部アプリで開く（引数の作り方・設定の読み書き・登録のダイアログ・実際の起動）の動作確認
using System.Diagnostics;
using System.Windows.Forms;
using ImageViewer.App.Commands;
using ImageViewer.App.Dialogs;
using ImageViewer.Core.Commands;
using ImageViewer.Core.External;
using ImageViewer.Core.Settings;

static class ExternalAppTests
{
    public static void Run(Action<bool, string> check, string dir)
    {
        // ---- 引数 ----
        string[] files = { @"C:\a b\1.jpg", @"C:\c\{file}.png" };
        string Args(string? template) => string.Join(" | ", ExternalApps.BuildArguments(new ExternalApp("x", @"C:\x.exe", template), files));
        const string both = @"""C:\a b\1.jpg"" C:\c\{file}.png";
        check(Args(null) == both && Args("  ") == both, $"外部アプリ: 引数が空なら、画像をまとめて渡す（{Args(null)}）");
        check(Args("-edit") == "-edit " + both, "外部アプリ: 印が無ければ、画像を最後に付ける");
        check(Args("-i {files} -x") == $"-i {both} -x", "外部アプリ: {files} は画像すべて");
        check(Args("-e {file}") == @"-e ""C:\a b\1.jpg"" | -e C:\c\{file}.png", "外部アプリ: {file} は画像ごとに起動（名前の中の {file} は置き換えない）");
        check(Args("\"{file}\"") == @"""C:\a b\1.jpg"" | C:\c\{file}.png", "外部アプリ: \" で囲んだ印も二重に囲まない");
        check(ExternalApps.BuildArguments(new ExternalApp("x", @"C:\x.exe"), Array.Empty<string>()).Count == 0, "外部アプリ: 画像が無ければ起動しない");
        bool tooLong = false;
        try { ExternalApps.BuildArguments(new ExternalApp("x", @"C:\x.exe"), Enumerable.Repeat(@"C:\" + new string('a', 200), 200).ToList()); }
        catch (InvalidOperationException) { tooLong = true; }
        check(tooLong, "外部アプリ: コマンドラインの上限を超えるときは起動せずに知らせる");
        check(ExternalApps.DefaultArguments(@"C:\Program Files\ShareX\sharex.exe") == "-ImageEditor {file}" && ExternalApps.DefaultArguments(@"C:\x.exe") == null,
            "外部アプリ: ShareX は画像エディターで開く引数を初めから入れる");

        // ---- 候補のパス ----
        string storeExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps", "Paint_1.2.3", "mspaint.exe");
        check(InstalledApps.StablePath(storeExe, _ => true) is string alias && alias.EndsWith(@"Microsoft\WindowsApps\mspaint.exe") && !alias.Contains("1.2.3")
              && InstalledApps.StablePath(storeExe, _ => false) == null && InstalledApps.StablePath(@"C:\x.exe", _ => false) == @"C:\x.exe",
            "外部アプリ: ストアのアプリは、更新で変わらないエイリアスのパスにする（無ければ候補に出さない）");

        // ---- ストアのアプリ ----
        string shareX = StoreApps.ToPath("19568ShareX.ShareX_egrzcvs15399j!ShareX");
        check(StoreApps.IdOf(shareX) == "19568ShareX.ShareX_egrzcvs15399j!ShareX" && StoreApps.IdOf(@"C:\x.exe") == null, "外部アプリ: ストアのアプリは ID で覚える");
        check(ExternalApps.DefaultArguments(shareX) == "-ImageEditor {file}", "外部アプリ: ストア版の ShareX も画像エディターで開く");
        Directory.CreateDirectory(dir);
        string manifest = Path.Combine(dir, "AppxManifest.xml");
        File.WriteAllText(manifest, """
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10" xmlns:uap10="http://schemas.microsoft.com/appx/manifest/uap/windows10/10">
              <Applications>
                <Application Id="Desktop" EntryPoint="Windows.FullTrustApplication" />
                <Application Id="Classic" uap10:RuntimeBehavior="packagedClassicApp" />
                <Application Id="Uwp" EntryPoint="App.App" />
              </Applications>
            </Package>
            """);
        check(StoreApps.TakesArguments(manifest, "Desktop") && StoreApps.TakesArguments(manifest, "Classic") && !StoreApps.TakesArguments(manifest, "Uwp")
              && !StoreApps.TakesArguments(Path.Combine(dir, "none.xml"), "Desktop"), "外部アプリ: 引数を受け取れるストアのアプリだけを候補にする");

        // ---- 設定 ----
        Directory.CreateDirectory(dir);
        string json = Path.Combine(dir, "settings.json");
        var store = new SettingsStore(json);
        store.Save(new AppSettings { ExternalApps = new[] { new ExternalApp("編集", @"C:\e.exe", "{file}") } });
        check(store.Load().ExternalApps is [{ Name: "編集", Path: @"C:\e.exe", Arguments: "{file}" }], "外部アプリ: 設定に保存して読み戻せる");
        File.WriteAllText(json, """{ "ExternalApps": [ null, { "Name": "パスなし" }, { "Path": "C:\\tool.exe" } ] }""");
        check(ExternalApps.Normalize(store.Load().ExternalApps) is [{ Name: "tool" }] && ExternalApps.Normalize(null).Count == 0,
            "外部アプリ: 欠けた項目は除き、名前が無ければ exe の名前");

        RunSta(check, dir);
    }

    private static void RunSta(Action<bool, string> check, string dir)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var found = InstalledApps.FindImageApps();
                check(found.All(a => File.Exists(a.Path) && a.Name.Length > 0), $"外部アプリ: Windows に登録されたアプリを候補に出せる（{found.Count} 件）");
                var store = StoreApps.FindAll();
                check(store.All(a => StoreApps.IdOf(a.Path) != null && a.Name.Length > 0), $"外部アプリ: ストアのアプリを候補に出せる（{store.Count} 件）");
                bool failed = false;
                try { StoreApps.Launch("Glimpse.None_0000000000000!App", ""); } catch (Exception) { failed = true; }
                check(failed, "外部アプリ: 無くなったストアのアプリは、起動できないと知らせる");
                DialogScenario(check);
                LaunchScenario(check, dir);
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        check(error == null, $"外部アプリ: 最後まで動かせる{(error == null ? "" : $"（{error}）")}");
    }

    private static void DialogScenario(Action<bool, string> check)
    {
        using var dlg = new ExternalAppsDialog(new[] { new ExternalApp("A", @"C:\a.exe"), new ExternalApp("B", @"C:\b.exe") }, () => Array.Empty<ExternalApp>(), () => Array.Empty<ExternalApp>());
        dlg.StartPosition = FormStartPosition.Manual;
        dlg.Location = new Point(-4000, -4000);
        dlg.Show();
        IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(x => All(x).Prepend(x));
        Button Button(string text) => All(dlg).OfType<Button>().First(b => b.Text == text);
        TextBox Box(string name) => All(dlg).OfType<TextBox>().First(b => b.AccessibleName == name);
        var list = All(dlg).OfType<ListBox>().First();

        Button("下へ").PerformClick();
        check(dlg.Apps.Select(a => a.Name).SequenceEqual(new[] { "B", "A" }) && list.SelectedIndex == 1, "外部アプリの登録: 並べ替え（選んだまま動く）");
        Box("名前").Text = "A2";
        Box("引数").Text = "{file}";
        check(dlg.Apps[1] == new ExternalApp("A2", @"C:\a.exe", "{file}") && dlg.Apps[0].Name == "B" && ((string)list.Items[1]).EndsWith("A2"),
            "外部アプリの登録: 名前と引数の編集は、選んだアプリだけに入る");
        list.SelectedIndex = 0;
        check(Box("名前").Text == "B" && Box("引数").Text == "", "外部アプリの登録: 選び直すと欄が替わる");
        dlg.Add(new ExternalApp("C", @"C:\c.exe"));
        check(dlg.Apps.Count == 3 && list.SelectedIndex == 2, "外部アプリの登録: 追加したものを選ぶ");
        for (int i = 0; i < 3; i++) Button("削除").PerformClick();
        check(dlg.Apps.Count == 0 && !Button("削除").Enabled && !Box("名前").Enabled && Button("追加 ▾").Enabled, "外部アプリの登録: 全部消すと編集の欄は使えない");
    }

    /// <summary>テストの exe 自身を外部アプリに見立てて起動し、届いた引数をファイルに書かせる（Program.cs の先頭で受ける）</summary>
    private static void LaunchScenario(Action<bool, string> check, string dir)
    {
        string output = Path.Combine(dir, "受け 取り.txt"), image = Path.Combine(dir, "画 像 & 1.jpg");
        File.WriteAllText(image, "");
        var host = new Host();
        var app = new ExternalApp("受け取り", Environment.ProcessPath!, $"{EchoArgument} \"{output}\" {{files}}");
        new OpenInAppCommand(new Form(), app).ExecuteAsync(new CommandContext(new[] { image, @"C:\b.png" }, host)).GetAwaiter().GetResult();
        var wait = Stopwatch.StartNew();
        while (!File.Exists(output) && wait.ElapsedMilliseconds < 15000) Thread.Sleep(50);
        check(File.Exists(output) && File.ReadAllLines(output).SequenceEqual(new[] { image, @"C:\b.png" }), "外部アプリ: 空白や & のあるパスも、そのまま届く");
        check(host.Message == "受け取り で 2 枚を開きました", "外部アプリ: 開いたことを知らせる");

        bool missing = false;
        try { new OpenInAppCommand(new Form(), new ExternalApp("無い", Path.Combine(dir, "none.exe"))).ExecuteAsync(new CommandContext(new[] { image }, host)).GetAwaiter().GetResult(); }
        catch (FileNotFoundException) { missing = true; }
        check(missing, "外部アプリ: exe が無くなっていたら知らせる");
    }

    public const string EchoArgument = "--echo-arguments";

    /// <summary>LaunchScenario から起動されたとき: 残りの引数を書いて終わる</summary>
    public static bool Echo(string[] args)
    {
        if (args.Length < 2 || args[0] != EchoArgument) return false;
        File.WriteAllLines(args[1] + ".tmp", args.Skip(2));
        File.Move(args[1] + ".tmp", args[1]);
        return true;
    }

    private sealed class Host : ICommandHost
    {
        public string? Message;
        public string? CurrentFolder => null;
        public void Notify(string message) => Message = message;
        public void RequestRefresh() { }
        public void FilesRenamed(IReadOnlyList<ImageViewer.Core.Rename.RenameOp> ops) { }
        public void FilesRemoved(IReadOnlyList<string> paths) { }
        public Task FilesAddedAsync(string folder, IReadOnlyList<string> paths) => Task.CompletedTask;
    }
}
