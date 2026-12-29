// 登録した外部アプリで画像を開く。設定で増減するので CommandRegistry には登録せず、MainForm がメニューと Alt+1〜9 から直接使う
using System.ComponentModel;
using System.Diagnostics;
using ImageViewer.Core.Archives;
using ImageViewer.Core.Commands;
using ImageViewer.Core.External;

namespace ImageViewer.App.Commands;

public sealed class OpenInAppCommand(IWin32Window owner, ExternalApp app) : ImageCommandBase, IWorksInArchive
{
    /// <summary>1 枚ずつ起動するアプリで、これより多いときは確かめる</summary>
    private const int ConfirmLaunches = 10;

    private const int ErrorCancelled = 1223, ErrorElevationRequired = 740;

    public override string Id => $"external:{app.Path}";
    public override string Name => $"{app.Name} で開く";

    public override async Task ExecuteAsync(CommandContext context)
    {
        if (StoreApps.IdOf(app.Path) == null && !File.Exists(app.Path))
            throw new FileNotFoundException($"アプリが見つかりません（移動・削除された可能性があります）。\n「外部アプリの登録」で場所を選び直してください。\n\n{app.Path}");

        // ZIP の中の画像は、一時フォルダへ書き出したものを渡す（アプリで上書きしても ZIP の中は変わらない）
        bool copied = context.Paths.Any(ArchivePath.IsInside);
        var files = copied ? await Task.Run(() => ArchiveExport.ToFiles(context.Paths)) : context.Paths;

        var launches = ExternalApps.BuildArguments(app, files);
        if (launches.Count > ConfirmLaunches
            && MessageBox.Show(owner, $"{app.Name} を {launches.Count} 回起動します（画像を 1 枚ずつ渡す設定のため）。続けますか？", "外部アプリで開く",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK)
            return;

        try
        {
            foreach (var arguments in launches) Start(arguments);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return; // 管理者として実行の確認でやめた
        }
        context.Host.Notify(copied
            ? $"{app.Name} で開きました（ZIP から取り出したコピーです。保存しても ZIP の中は変わりません）"
            : $"{app.Name} で {files.Count} 枚を開きました");
    }

    private void Start(string arguments)
    {
        if (StoreApps.IdOf(app.Path) is string id)
        {
            StoreApps.Launch(id, arguments);
            return;
        }
        var info = new ProcessStartInfo(app.Path, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(app.Path) ?? "" };
        try
        {
            Process.Start(info)?.Dispose();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorElevationRequired)
        {
            info.UseShellExecute = true; // 管理者の権限が要るアプリは、シェルから起動すると Windows が確かめる
            Process.Start(info)?.Dispose();
        }
    }
}
