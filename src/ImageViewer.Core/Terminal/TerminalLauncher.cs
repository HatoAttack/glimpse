// 今のフォルダで PowerShell を開く（PowerShell 7・Windows PowerShell・Windows Terminal から選ぶ）
// どれを使うかは設定（AppSettings.Terminal）に覚える。選んだものが見つからなければ PowerShell 7 → Windows PowerShell の順に代わりを使う
using ImageViewer.Core.Archives;

namespace ImageViewer.Core.Terminal;

public enum TerminalKind
{
    /// <summary>PowerShell 7（pwsh.exe。既定）</summary>
    PowerShell7,
    /// <summary>Windows に付いてくる PowerShell 5.1（powershell.exe）</summary>
    WindowsPowerShell,
    /// <summary>Windows Terminal（wt.exe。既定のプロファイルで開く）</summary>
    WindowsTerminal,
}

/// <summary>起動するもの（実際に使う種類・exe・引数・作業フォルダ）と、選んだものの代わりを使ったか</summary>
public sealed record TerminalStart(TerminalKind Kind, string FileName, string Arguments, string WorkingDirectory, bool FellBack);

public static class TerminalLauncher
{
    /// <summary>メニューに並べる順</summary>
    public static readonly IReadOnlyList<TerminalKind> All = new[] { TerminalKind.PowerShell7, TerminalKind.WindowsPowerShell, TerminalKind.WindowsTerminal };

    /// <summary>設定の文字列（"pwsh" / "powershell" / "wt"）から。null・知らない値は既定（PowerShell 7）</summary>
    public static TerminalKind Parse(string? setting) => setting switch
    {
        "powershell" => TerminalKind.WindowsPowerShell,
        "wt" => TerminalKind.WindowsTerminal,
        _ => TerminalKind.PowerShell7,
    };

    /// <summary>設定に書く文字列（既定の PowerShell 7 は null = 書かない）</summary>
    public static string? ToSetting(TerminalKind kind) => kind switch
    {
        TerminalKind.WindowsPowerShell => "powershell",
        TerminalKind.WindowsTerminal => "wt",
        _ => null,
    };

    public static string DisplayName(TerminalKind kind) => kind switch
    {
        TerminalKind.PowerShell7 => "PowerShell 7",
        TerminalKind.WindowsPowerShell => "Windows PowerShell",
        _ => "Windows Terminal",
    };

    /// <summary>
    /// 開くフォルダ。ZIP の中を開いているときは、その ZIP があるフォルダ（ZIP の中は作業フォルダにできない）
    /// </summary>
    public static string WorkingFolder(string folder) =>
        ArchivePath.TrySplit(folder, out string archive, out _) ? Path.GetDirectoryName(archive) ?? folder : folder;

    /// <summary>exe を探す（見つからなければ null）。PATH の中と、決まった場所を見る</summary>
    public static string? Find(TerminalKind kind) => Find(kind, File.Exists, Environment.GetEnvironmentVariable("PATH"));

    public static string? Find(TerminalKind kind, Func<string, bool> exists, string? pathVariable)
    {
        string exe = kind switch
        {
            TerminalKind.PowerShell7 => "pwsh.exe",
            TerminalKind.WindowsPowerShell => "powershell.exe",
            _ => "wt.exe",
        };
        foreach (var dir in (pathVariable ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string candidate = Path.Combine(Environment.ExpandEnvironmentVariables(dir.Trim('"')), exe);
            if (exists(candidate)) return candidate;
        }
        // PATH に無くても、いつもの場所に入っていることがある
        string? known = kind switch
        {
            TerminalKind.PowerShell7 => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", exe),
            TerminalKind.WindowsPowerShell => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", exe),
            // Microsoft Store のアプリの実行エイリアス（PATH から外していても、ここにある）
            _ => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", exe),
        };
        return Path.IsPathRooted(known) && exists(known) ? known : null;
    }

    /// <summary>
    /// 起動するものを決める。選んだものが見つからなければ PowerShell 7 → Windows PowerShell の順に代わりを使う（どれも無ければ null）
    /// </summary>
    public static TerminalStart? Plan(TerminalKind preferred, string folder, Func<TerminalKind, string?> find)
    {
        string dir = WorkingFolder(folder);
        foreach (var kind in new[] { preferred, TerminalKind.PowerShell7, TerminalKind.WindowsPowerShell }.Distinct())
        {
            if (find(kind) is not string exe) continue;
            // Windows Terminal は自分の作業フォルダではなく -d で開く場所を決める（既定のプロファイルの開始フォルダより優先される）。
            // PowerShell は作業フォルダのまま始まる
            string args = kind == TerminalKind.WindowsTerminal ? $"-d {QuoteArgument(EscapeForWindowsTerminal(dir))}" : "";
            return new TerminalStart(kind, exe, args, dir, kind != preferred);
        }
        return null;
    }

    /// <summary>Windows Terminal は ; をコマンドの区切りとして読むので、フォルダ名の ; は \; にする</summary>
    private static string EscapeForWindowsTerminal(string path) => path.Replace(";", @"\;");

    /// <summary>
    /// コマンドラインの 1 つの引数として渡せる形にする（空白があれば " で囲み、" の前と末尾の \ を数えて逃がす。
    /// C:\ のようなドライブのルートで、閉じる " が \" と読まれないように）
    /// </summary>
    public static string QuoteArgument(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
        var sb = new System.Text.StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            // " の直前の \ は倍にし、" 自体も \ で逃がす
            sb.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes);
            backslashes = 0;
            sb.Append(c);
        }
        // 閉じる " の直前の \ も倍にする
        sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }
}
