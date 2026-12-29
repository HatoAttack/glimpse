// 外部アプリの登録: 画像を開くアプリの追加・削除・並べ替えと、名前・引数の編集。上から 9 つは Alt+1〜9 で開ける
using System.Diagnostics;
using ImageViewer.App.Theming;
using ImageViewer.Core.External;

namespace ImageViewer.App.Dialogs;

public sealed class ExternalAppsDialog : ThemedForm
{
    private readonly List<ExternalApp> _apps;
    private readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly Button _add = new() { Text = "追加 ▾", AutoSize = true };
    private readonly Button _remove = new() { Text = "削除", AutoSize = true };
    private readonly Button _up = new() { Text = "上へ", AutoSize = true };
    private readonly Button _down = new() { Text = "下へ", AutoSize = true };
    private readonly Button _browse = new() { Text = "参照...", AutoSize = true };
    private readonly TextBox _name = new() { Dock = DockStyle.Fill, AccessibleName = "名前" };
    private readonly TextBox _path = new() { Dock = DockStyle.Fill, ReadOnly = true, AccessibleName = "場所" };
    private readonly TextBox _arguments = new() { Dock = DockStyle.Fill, AccessibleName = "引数" };
    private readonly ContextMenuStrip _addMenu = new();
    private readonly Func<IReadOnlyList<ExternalApp>> _findApps, _findStoreApps;
    private IReadOnlyList<ExternalApp>? _candidates, _storeCandidates;
    private bool _updating;

    /// <summary>登録したアプリ（並び順）</summary>
    public IReadOnlyList<ExternalApp> Apps => ExternalApps.Normalize(_apps);

    public ExternalAppsDialog(IReadOnlyList<ExternalApp> apps, Func<IReadOnlyList<ExternalApp>> findApps, Func<IReadOnlyList<ExternalApp>> findStoreApps)
    {
        _apps = apps.ToList();
        _findApps = findApps;
        _findStoreApps = findStoreApps;
        Text = "外部アプリの登録";
        Font = new Font("Yu Gothic UI", 9F);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(600, 440);
        MinimumSize = new Size(520, 420);

        _add.Click += (_, _) => ShowAddMenu();
        _remove.Click += (_, _) => RemoveSelected();
        _up.Click += (_, _) => MoveSelected(-1);
        _down.Click += (_, _) => MoveSelected(1);
        _browse.Click += (_, _) =>
        {
            if (PickExe() is string exe) EditSelected(a => a with { Path = exe });
            ShowSelected();
        };
        _list.SelectedIndexChanged += (_, _) => { if (!_updating) ShowSelected(); };
        _name.TextChanged += (_, _) => EditSelected(a => a with { Name = _name.Text.Trim() });
        _arguments.TextChanged += (_, _) => EditSelected(a => a with { Arguments = string.IsNullOrWhiteSpace(_arguments.Text) ? null : _arguments.Text.Trim() });

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, AutoSize = true };
        AcceptButton = ok;
        CancelButton = cancel;

        var side = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        side.Controls.AddRange(new Control[] { _add, _remove, _up, _down });
        var top = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(_list, 0, 0);
        top.Controls.Add(side, 1, 0);

