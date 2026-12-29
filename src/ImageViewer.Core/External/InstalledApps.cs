// 画像を開けるアプリとして Windows に登録されているものを調べる（外部アプリを登録するときの候補）
// エクスプローラーの「プログラムから開く」と同じ一覧から、更新しても変わらない exe のパスが分かるものだけを使う
using System.Runtime.InteropServices;

namespace ImageViewer.Core.External;

public static class InstalledApps
{
    private static readonly string[] Extensions = { ".jpg", ".png", ".webp", ".tif", ".psd" };

    /// <summary>候補（名前順。自分自身は除く）。シェルに聞くので STA のスレッドから呼ぶ</summary>
    public static IReadOnlyList<ExternalApp> FindImageApps()
    {
        var found = new Dictionary<string, ExternalApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var ext in Extensions)
        {
            if (SHAssocEnumHandlers(ext, 0, out var handlers) != 0 || handlers == null) continue;
            try
            {
                while (handlers.Next(1, out var handler, out uint fetched) == 0 && fetched == 1 && handler != null)
                {
                    try
                    {
                        if (handler.GetName(out string? path) != 0 || path == null) continue;
                        path = StablePath(path, File.Exists);
                        if (path == null || found.ContainsKey(path)) continue;
                        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) continue;
                        if (string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) continue;
                        string name = handler.GetUIName(out string? ui) == 0 && !string.IsNullOrWhiteSpace(ui) ? ui : Path.GetFileNameWithoutExtension(path);
                        found[path] = new ExternalApp(name, path, ExternalApps.DefaultArguments(path));
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(handler);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(handlers);
            }
        }
        return found.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// ストアのアプリの exe は、版の番号が入ったフォルダにあって更新のたびに変わる。
    /// いつも同じ場所にある実行エイリアスに読み替え、エイリアスの無いアプリは null（候補に出さない）
    /// </summary>
    public static string? StablePath(string path, Func<string, bool> exists)
    {
        string store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps") + @"\";
        if (!path.StartsWith(store, StringComparison.OrdinalIgnoreCase)) return path;
        string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", Path.GetFileName(path));
        return exists(alias) ? alias : null;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHAssocEnumHandlers(string extension, int filter, out IEnumAssocHandlers? handlers);

    [ComImport, Guid("973810ae-9599-4b88-9e4d-6ee98c9552da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumAssocHandlers
    {
        [PreserveSig] int Next(uint count, out IAssocHandler? handler, out uint fetched);
    }

    [ComImport, Guid("F04061AC-1659-4a3f-A954-775AA57FC083"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAssocHandler
    {
        [PreserveSig] int GetName([MarshalAs(UnmanagedType.LPWStr)] out string? path);
        [PreserveSig] int GetUIName([MarshalAs(UnmanagedType.LPWStr)] out string? name);
        // 残りのメソッドは使わないので宣言しない（順番が前のものだけあればよい）
    }
}
