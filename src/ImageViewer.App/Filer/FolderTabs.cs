// フォルダのタブの状態。画面の部品（一覧・1 枚表示など）は共用で、タブごとに覚えるのは場所・履歴・一覧の状態だけ
using ImageViewer.App.Grid;
using ImageViewer.Core.Navigation;

namespace ImageViewer.App.Filer;

public sealed class FolderTab
{
    public NavigationHistory History { get; } = new();

    /// <summary>開いているフォルダ（まだ何も開いていなければ null）</summary>
    public string? Folder { get; set; }

    /// <summary>ほかのタブへ移ったときの一覧の状態（選択・チェック・スクロール位置）</summary>
    public GridState? View { get; set; }

    /// <summary>閉じた（切り替えの読み込み中に閉じたタブを、読み終わってから出さないように）</summary>
    public bool Closed { get; internal set; }
}

/// <summary>開いているタブの並びと、今のタブ（いつも 1 つ以上ある）</summary>
public sealed class FolderTabs
{
    private readonly List<FolderTab> _items = new();

    public FolderTabs() => _items.Add(Active = new FolderTab());

    public IReadOnlyList<FolderTab> Items => _items;
    public FolderTab Active { get; private set; }
    public int ActiveIndex => _items.IndexOf(Active);

    /// <summary>今のタブにする。まだ並びに無い新しいタブは、今のタブの右に入れる。閉じたタブなら何もせず false</summary>
    public bool Activate(FolderTab tab)
    {
        if (tab.Closed) return false;
        if (!_items.Contains(tab)) _items.Insert(ActiveIndex + 1, tab);
        Active = tab;
        return true;
    }

    /// <summary>タブを閉じる。今のタブは閉じられない（先に After のタブへ移る）</summary>
    public bool Close(FolderTab tab)
    {
        if (tab == Active || !_items.Remove(tab)) return false;
        tab.Closed = true;
        return true;
    }

    /// <summary>tab を閉じたら出すタブ（右どなり、無ければ左どなり。ほかに無ければ null）</summary>
    public FolderTab? After(FolderTab tab)
    {
        int i = _items.IndexOf(tab);
        if (i < 0 || _items.Count < 2) return null;
        return i + 1 < _items.Count ? _items[i + 1] : _items[i - 1];
    }

    /// <summary>from から delta 個となりのタブ（端まで行ったら反対の端へ）</summary>
    public FolderTab Next(FolderTab from, int delta)
    {
        int i = Math.Max(0, _items.IndexOf(from)), n = _items.Count;
        return _items[((i + delta) % n + n) % n];
    }

    /// <summary>フォルダー名を変えた。すべてのタブの場所・履歴・一覧の状態を新しいパスに付け替える</summary>
    public void Retarget(string oldPath, string newPath)
    {
        foreach (var tab in _items)
        {
            tab.History.Retarget(oldPath, newPath);
            if (tab.Folder != null) tab.Folder = FolderListing.Retarget(tab.Folder, oldPath, newPath) ?? tab.Folder;
            tab.View = tab.View?.Retarget(oldPath, newPath);
        }
    }

    /// <summary>フォルダーを消した・移した。すべてのタブの履歴から外す（開いている場所は、そのタブへ移るときに確かめる）</summary>
    public void Remove(IReadOnlyCollection<string> paths)
    {
        foreach (var tab in _items) tab.History.Remove(paths);
    }
}