        var fields = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3 };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        void Row(int row, string label, Control input)
        {
            fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            fields.Controls.Add(input, 1, row);
        }
        Row(0, "名前", _name);
        Row(1, "場所", _path);
        fields.Controls.Add(_browse, 2, 1);
        Row(2, "引数", _arguments);

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
        buttons.Controls.AddRange(new Control[] { cancel, ok });

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label { AutoSize = true, Text = "選んだ画像を開くアプリ（上から 9 つは Alt+1〜9 で開けます）", Padding = new Padding(0, 0, 0, 4) });
        layout.Controls.Add(top);
        layout.Controls.Add(fields);
        layout.Controls.Add(new Label
        {
            AutoSize = true, ForeColor = Theme.Current.TextMuted, MaximumSize = new Size(LogicalToDeviceUnits(560), 0), Padding = new Padding(0, 4, 0, 8),
            Text = "引数は、ふつうは空のままで使えます（選んだ画像をまとめて渡します）。\n"
                   + "{files} は選んだ画像すべて、{file} は画像 1 枚に置き換わります。{file} を使うと、画像の数だけ起動します。",
        });
        layout.Controls.Add(buttons);
        Controls.Add(layout);

        RefreshList(_apps.Count > 0 ? 0 : -1);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _addMenu.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>追加 ▾: 見つかったアプリ（登録済みは除く）と、ストアのアプリ・exe を選ぶ</summary>
    private void ShowAddMenu()
    {
        AddCandidates(_candidates ??= Search(_findApps));
        if (_addMenu.Items.Count > 0) _addMenu.Items.Add(new ToolStripSeparator());
        // 調べるのに少し時間がかかるので、選ばれてから調べて、同じ場所に一覧を出し直す
        _addMenu.Items.Add(new ToolStripMenuItem("Microsoft Store のアプリから選ぶ...", null, (_, _) => BeginInvoke(ShowStoreMenu)));
        _addMenu.Items.Add(new ToolStripMenuItem("ほかのアプリを選ぶ...", null, (_, _) =>
        {
            if (PickExe() is string exe) Add(new ExternalApp(DisplayName(exe), exe, ExternalApps.DefaultArguments(exe)));
        }));
        _addMenu.Show(_add, new Point(0, _add.Height));
    }

    private void ShowStoreMenu()
    {
        AddCandidates(_storeCandidates ??= Search(_findStoreApps));
        if (_addMenu.Items.Count == 0) _addMenu.Items.Add(new ToolStripMenuItem("追加できるアプリはありません") { Enabled = false });
        _addMenu.Show(_add, new Point(0, _add.Height));
    }

    /// <summary>メニューの中身を、まだ登録していない候補に入れ替える</summary>
    private void AddCandidates(IReadOnlyList<ExternalApp> candidates)
    {
        _addMenu.Items.Clear();
        foreach (var app in candidates.Where(c => !_apps.Any(a => string.Equals(a.Path, c.Path, StringComparison.OrdinalIgnoreCase))))
            _addMenu.Items.Add(new ToolStripMenuItem(app.Name.Replace("&", "&&"), null, (_, _) => Add(app)) { ToolTipText = app.Path });
    }

    private static IReadOnlyList<ExternalApp> Search(Func<IReadOnlyList<ExternalApp>> find)
    {
        var previous = Cursor.Current;
        Cursor.Current = Cursors.WaitCursor;
        try { return find(); }
        finally { Cursor.Current = previous; }
    }

    /// <summary>一覧の最後に加えて選ぶ</summary>
    public void Add(ExternalApp app)
    {
        if (_apps.Count >= ExternalApps.Max) return;
        _apps.Add(app);
        RefreshList(_apps.Count - 1);
    }

    private string? PickExe()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "アプリを選んでください", Filter = "アプリ (*.exe)|*.exe",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return null;
        if (dlg.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return dlg.FileName;
        MessageBox.Show(this, "登録できるのは exe のアプリだけです。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return null;
    }

    /// <summary>exe の説明に書かれたアプリの名前（無ければファイル名）</summary>
    private static string DisplayName(string exe)
    {
        string? description = null;
        try { description = FileVersionInfo.GetVersionInfo(exe).FileDescription?.Trim(); }
        catch (IOException) { }
        return string.IsNullOrEmpty(description) ? Path.GetFileNameWithoutExtension(exe) : description;
    }

    private void RemoveSelected()
    {
        int i = _list.SelectedIndex;
        if (i < 0) return;
        _apps.RemoveAt(i);
        RefreshList(Math.Min(i, _apps.Count - 1));
    }

    private void MoveSelected(int delta)
    {
        int i = _list.SelectedIndex, to = i + delta;
        if (i < 0 || to < 0 || to >= _apps.Count) return;
        (_apps[i], _apps[to]) = (_apps[to], _apps[i]);
        RefreshList(to);
    }

    private void EditSelected(Func<ExternalApp, ExternalApp> change)
    {
        int i = _list.SelectedIndex;
        if (_updating || i < 0) return;
        _apps[i] = change(_apps[i]);
        _updating = true; // 項目を入れ替えると選択が変わったと知らされるので、入力中の欄を書き直さない
        _list.Items[i] = Label(i);
        _list.SelectedIndex = i;
        _updating = false;
    }

    private string Label(int i) => (i < ExternalApps.ShortcutCount ? $"Alt+{i + 1}   " : "            ") + _apps[i].Name;

    private void RefreshList(int select)
    {
        _updating = true;
        _list.Items.Clear();
        for (int i = 0; i < _apps.Count; i++) _list.Items.Add(Label(i));
        _list.SelectedIndex = select;
        _updating = false;
        ShowSelected();
    }

    private void ShowSelected()
    {
        int i = _list.SelectedIndex;
        var app = i >= 0 ? _apps[i] : null;
        _updating = true;
        _name.Text = app?.Name ?? "";
        _path.Text = app?.Path ?? "";
        _arguments.Text = app?.Arguments ?? "";
        _updating = false;
        _name.Enabled = _path.Enabled = _arguments.Enabled = _browse.Enabled = _remove.Enabled = app != null;
        _up.Enabled = i > 0;
        _down.Enabled = i >= 0 && i < _apps.Count - 1;
        _add.Enabled = _apps.Count < ExternalApps.Max;
    }
}
