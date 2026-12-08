// お気に入りのフォルダ（設定の AppSettings.Favorites）の並びを変える操作。
// 並びは登録した順で、先頭から 9 つは Ctrl+1〜9 で開ける。同じフォルダ（大文字小文字・末尾の区切りは無視）は 2 つ入れない
namespace ImageViewer.Core.Navigation;

public static class FavoriteFolders
{
    /// <summary>登録できる数の上限（設定ファイルを小さく保つ。ツリーに並べて見渡せる数）</summary>
    public const int Max = 50;

    /// <summary>Ctrl+数字で開ける数（Ctrl+1〜9）</summary>
    public const int ShortcutCount = 9;

    private static string Key(string path) => Path.TrimEndingDirectorySeparator(path);

    private static bool Same(string a, string b) => string.Equals(Key(a), Key(b), StringComparison.OrdinalIgnoreCase);

    public static int IndexOf(IReadOnlyList<string>? favorites, string folder)
    {
        if (favorites == null) return -1;
        for (int i = 0; i < favorites.Count; i++)
            if (Same(favorites[i], folder)) return i;
        return -1;
    }

    public static bool Contains(IReadOnlyList<string>? favorites, string folder) => IndexOf(favorites, folder) >= 0;

    /// <summary>末尾に加えた並び（もう入っている・上限に達しているなら null）</summary>
    public static IReadOnlyList<string>? Add(IReadOnlyList<string>? favorites, string folder)
    {
        var list = favorites ?? Array.Empty<string>();
        if (Contains(list, folder) || list.Count >= Max) return null;
        return list.Append(Key(folder)).ToList();
    }

    /// <summary>外した並び（入っていなければ null）</summary>
    public static IReadOnlyList<string>? Remove(IReadOnlyList<string>? favorites, string folder)
    {
        int i = IndexOf(favorites, folder);
        if (i < 0) return null;
        var list = favorites!.ToList();
        list.RemoveAt(i);
        return list;
    }

    /// <summary>delta（-1 で 1 つ上、+1 で 1 つ下）だけ動かした並び（入っていない・端より先へは動かせないなら null）</summary>
    public static IReadOnlyList<string>? Move(IReadOnlyList<string>? favorites, string folder, int delta)
    {
        int i = IndexOf(favorites, folder), j = i + delta;
        if (i < 0 || j < 0 || j >= favorites!.Count) return null;
        var list = favorites.ToList();
        (list[i], list[j]) = (list[j], list[i]);
        return list;
    }

    /// <summary>フォルダー名の変更に合わせて付け替えた並び（変わるものが無ければ null）</summary>
    public static IReadOnlyList<string>? Retarget(IReadOnlyList<string>? favorites, string oldPath, string newPath)
    {
        if (favorites == null) return null;
        bool changed = false;
        var list = favorites.Select(f =>
        {
            if (FolderListing.Retarget(f, oldPath, newPath) is not string moved) return f;
            changed = true;
            return moved;
        }).ToList();
        return changed ? list : null;
    }

    /// <summary>ツリー・メニューに出す名前（フォルダ名。ドライブのルートならパスのまま）</summary>
    public static string Label(string folder)
    {
        string name = Path.GetFileName(Key(folder));
        return name.Length > 0 ? name : folder;
    }
}
