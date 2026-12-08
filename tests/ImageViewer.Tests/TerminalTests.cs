// 「PowerShell で開く」（使うものの決め方・見つからないときの代わり・引数の作り方）の動作確認
using ImageViewer.Core.Terminal;

static class TerminalTests
{
    public static void Run(Action<bool, string> check, string dir)
    {
        // ---- 設定の文字列 ----
        check(TerminalLauncher.Parse(null) == TerminalKind.PowerShell7 && TerminalLauncher.Parse("何か") == TerminalKind.PowerShell7,
            "未設定・知らない値は PowerShell 7");
        check(TerminalLauncher.All.All(k => TerminalLauncher.Parse(TerminalLauncher.ToSetting(k)) == k) && TerminalLauncher.ToSetting(TerminalKind.PowerShell7) == null,
            "設定の文字列と行き来できる（既定の PowerShell 7 は書かない）");

        // ---- exe を探す ----
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Tools\pwsh.exe", @"C:\Apps\wt.exe" };
        check(TerminalLauncher.Find(TerminalKind.PowerShell7, files.Contains, @"C:\Windows;""C:\Tools"";;C:\Other") == @"C:\Tools\pwsh.exe",
            "PATH の中から探す（\" で囲んだ項目・空の項目があっても）");
        check(TerminalLauncher.Find(TerminalKind.WindowsTerminal, files.Contains, @"C:\Apps") == @"C:\Apps\wt.exe"
              && TerminalLauncher.Find(TerminalKind.WindowsTerminal, files.Contains, @"C:\Windows") == null,
            "PATH にも決まった場所にも無ければ null");

        // ---- 使うものを決める ----
        string? Only(TerminalKind k, params TerminalKind[] available) => available.Contains(k) ? $@"C:\{k}.exe" : null;
        string folder = Path.Combine(dir, "作業 フォルダ");
        var pwsh = TerminalLauncher.Plan(TerminalKind.PowerShell7, folder, k => Only(k, TerminalKind.PowerShell7, TerminalKind.WindowsPowerShell));
        check(pwsh is { Kind: TerminalKind.PowerShell7, FellBack: false, Arguments: "" } && pwsh.WorkingDirectory == folder,
            "PowerShell 7 は作業フォルダで開く（引数なし）");
        var fallback = TerminalLauncher.Plan(TerminalKind.PowerShell7, folder, k => Only(k, TerminalKind.WindowsPowerShell));
        check(fallback is { Kind: TerminalKind.WindowsPowerShell, FellBack: true }, "PowerShell 7 が無ければ Windows PowerShell");
        var wtMissing = TerminalLauncher.Plan(TerminalKind.WindowsTerminal, folder, k => Only(k, TerminalKind.PowerShell7));
        check(wtMissing is { Kind: TerminalKind.PowerShell7, FellBack: true }, "Windows Terminal が無ければ PowerShell 7");
        check(TerminalLauncher.Plan(TerminalKind.WindowsTerminal, folder, _ => null) == null, "どれも無ければ null");
        var wt = TerminalLauncher.Plan(TerminalKind.WindowsTerminal, folder, k => Only(k, TerminalKind.WindowsTerminal));
        check(wt is { Kind: TerminalKind.WindowsTerminal, FellBack: false } && wt.Arguments == $"-d \"{folder}\"",
            $"Windows Terminal は -d で開く場所を渡す（{wt?.Arguments}）");
        var semi = TerminalLauncher.Plan(TerminalKind.WindowsTerminal, @"C:\a;b", k => Only(k, TerminalKind.WindowsTerminal));
        check(semi?.Arguments == @"-d C:\a\;b", $"Windows Terminal: フォルダ名の ; は区切りにならないよう \\; にする（{semi?.Arguments}）");

        // ---- ZIP の中では、その ZIP があるフォルダ ----
        Directory.CreateDirectory(dir);
        string zip = Path.Combine(dir, "book.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create)) archive.CreateEntry("sub/a.jpg");
        check(TerminalLauncher.WorkingFolder(Path.Combine(zip, "sub")) == dir && TerminalLauncher.WorkingFolder(zip) == dir
              && TerminalLauncher.WorkingFolder(folder) == folder,
            "ZIP（の中）なら ZIP があるフォルダで開く。普通のフォルダはそのまま");

        // ---- 引数の囲み方 ----
        check(TerminalLauncher.QuoteArgument(@"C:\") == @"C:\" && TerminalLauncher.QuoteArgument(@"C:\a b\") == @"""C:\a b\\""",
            "空白が無ければそのまま。囲むときは末尾の \\ を倍にする（閉じる \" と読まれないように）");
        check(TerminalLauncher.QuoteArgument("") == "\"\"" && TerminalLauncher.QuoteArgument("a\"b") == @"""a\""b"""
              && TerminalLauncher.QuoteArgument(@"a\""b") == @"""a\\\""b""",
            "空は \"\"。\" は \\\" に、その前の \\ は倍に");
    }
}
