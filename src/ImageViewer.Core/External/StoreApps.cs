// Microsoft Store のアプリ（ストア版の ShareX など）を外部アプリとして使う。
// exe の場所は更新のたびに変わるので、変わらないアプリの ID（AUMID）を覚えて、ID で起動する
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ImageViewer.Core.External;

public static partial class StoreApps
{
    /// <summary>ExternalApp.Path に書く形（この後に ID が続く）</summary>
    private const string Prefix = @"shell:AppsFolder\";

    public static string ToPath(string id) => Prefix + id;

    /// <summary>ストアのアプリとして登録したものなら、その ID（exe のパスなら null）</summary>
    public static string? IdOf(string path) =>
        path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ? path[Prefix.Length..] : null;

    /// <summary>
    /// 入っているストアのアプリ（名前順）。画像のパスを引数で受け取れる、デスクトップ用に作られたものだけ。
    /// シェルに聞くので STA のスレッドから呼ぶ（1 秒ほどかかることがある）
    /// </summary>
    public static IReadOnlyList<ExternalApp> FindAll()
    {
        var found = new List<ExternalApp>();
        if (Type.GetTypeFromProgID("Shell.Application") is not { } type || Activator.CreateInstance(type) is not { } instance) return found;
        dynamic shell = instance;
        dynamic? folder = shell.NameSpace("shell:AppsFolder");
        if (folder == null) return found;
        foreach (dynamic item in folder.Items())
        {
            string id = item.Path, name = item.Name;
            if (!StoreId().IsMatch(id)) continue;
            // アプリの入っているフォルダ（System.AppUserModel.PackageInstallPath）
            if (item.ExtendedProperty("{9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3} 15") is not string { Length: > 0 } install) continue;
            if (!TakesArguments(Path.Combine(install, "AppxManifest.xml"), id[(id.IndexOf('!') + 1)..])) continue;
            string path = ToPath(id);
            found.Add(new ExternalApp(name, path, ExternalApps.DefaultArguments(path)));
        }
        return found.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>デスクトップ用のアプリ（引数を普通の exe と同じように受け取る）か</summary>
    public static bool TakesArguments(string manifest, string applicationId)
    {
        try
        {
            var app = XDocument.Load(manifest).Descendants().FirstOrDefault(e => e.Name.LocalName == "Application" && (string?)e.Attribute("Id") == applicationId);
            return app != null && ((string?)app.Attribute("EntryPoint") == "Windows.FullTrustApplication"
                || app.Attributes().Any(a => a.Name.LocalName == "RuntimeBehavior" && a.Value == "packagedClassicApp"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return false;
        }
    }

    /// <summary>ID で起動する。アプリが無くなっているなどで起動できなければ例外</summary>
    public static void Launch(string id, string arguments)
    {
        var manager = (IApplicationActivationManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"), throwOnError: true)!)!;
        try
        {
            Marshal.ThrowExceptionForHR(manager.ActivateApplication(id, arguments, 0, out _));
        }
        finally
        {
            Marshal.ReleaseComObject(manager);
        }
    }

    /// <summary>「パッケージの名前_発行元の 13 文字!アプリ」の形</summary>
    [GeneratedRegex(@"^[^\\/!]+_[a-z0-9]{13}![^\\/!]+$")]
    private static partial Regex StoreId();

    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.LPWStr)] string arguments, int options, out uint processId);
        // 残りのメソッドは使わないので宣言しない
    }
}
