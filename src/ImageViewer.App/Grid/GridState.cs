// 一覧の状態（タブを切り替えて戻ってきたときに元に戻す）。並びが変わってもよいように、番号ではなくパスで覚える
using ImageViewer.Core.Navigation;

namespace ImageViewer.App.Grid;

public sealed record GridState(IReadOnlyList<string> Selected, string? Focus, IReadOnlyList<string> Marked, int ScrollY)
{
    /// <summary>フォルダー名の変更に合わせてパスを付け替える</summary>
    public GridState Retarget(string oldPath, string newPath)
    {
        string Map(string p) => FolderListing.Retarget(p, oldPath, newPath) ?? p;
        return new(Selected.Select(Map).ToList(), Focus == null ? null : Map(Focus), Marked.Select(Map).ToList(), ScrollY);
    }
}
