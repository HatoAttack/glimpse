// フォルダのタブ（並び・履歴・閉じる）と、タブを切り替えたときの一覧の状態の保存と復元の動作確認
using System.Drawing;
using System.Windows.Forms;
using ImageViewer.App.Filer;
using ImageViewer.App.Grid;
using ImageViewer.Core.Imaging;
using ImageViewer.Core.Thumbnails;

static class TabTests
{
    public static void Run(Action<bool, string> check)
    {
        var tabs = new FolderTabs();
        var a = tabs.Active;
        check(tabs.Items.Count == 1 && !tabs.Close(a) && tabs.After(a) == null, "タブ: 最初は 1 つで、最後の 1 つは閉じられない");
        FolderTab b = new(), c = new();
        tabs.Activate(b);
        tabs.Activate(a);
        tabs.Activate(c);
        check(tabs.Items.SequenceEqual(new[] { a, c, b }) && tabs.Active == c, "タブ: 新しいタブは今のタブの右に入る");
        check(tabs.Next(b, 1) == a && tabs.Next(a, -1) == b && tabs.Next(a, 1) == c, "タブ: 次・前は端まで行くと反対の端へ");
        check(tabs.After(c) == b && tabs.After(b) == c, "タブ: 閉じた後は右どなり、無ければ左どなり");
        check(!tabs.Close(c) && tabs.Close(b) && !tabs.Activate(b) && tabs.Active == c && tabs.Items.Count == 2,
            "タブ: 閉じたタブには、読み込みが後から終わっても切り替わらない");

        a.History.Navigate(@"C:\写真\旅行");
        a.History.Navigate(@"C:\写真");
        c.History.Navigate(@"C:\別");
        check(!c.History.CanGoBack && a.History.CanGoBack, "タブ: 戻る / 進む はタブごと");
        a.Folder = @"C:\写真\旅行";
        a.View = new GridState(new[] { @"C:\写真\旅行\1.jpg" }, null, new[] { @"C:\写真\旅行\2.jpg" }, 5);
        tabs.Retarget(@"C:\写真", @"C:\画像");
        check(a.Folder == @"C:\画像\旅行" && a.View!.Selected[0] == @"C:\画像\旅行\1.jpg" && a.View.Marked[0] == @"C:\画像\旅行\2.jpg"
            && a.History.Current == @"C:\画像", "タブ: フォルダー名の変更を、見ていないタブにも反映する");
        tabs.Remove(new[] { @"C:\画像\旅行" });
        check(!a.History.CanGoBack, "タブ: 消したフォルダーを、見ていないタブの履歴からも外す");

        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { GridStateTest(check); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        check(error == null, $"タブ: 一覧の状態の確認で例外なし {error}");
    }

    private static void GridStateTest(Action<bool, string> check)
    {
        using var service = new ThumbnailService(64, 1_000_000, new WindowsFormsSynchronizationContext(), (_, _) => new Bitmap(1, 1), workers: 1);
        using var grid = new ThumbnailGrid(service) { Size = new Size(400, 300) };
        ImageFile[] Files(string dir, int n) => Enumerable.Range(0, n).Select(i => ImageFile.From(new FileInfo($@"{dir}\{i:00}.jpg"))).ToArray();
        var first = Files(@"C:\none1", 40);
        grid.SetContents(Array.Empty<DirectoryInfo>(), first);
        grid.SelectImage(5);
        grid.ToggleImageMark(3);
        grid.ToggleImageMark(7);
        grid.SelectImage(30); // 見える位置までスクロールする
        var state = grid.CaptureState();
        check(state.ScrollY > 0, "タブ: スクロール位置を覚える");

        grid.SetContents(Array.Empty<DirectoryInfo>(), Files(@"C:\none2", 2));
        check(grid.SelectedCount == 0 && grid.MarkedCount == 0 && grid.CaptureState().ScrollY == 0, "タブ: 別のタブの選択・チェックは混ざらない");

        // 見ていない間に 07 が消えた
        grid.SetContents(Array.Empty<DirectoryInfo>(), first.Where(f => f.Name != "07.jpg").ToArray(), restore: state);
        var back = grid.CaptureState();
        check(back.Selected.SequenceEqual(new[] { @"C:\none1\30.jpg" }) && back.Focus == state.Focus && back.ScrollY == state.ScrollY
            && back.Marked.SequenceEqual(new[] { @"C:\none1\03.jpg" }), "タブ: 戻ると選択・チェック・スクロール位置が戻る（消えた画像は外す）");
    }
}
