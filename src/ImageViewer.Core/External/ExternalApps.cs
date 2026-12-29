// 登録した外部アプリ（画像編集ソフトなど）で画像を開く。何を起動するかはここで決め、起動そのものは App の OpenInAppCommand が行う
using System.Text.RegularExpressions;
using ImageViewer.Core.Terminal;

namespace ImageViewer.Core.External;

/// <summary>登録した外部アプリ（表示名・exe のパスか StoreApps.ToPath の ID・引数。引数が空なら、画像のパスだけを渡す）</summary>
public sealed record ExternalApp(string Name, string Path, string? Arguments = null);

public static partial class ExternalApps
{
    /// <summary>登録できる数</summary>
    public const int Max = 30;

    /// <summary>先頭からこの数までは Alt+1〜9 で開ける</summary>
    public const int ShortcutCount = 9;

    /// <summary>引数の中で、選んだ画像すべてに置き換わる印（まとめて 1 回だけ起動する）</summary>
    public const string AllFiles = "{files}";

    /// <summary>引数の中で、画像 1 枚に置き換わる印（画像の数だけ起動する）</summary>
    public const string OneFile = "{file}";

    /// <summary>Windows のコマンドラインの上限（32767 文字）より少し短くした長さ</summary>
    private const int MaxCommandLine = 32000;

    /// <summary>設定ファイルから読んだものを使える形にする（パスの無い項目を除き、名前が無ければ exe の名前にする）</summary>
    public static IReadOnlyList<ExternalApp> Normalize(IReadOnlyList<ExternalApp>? apps) =>
        (apps ?? Array.Empty<ExternalApp>())
            .Where(a => !string.IsNullOrWhiteSpace(a?.Path))
            .Select(a => string.IsNullOrWhiteSpace(a.Name) ? a with { Name = System.IO.Path.GetFileNameWithoutExtension(a.Path) } : a)
            .Take(Max).ToList();

    /// <summary>画像の渡し方が決まっているアプリの引数（知らないアプリは null = 画像のパスだけを渡す）</summary>
    public static string? DefaultArguments(string path) =>
        System.IO.Path.GetFileName(path).Equals("ShareX.exe", StringComparison.OrdinalIgnoreCase)
        || StoreApps.IdOf(path)?.EndsWith("!ShareX", StringComparison.OrdinalIgnoreCase) == true // ストア版
            ? $"-ImageEditor {OneFile}" // 付けないと、画像エディターではなくアップロードになる
            : null;

    /// <summary>
    /// 起動ごとの引数（返した数だけ起動する）。{file} があれば画像ごとに 1 回、無ければまとめて 1 回。
    /// どちらの印も無ければ、画像のパスを最後に付ける
    /// </summary>
    public static IReadOnlyList<string> BuildArguments(ExternalApp app, IReadOnlyList<string> files)
    {
        if (files.Count == 0) return Array.Empty<string>();
        string template = app.Arguments?.Trim() ?? "";
        if (!Placeholder().IsMatch(template)) template = $"{template} {AllFiles}".TrimStart();
        string all = string.Join(' ', files.Select(TerminalLauncher.QuoteArgument));
        // 印を " で囲んで書いてあっても、二重に囲まないように " ごと置き換える
        string Fill(string one) => Placeholder().Replace(template, m => m.Value.Contains(AllFiles) ? all : one);

        var result = template.Contains(OneFile)
            ? files.Select(f => Fill(TerminalLauncher.QuoteArgument(f))).ToList()
            : new List<string> { Fill("") };
        if (result.Any(a => a.Length + app.Path.Length > MaxCommandLine))
            throw new InvalidOperationException("画像が多すぎて、一度に渡せません。枚数を減らしてください。");
        return result;
    }

    [GeneratedRegex(@"""\{files?\}""|\{files?\}")]
    private static partial Regex Placeholder();
}
