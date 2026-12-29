// Glimpse - メイン画面
using ImageViewer.App.Chrome;
using ImageViewer.App.Commands;
using ImageViewer.App.Dialogs;
using ImageViewer.App.Filer;
using ImageViewer.App.Grid;
using ImageViewer.App.Jump;
using ImageViewer.App.Theming;
using ImageViewer.App.Viewer;
using ImageViewer.Core.Archives;
using ImageViewer.Core.Commands;
using ImageViewer.Core.Editing;
using ImageViewer.Core.External;
using ImageViewer.Core.Imaging;
using ImageViewer.Core.Jump;
using ImageViewer.Core.Navigation;
using ImageViewer.Core.Ordering;
using ImageViewer.Core.Rename;
using ImageViewer.Core.Settings;
using ImageViewer.Core.Terminal;
using ImageViewer.Core.Thumbnails;
using ImageViewer.Core.Updates;
// .NET 10 の WinForms には古い System.Windows.Forms.ToolBar もあるので、自前のツールバーを指す
using ToolBar = ImageViewer.App.Chrome.ToolBar;

namespace ImageViewer.App;

public class MainForm : Form, ICommandHost, ISettingsAccess
{
    public const string AppTitle = "Glimpse";

    private readonly CommandRegistry _registry = new();
    private readonly ThumbnailService _thumbnails;
    private readonly ThumbnailGrid _grid;
    private readonly QuickLookView _quickLook = new() { Dock = DockStyle.Fill };
    private readonly CompareView _compare = new() { Dock = DockStyle.Fill };
    private readonly FolderWatcher _watcher;
    private readonly FooterBar _footer = new();
    private readonly DetailsPanel _inspector = new() { Dock = DockStyle.Right };
    private readonly IconButton _inspectorButton = new() { Icon = Icons.Info, AccessibleName = "詳細パネル" };
    private ToolStripMenuItem _inspectorItem = null!;
    private string _selectionText = ""; // フッターに出す選択中の情報（詳細パネルを出している間は出さない）
    private readonly System.Windows.Forms.Timer _infoDelay = new() { Interval = 100 };
    private readonly Dictionary<ThumbnailKey, ImageHeader?> _infoCache = new();
    private CancellationTokenSource? _infoCts;
    private readonly ContextMenuStrip _contextMenu = new();
    // メニュー項目とコマンドの対応（選択が変わるたびに有効/無効を更新する）
    private readonly List<(ToolStripMenuItem Item, IImageCommand Command)> _commandItems = new();

    private readonly FolderOrderStore _orderStore = FolderOrderStore.CreateDefault();
    private readonly List<(ToolStripMenuItem Item, SortMode Mode)> _sortItems = new();
    private readonly List<(ToolStripMenuItem Item, bool Descending)> _directionItems = new();
    private SortMode _sortMode = SortMode.Name;
    // 自動で並べるときの並び順と向き（設定に覚える。手動の並びを保存していないフォルダはこれで開く）
    private SortPreference _autoSort;

    // 直前の名前の変更（元に戻す用）。変更前の手動の並び順と並び順の種類も一緒に覚えておく
    private (IReadOnlyList<RenameOp> Ops, IReadOnlyList<string>? SavedOrder, SortMode Mode)? _lastRename;
    private ToolStripMenuItem _undoItem = null!;
    private readonly List<ToolStripMenuItem> _renameFolderItems = new(), _newFolderItems = new();

    private string? _folder;
    private bool _inArchive; // ZIP の中を開いている（見るだけ。書き換える操作は使えない）
    private readonly FolderLoader _loader;

    // ---- ファイラ（移動） ----
    // タブ。一覧などの部品は共用で、切り替えるとそのタブのフォルダを開き直す
    private readonly FolderTabs _tabs = new();
    private readonly TabBar _tabBar = new() { Visible = false };
    private FolderTab? _switchingTo; // 切り替えの読み込み中のタブ（Ctrl+Tab を続けて押したら、その次へ進む）
    private int _loadVersion;        // フォルダを開くたびに増やす
    private readonly List<ToolStripMenuItem> _manyTabsItems = new(); // タブが 2 つ以上のときだけ使えるメニュー
    private NavigationHistory _history => _tabs.Active.History;
    private readonly FolderTree _tree = new() { Dock = DockStyle.Fill };
    private readonly TextBox _address = new()
    {
        // Windows 標準のフォルダ名補完（追加の処理・索引は不要）
        AutoCompleteMode = AutoCompleteMode.SuggestAppend,
        AutoCompleteSource = AutoCompleteSource.FileSystemDirectories,
    };
    private readonly AddressBox _addressBox;
    private readonly IconButton _backButton = new() { Icon = Icons.Back, AccessibleName = "戻る" };
    private readonly IconButton _forwardButton = new() { Icon = Icons.Forward, AccessibleName = "進む" };
    private readonly IconButton _upButton = new() { Icon = Icons.Up, AccessibleName = "上のフォルダへ" };
    private readonly IconButton _terminalButton = new() { Icon = Icons.Terminal, AccessibleName = "PowerShell で開く", Enabled = false };
    private readonly ToolTip _toolTip = new();
    private ToolStripMenuItem _backItem = null!, _forwardItem = null!, _upItem = null!;

    // ---- ツールバー・☰ メニュー・サイドバー ----
    private readonly ToolBar _toolbar = new();
    private readonly IconButton _menuButton = new() { Icon = Icons.Menu, AccessibleName = "メニュー" };
    private readonly IconButton _sidebarButton = new() { Icon = Icons.Sidebar, AccessibleName = "サイドバー" };
    private readonly IconButton _sortButton = new() { DropDown = true, AccessibleName = "並び順" };
    private ContextMenuStrip _mainMenu = null!;
    private readonly ContextMenuStrip _sortMenu = new();
    private readonly NoFocusSplitContainer _split = new() { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
    private ToolStripMenuItem _sidebarItem = null!;
    private readonly List<(ToolStripMenuItem Item, ThemeMode Mode)> _themeItems = new();
    // メニュー項目のショートカット（メニューバーが無いので自分で振り分ける）
    private readonly Dictionary<Keys, ToolStripMenuItem> _menuShortcuts = new();
    private DateTime _menuClosedAt;

    // ---- フッターの操作ボタン ----
    /// <summary>操作の対象（選択中の画像 / チェックした画像）。選択が変わると「選択」に戻る</summary>
    private enum ActionTarget { Selection, Checked }
    private ActionTarget _target;
    private readonly IconButton _targetSelection = new() { AccessibleName = "選択中の項目を対象にする" };
    private readonly IconButton _targetChecked = new() { AccessibleName = "チェックした項目を対象にする" };
    private readonly List<(IconButton Button, IImageCommand Command)> _actionButtons = new();
    private readonly ContextMenuStrip _moveMenu = new(), _moreMenu = new(), _rotateMenu = new();
    /// <summary>フッターの「回転 ▾」。回転のどれも使えないときは押せなくする（ほかの操作のボタンと同じ）</summary>
    private IconButton? _rotateButton;

    // フォルダジャンプ（索引・候補の一覧・検索）と、更新の確認（見つけたバージョン・「更新」のメニュー項目）は、それぞれの持ち主に任せる
    private readonly JumpController _jumper;
    private readonly UpdateFlow _updates;

    private readonly SettingsStore _settingsStore = SettingsStore.CreateDefault();
    private AppSettings _settings;

    // お気に入り（☰ → 移動 → お気に入り。中身は BuildFavoritesMenu で作り直す）
    private readonly ToolStripMenuItem _favoritesMenu = new("お気に入り(&V)");
    private readonly ToolStripMenuItem _addFavoriteItem = new("今のフォルダをお気に入りに追加(&A)");
    private readonly ToolStripMenuItem _removeFavoriteItem = new("今のフォルダをお気に入りから外す(&R)");
    // 「PowerShell の開き方」の選択肢
    private readonly List<(ToolStripMenuItem Item, TerminalKind Kind)> _terminalItems = new();

    // 「外部アプリで開く」（☰ → 画像・右クリック・フッターの ⋯。中身は BuildExternalAppMenus で作り直す）
    private readonly List<ToolStripMenuItem> _externalMenus = new();
    private readonly List<(ToolStripMenuItem Item, IImageCommand? Command)> _externalItems = new();
    private IReadOnlyList<OpenInAppCommand> _externalCommands = Array.Empty<OpenInAppCommand>();

    // お気に入りを開くたびに増やす（あるかどうかを確かめている間に、別のフォルダを選んだら開かない）
    private int _favoriteOpenVersion;

    /// <summary>お気に入りのフォルダ（登録した順）</summary>
    private IReadOnlyList<string> Favorites => _settings.Favorites ?? Array.Empty<string>();

    /// <summary>ホームフォルダ（設定したフォルダが無ければピクチャ）</summary>
    private string HomeFolder =>
        _settings.HomeFolder is string h && Directory.Exists(h) ? h : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

    /// <summary>移動の種類（履歴の扱いが変わる）</summary>
    private enum NavKind { New, Back, Forward, Reload, Tab }

    public MainForm(string? initialFolder = null)
    {
        _loader = new FolderLoader(_orderStore);
        _updates = new UpdateFlow(this, this, _footer, Notify, () => _folder);
        Text = AppTitle;
        Icon = AppIcon.Current;
        Font = new Font("Yu Gothic UI", 9F);
        ClientSize = new Size(980, 700);
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;

        _settings = _settingsStore.Load();
        _autoSort = SortPreference.From(_settings.SortMode, _settings.SortDescending);
        _sortMode = _autoSort.Mode;
        Theme.Initialize(Theme.ParseMode(_settings.Theme));
        ApplySaveQuality();
        ApplyListingSettings();
        RegisterCommands();
        _addressBox = new AddressBox(_address, _terminalButton);
        _jumper = new JumpController(this, _address, _addressBox, this, () => _folder, () => Favorites, FindCommands);
        // 開いているフォルダの外での変化（削除・追加・編集）を見張り、落ち着いたら読み直す
        _watcher = new FolderWatcher(this);
        _watcher.Changed += async (_, folder) => await OnFolderChangedAsync(folder);

        // サムネイルはメモリ上に最大 128MB まで持つ（大きさは表示サイズに合わせて段階的に決まる）
        _thumbnails = new ThumbnailService(LogicalToDeviceUnits(160), 128L * 1024 * 1024,
            SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext());
        _grid = new ThumbnailGrid(_thumbnails, _settings.ThumbnailSize ?? 160) { Dock = DockStyle.Fill, ContextMenuStrip = _contextMenu };
        _grid.SelectionChanged += (_, _) =>
        {
            _target = ActionTarget.Selection; // 選び直したら、選んだ画像が対象
            UpdateCommandStates();
        };
        _grid.MarksChanged += (_, _) =>
        {
            if (_grid.MarkedCount == 0) _target = ActionTarget.Selection;
            UpdateCommandStates();
        };
        _grid.OrderChanged += (_, _) => SaveManualOrder();
        _grid.FolderDropped += async (_, folder) => await LoadFolderAsync(folder);
        _grid.FolderActivated += async (_, dir) => await LoadFolderAsync(dir.FullName);
        _grid.FolderOpenInNewTab += async (_, dir) => await OpenInNewTabAsync(dir.FullName);
        _tree.FolderMiddleClicked += async (_, path) => await OpenInNewTabAsync(path);
        _grid.MouseDown += OnMouseBackForward;
        _tree.MouseDown += OnMouseBackForward;
        _tree.FolderSelected += async (_, path) =>
        {
            // お気に入りは、見つからなければエラーの画面ではなくお知らせで伝える（あるかどうかは別スレッドで確かめる）
            if (FavoriteFolders.Contains(Favorites, path))
            {
                await OpenFavoriteAsync(path);
                return;
            }
            _favoriteOpenVersion++; // 確かめている途中のお気に入りより後に選んだので、そちらを開く
            await LoadFolderAsync(path);
        };
        // フォルダのタイル・ツリーのフォルダへのドロップで移動 / コピー（エクスプローラーからのドロップも）
        _grid.FilesDroppedOnFolder += async (_, drop) => await TransferDroppedAsync(drop);
        _tree.FilesDroppedOnFolder += async (_, drop) => await TransferDroppedAsync(drop);
        // グリッドからエクスプローラー等へドラッグして移動された画像・フォルダは一覧から外す
        _grid.FilesMovedOut += (_, paths) => FilesRemoved(paths);
        SetUpNameEdit();
        FormClosed += (_, _) =>
        {
            _watcher.Dispose();
            _updates.Dispose();
            _thumbnails.Dispose();
            _jumper.Dispose();
            ZipStore.CloseAll();
        };

        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            _noticeActive = false;
            UpdateCommandStates();
        };
        SetUpActionBar();
        // フッター右端のボタンはライト ↔ ダークだけ（システムに合わせるは ☰ → 表示 → テーマ）
        _footer.ThemeButton.Click += (_, _) => SetThemeMode(Theme.Current.IsDark ? ThemeMode.Light : ThemeMode.Dark);
        SetUpThumbnailSizeSlider();
        _grid.SelectionChanged += (_, _) =>
        {
            // 選択を素早く切り替えている間は読まない（止まってから読む）
            _infoDelay.Stop();
            _infoDelay.Start();
        };
        _infoDelay.Tick += async (_, _) =>
        {
            _infoDelay.Stop();
            await UpdateSelectionInfoAsync();
        };

        _split.SplitterWidth = LogicalToDeviceUnits(4);
        _split.Panel1.Controls.Add(_tree);
        _split.Panel1.Padding = new Padding(0, 0, 1, 0); // サイドバーの右端の線（Panel1 の地の色で描く）
        _split.Panel2.Controls.Add(_grid);
        _split.Panel2.Controls.Add(_quickLook);
        _split.Panel2.Controls.Add(_compare);
        SetUpQuickLook();
        SetUpCompare();

        // Dock は後から追加したものから順に場所を取るので、Fill → 右の詳細パネル → タブ → ツールバー → フッター の順に追加
        _mainMenu = BuildMainMenu();
        Controls.Add(_split);
        Controls.Add(_inspector);
        SetUpTabBar();
        Controls.Add(_tabBar);
        Controls.Add(BuildToolBar());
        Controls.Add(_footer);
        _inspector.Visible = _inspectorButton.Active = _settings.InspectorVisible ?? true;
        // 1 枚表示の間は一覧の右の詳細パネルを隠す（1 枚表示には I で出す自分の詳細パネルがある。画像を広く見せる）
        _quickLook.VisibleChanged += (_, _) =>
        {
            _inspector.Visible = _inspectorItem.Checked && !_quickLook.Visible && !_compare.Visible;
            _inspectorButton.Active = _quickLook.Visible ? _quickLook.Details.Visible : _inspectorItem.Checked;
        };
        // 2 枚並べて比べる間も、画像を広く見せるために隠す
        _compare.VisibleChanged += (_, _) => _inspector.Visible = _inspectorItem.Checked && !_quickLook.Visible && !_compare.Visible;
        _quickLook.Details.Visible = _settings.QuickLookDetailsVisible ?? false;
        _quickLook.DetailsToggled += (_, _) =>
        {
            _inspectorButton.Active = _quickLook.Details.Visible;
            ((ISettingsAccess)this).UpdateSettings(s => s with { QuickLookDetailsVisible = _quickLook.Details.Visible ? true : null });
        };
        _split.SplitterDistance = LogicalToDeviceUnits(220);
        _split.Panel1Collapsed = !(_settings.SidebarVisible ?? true);
        BuildContextMenu();
        BuildExternalAppMenus();
        SetUpMenuKeys();
        ApplyTheme();
        Theme.Changed += OnThemeChanged;
        FormClosed += (_, _) => Theme.Changed -= OnThemeChanged;

        DragEnter += (_, e) =>
            e.Effect = DroppedFolder(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += async (_, e) =>
        {
            if (DroppedFolder(e) is string f) await LoadFolderAsync(f);
        };

        UpdateCommandStates();
        UpdateNavigationState();
        Activated += (_, _) => UpdateCommandEnabled(); // エクスプローラーでコピーしてから戻ってきたら貼り付けられるように
        _tree.SetHome(HomeFolder);
        _tree.SetFavorites(Favorites);
        SetUpTreeMenu();
        SetUpJump();
        // 起動時は指定のフォルダ、無ければ前回のフォルダ（そう設定していて、まだあれば）、無ければホーム（未設定・見つからなければピクチャ）を開く
        // 前回のフォルダが ZIP（の中）なら、ここでは ZIP があるかだけを見る（中の目次を読むと大きな ZIP でウィンドウが出るのが遅れる）
        string? last = _settings.OpenLastFolder == true && initialFolder == null ? _settings.LastFolder : null;
        bool lastInArchive = last != null && !Directory.Exists(last) && ArchivePath.IsArchiveFolder(last);
        if (last != null && !Directory.Exists(last) && !lastInArchive)
        {
            Shown += (_, _) => Notify($"前回のフォルダが見つからないのでホームを開きました: {last}");
            last = null;
        }
        string start = initialFolder ?? last ?? HomeFolder;
        if (_settings.HomeFolder != null && !Directory.Exists(_settings.HomeFolder) && start == HomeFolder)
            Shown += (_, _) => Notify($"ホームフォルダが見つからないのでピクチャを開きました: {_settings.HomeFolder}");
        if (lastInArchive)
        {
            // ZIP の中のフォルダがあるかは別スレッドで確かめる（読んだ目次は ZipStore に残るので、続けて開くときは読み直さない）
            Shown += async (_, _) =>
            {
                bool exists = await Task.Run(() => FolderListing.CanOpen(start));
                if (_loader.Started) return; // 確かめている間にほかのフォルダを開いていたら、そちらのまま
                if (exists)
                {
                    await LoadFolderAsync(start);
                    return;
                }
                Notify($"前回のフォルダが見つからないのでホームを開きました: {start}");
                if (FolderListing.CanOpen(HomeFolder)) await LoadFolderAsync(HomeFolder);
            };
        }
        else if (FolderListing.CanOpen(start))
        {
            Shown += async (_, _) => await LoadFolderAsync(start);
        }
        // 前回のフォルダは終了時に 1 回だけ書く（開くたびには書かない）
        FormClosing += (_, _) =>
        {
            if (_folder == null || string.Equals(_settings.LastFolder, _folder, StringComparison.Ordinal)) return;
            _settings = _settings with { LastFolder = _folder };
            try { _settingsStore.Save(_settings); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        };
        // 前にコピー・ドラッグで ZIP から書き出したもののうち、古いものを片付ける
        _ = Task.Run(() => ArchiveExport.CleanUp(TimeSpan.FromDays(1)));
        _updates.CheckOnStartup();
    }

    // ---- Quick Look（Space / ダブルクリックで大きく表示） ----

    private void SetUpQuickLook()
    {
        var markKey = Shortcuts.Parse(_settings.MarkKey ?? "¥");
        var markNextKey = Shortcuts.Parse(_settings.MarkNextKey ?? "^");
        _grid.MarkKey = _quickLook.MarkKey = markKey != Keys.None ? markKey : Keys.Oem5;
        _grid.MarkNextKey = _quickLook.MarkNextKey = markNextKey != Keys.None ? markNextKey : Keys.Oem7;

        _quickLook.IsMarked = i => _grid.IsImageMarked(ToGridIndex(i));
        _quickLook.MarkedCount = () => _grid.MarkedCount;
        _quickLook.PlaceholderProvider = f =>
            _thumbnails.TryGet(ThumbnailKey.From(f), out var bmp) == ThumbnailState.Ready ? bmp : null;
        // 開くときは一覧のサムネイルから広がり、閉じるときはそこへ戻る
        // 一覧の右の詳細パネルは 1 枚表示の間は隠れるので、後ろの画像に入れておく（開いた直後にその場所が空かないように）
        _quickLook.BackdropProvider = () => new Control[] { _grid, _inspector };
        _quickLook.ThumbBoundsProvider = i => _grid.ImageThumbBounds(ToGridIndex(i)) is Rectangle r ? _grid.RectangleToScreen(r) : null;
        // 閉じる動きの行き先は、詳細パネルを戻して一覧が並び直した後の位置で決める
        _quickLook.Closing += (_, _) =>
        {
            _inspector.Visible = _inspectorItem.Checked;
            PerformLayout();
        };

        // 画像を 2 枚だけ選んで Space なら、並べて比べる（画像以外のファイルの上では何もしない）
        _grid.PeekRequested += (_, index) =>
        {
            int view = ToViewIndex(index);
            if (view >= 0 && !TryOpenCompare(view)) _quickLook.Open(ViewItems, view, byKey: true);
        };
        // 画像は 1 枚表示、画像以外のファイルは関連付けられたアプリで開く（エクスプローラーと同じ）
        _grid.ItemActivated += (_, index) =>
        {
            int view = ToViewIndex(index);
            if (view >= 0) _quickLook.Open(ViewItems, view, byKey: false);
            else if (index >= 0 && index < _grid.Items.Count) OpenWithShell(_grid.Items[index]);
        };
        _quickLook.CurrentChanged += (_, index) => _grid.SelectImage(ToGridIndex(index));
        _quickLook.ToggleMarkRequested += (_, index) => _grid.ToggleImageMark(ToGridIndex(index));
        _quickLook.Closed += (_, _) => _grid.Focus();
        // フレーム保存で作った PNG を一覧に出す（1 枚表示は同じ画像を表示したまま）
        _quickLook.FrameSaved += async (_, path) => await FilesAddedAsync(Path.GetDirectoryName(path)!, Array.Empty<string>());
        // 補正して保存したら、前回の補正として覚え、一覧を読み直す（上書きならサムネイルが新しくなる。HEIC などは JPG が増える）
        _quickLook.Adjust.Last = _settings.LastAdjust?.Normalize();
        // ウィンドウを閉じるとき（✕・Alt+F4）も、1 枚表示に保存していない補正があれば聞く。
        // 聞いている間・保存している間はいったん閉じるのをやめ、よければ閉じ直す（Windows の終了のときは聞かない）
        bool closeConfirmed = false;
        FormClosing += async (_, e) =>
        {
            if (closeConfirmed || e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing) return;
            if (!_quickLook.HasUnsavedAdjust) return;
            e.Cancel = true;
            if (!await _quickLook.ConfirmLeaveAsync()) return;
            closeConfirmed = true;
            Close();
        };
        _quickLook.ImageAdjusted += async (_, path) =>
        {
            ((ISettingsAccess)this).UpdateSettings(s => s with { LastAdjust = _quickLook.Adjust.Last });
            await FilesAddedAsync(Path.GetDirectoryName(path)!, Array.Empty<string>());
        };
        _grid.MarksChanged += (_, _) => _quickLook.Invalidate();
        _thumbnails.ThumbnailReady += _ => _quickLook.OnThumbnailReady(); // フィルムストリップに出ているサムネイル
        // 別のフォルダへ移った・表示中の画像が消えたら閉じる。並べ替え・リネームなら同じ画像を表示し続ける
        _grid.ContentsChanged += (_, _) => _quickLook.ItemsChanged(ViewItems);
    }

    /// <summary>
    /// 1 枚だけの補正（フッターの「補正」・Ctrl+Shift+E）: その画像を 1 枚表示で開き、補正パネルを出す。
    /// 1 枚表示で別の画像を見ていて、保存していない補正があれば先に聞く
    /// </summary>
    private async void OpenAdjustInViewer(string path)
    {
        if (!string.Equals(_quickLook.CurrentPath, path, StringComparison.OrdinalIgnoreCase))
        {
            if (_quickLook.Visible && !await _quickLook.ConfirmLeaveAsync()) return;
            var items = ViewItems;
            int view = -1;
            for (int i = 0; i < items.Count; i++)
            {
                if (!string.Equals(items[i].FullName, path, StringComparison.OrdinalIgnoreCase)) continue;
                view = i;
                break;
            }
            if (view < 0) return;
            _grid.SelectImage(ToGridIndex(view));
            _quickLook.Open(items, view, byKey: false);
        }
        _quickLook.OpenAdjust();
    }

    // ---- 1 枚表示・2 枚比較に渡す並び（画像だけ。画像以外のファイルは飛ばす） ----

    // 一覧の中身が入れ替わったら、次に使うときに作り直す（一覧からの通知の順番に頼らない）
    private IReadOnlyList<ImageFile>? _viewSource;
    private IReadOnlyList<ImageFile> _viewItemsCache = Array.Empty<ImageFile>();
    private int[]? _viewToGridCache;

    private IReadOnlyList<ImageFile> ViewItems
    {
        get
        {
            RefreshViewItems();
            return _viewItemsCache;
        }
    }

    /// <summary>画像だけの並びでの番号 → 一覧（Items）での番号。null は画像だけで、番号が同じ</summary>
    private int[]? ViewToGrid
    {
        get
        {
            RefreshViewItems();
            return _viewToGridCache;
        }
    }

    private void RefreshViewItems()
    {
        var items = _grid.Items;
        if (ReferenceEquals(items, _viewSource)) return;
        _viewSource = items;
        if (items.All(f => f.IsImage))
        {
            _viewItemsCache = items;
            _viewToGridCache = null;
            return;
        }
        _viewToGridCache = Enumerable.Range(0, items.Count).Where(i => items[i].IsImage).ToArray();
        _viewItemsCache = _viewToGridCache.Select(i => items[i]).ToList();
    }

    private int ToGridIndex(int view) =>
        ViewToGrid is not { } map ? view : view >= 0 && view < map.Length ? map[view] : -1;

    /// <summary>一覧での番号 → 画像だけの並びでの番号（画像以外のファイルなら -1）</summary>
    private int ToViewIndex(int grid) =>
        ViewToGrid is not { } map ? grid : Math.Max(-1, Array.BinarySearch(map, grid));

    /// <summary>画像以外のファイルを、関連付けられたアプリで開く（エクスプローラーでダブルクリックしたときと同じ）</summary>
    private void OpenWithShell(ImageFile file)
    {
        if (_inArchive)
        {
            Notify("ZIP の中のファイルは開けません（外へコピーすると開けます）");
            return;
        }
        const int ErrorNoAssociation = 1155, ErrorCancelled = 1223;
        var info = new System.Diagnostics.ProcessStartInfo(file.FullName) { UseShellExecute = true, WorkingDirectory = file.DirectoryName ?? "" };
        try
        {
            try
            {
                System.Diagnostics.Process.Start(info)?.Dispose();
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == ErrorNoAssociation)
            {
                // 関連付けが無い: 「プログラムから開く」を出す
                info.Verb = "openas";
                System.Diagnostics.Process.Start(info)?.Dispose();
            }
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            // 確認の画面（管理者として実行など）でやめた
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Notify($"開けませんでした: {file.Name}（{ex.Message}）");
        }
    }

    // ---- 2 枚並べて比べる（2 枚選んで Space） ----

    private void SetUpCompare()
    {
        _compare.MarkKey = _quickLook.MarkKey;
        _compare.MarkNextKey = _quickLook.MarkNextKey;
        _compare.IsMarked = i => _grid.IsImageMarked(ToGridIndex(i));
        _compare.MarkedCount = () => _grid.MarkedCount;
        _compare.PlaceholderProvider = _quickLook.PlaceholderProvider;
        _compare.ToggleMarkRequested += (_, index) => _grid.ToggleImageMark(ToGridIndex(index));
        // 並べている 2 枚を一覧でも選んでおく（閉じたときにどれを見ていたか分かるように。そのまま Space でまた開ける）
        _compare.ShownChanged += (_, _) => _grid.SelectPaths(_compare.ShownItems.Select(f => f.FullName));
        _compare.Closed += (_, _) => _grid.Focus();
        _grid.MarksChanged += (_, _) => _compare.Invalidate();
        _thumbnails.ThumbnailReady += _ => _compare.OnThumbnailReady();
        _grid.ContentsChanged += (_, _) => _compare.ItemsChanged(ViewItems);
    }

    /// <summary>画像がちょうど 2 枚選ばれていて、Space を押した画像がそのどちらかなら、並べて比べる（左が並びの先のもの）</summary>
    /// <param name="index">Space を押した画像の、画像だけの並びでの番号</param>
    private bool TryOpenCompare(int index)
    {
        var selected = _grid.SelectedImages;
        if (selected.Count != 2 || !selected.All(f => f.IsImage) || _grid.SelectedFolders.Count > 0) return false;
        var items = ViewItems;
        var indices = selected.Select(f => items.ToList().FindIndex(i => string.Equals(i.FullName, f.FullName, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(i => i).ToArray();
        if (indices[0] < 0 || !indices.Contains(index)) return false;
        _compare.Open(items, indices[0], indices[1], byKey: true);
        return true;
    }

    // ---- サムネイルの大きさ（フッターのスライダー / Ctrl+ホイール） ----

    private void SetUpThumbnailSizeSlider()
    {
        var slider = _footer.Slider;
        slider.Minimum = ThumbnailGrid.MinThumbnailSize;
        slider.Maximum = ThumbnailGrid.MaxThumbnailSize;
        slider.Step = ThumbnailGrid.ThumbnailSizeStep;
        slider.Value = _grid.ThumbnailSize;
        slider.AccessibleName = "サムネイルの大きさ";
        _footer.SetSliderToolTip("サムネイルの大きさ（Ctrl+ホイールでも変えられます）");

        slider.ValueChanged += (_, _) => _grid.ThumbnailSize = slider.Value;
        _grid.ThumbnailSizeChanged += (_, size) => slider.Value = size;
        // 設定には終了時に 1 回だけ書く（動かすたびに書かない）
        FormClosing += (_, _) =>
        {
            if ((_settings.ThumbnailSize ?? 160) == _grid.ThumbnailSize) return; // 変えていなければ書かない
            _settings = _settings with { ThumbnailSize = _grid.ThumbnailSize };
            try { _settingsStore.Save(_settings); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        };
    }

    // ---- 選択中の画像の情報（フッター） ----

    /// <summary>選択中の画像の情報を、フッター（詳細パネルを閉じているとき）と詳細パネル（一覧の右・1 枚表示）に出す</summary>
    private async Task UpdateSelectionInfoAsync()
    {
        _infoCts?.Cancel();
        var images = _grid.SelectedImages;
        var folders = _grid.SelectedFolders;
        DetailsPanel[] panels = { _inspector, _quickLook.Details };

        if (images.Count == 0 && folders.Count == 1)
        {
            var folder = folders[0];
            SetSelectionText(_inArchive ? "フォルダー（ZIP の中）"
                : FolderListing.IsArchiveTile(folder) ? $"ZIP ・ {folder.LastWriteTime:yyyy/MM/dd HH:mm}"
                : $"フォルダー ・ {folder.LastWriteTime:yyyy/MM/dd HH:mm}");
            foreach (var panel in panels) panel.ShowFolder(folders[0]);
            return;
        }
        if (images.Count != 1)
        {
            string unit = images.All(f => f.IsImage) ? "枚" : "件";
            SetSelectionText(images.Count == 0 ? "" : $"{images.Count} {unit} ・ 合計 {DetailsPanel.FormatBytes(images.Sum(f => f.Length))}");
            foreach (var panel in panels)
            {
                if (images.Count == 0) panel.ShowNothing();
                else panel.ShowMultiple(images);
            }
            return;
        }

        var file = images[0];
        string rest = $"{DetailsPanel.FormatBytes(file.Length)} ・ {file.LastWriteTime:yyyy/MM/dd HH:mm}";
        if (!file.IsImage)
        {
            // 画像以外のファイルは、大きさ・撮影情報を読まない
            SetSelectionText(rest);
            foreach (var panel in panels) panel.ShowImage(file, null, loading: false);
            return;
        }
        var key = ThumbnailKey.From(file);
        if (!_infoCache.TryGetValue(key, out var info))
        {
            // 大きさ・撮影情報を読んでいる間も、サイズと日時は先に出す
            SetSelectionText(rest);
            foreach (var panel in panels) panel.ShowImage(file, null, loading: true);
            var cts = _infoCts = new CancellationTokenSource();
            try
            {
                info = await Task.Run(() => ImageLoader.Identify(file.FullName), cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (cts.IsCancellationRequested) return;
            if (_infoCache.Count >= 2000) _infoCache.Clear(); // 覚えておく数に上限
            _infoCache[key] = info;
        }
        SetSelectionText(info != null ? $"{info.Width} × {info.Height} ・ {info.Format} ・ {rest}" : rest);
        foreach (var panel in panels) panel.ShowImage(file, info, loading: false);
    }

    private void SetSelectionText(string text)
    {
        _selectionText = text;
        _footer.SelectionInfo = _inspectorItem.Checked ? "" : text;
    }


    // ---- 新しいフォルダー ----

    /// <summary>「新しいフォルダー」のメニュー項目（ZIP の中では使えないので、有効 / 無効を切り替えられるよう覚えておく）</summary>
    private ToolStripMenuItem NewFolderItem(ToolStripMenuItem item)
    {
        item.Click += async (_, _) => await CreateFolderAsync();
        _newFolderItems.Add(item);
        return item;
    }

    private async Task CreateFolderAsync()
    {
        if (_folder == null) return;
        if (_inArchive)
        {
            Notify(ArchiveReadOnlyMessage);
            return;
        }
        string parent = _folder;
        string? Validate(string name) =>
            RenamePlanner.ValidateName(name)
            ?? (Directory.Exists(Path.Combine(parent, name)) || File.Exists(Path.Combine(parent, name))
                ? "同じ名前のフォルダーまたはファイルがすでにあります" : null);

        using var dlg = new TextInputDialog("新しいフォルダー", $"{parent} に作るフォルダーの名前:", UniqueFolderName(parent), Validate);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        string path = Path.Combine(parent, dlg.Value);
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "フォルダーを作れませんでした", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        await LoadFolderAsync(parent, NavKind.Reload);
        _grid.SelectPath(path);
        Notify($"フォルダーを作りました: {dlg.Value}");
    }

    // ---- フォルダー名の変更 ----

    /// <summary>
    /// ショートカット（F2）は画像の名前の変更コマンドと共有なので ProcessCmdKey で振り分け、メニューには表示だけする
    /// </summary>
    private ToolStripMenuItem RenameFolderItem(string text)
    {
        var item = new ToolStripMenuItem(text, null, async (_, _) => await RenameFolderAsync()) { ShortcutKeyDisplayString = "F2", Enabled = false };
        _renameFolderItems.Add(item);
        return item;
    }

    /// <summary>フォルダのタイルだけを 1 つ選んでいるとき、そのフォルダ</summary>
    private DirectoryInfo? SelectedSingleFolder() =>
        _grid.SelectedImages.Count == 0 && _grid.SelectedFolders is [var folder] ? folder : null;

    private async Task RenameFolderAsync()
    {
        if (SelectedSingleFolder() is not { Parent: not null } dir || _folder == null) return;
        if (_inArchive)
        {
            Notify(ArchiveReadOnlyMessage);
            return;
        }
        bool zip = FolderListing.IsArchiveTile(dir);
        string oldName = dir.Name;
        using var dlg = new TextInputDialog(zip ? "名前の変更" : "フォルダー名の変更", $"「{oldName}」の新しい名前:", oldName,
            name => ValidateNewName(dir.FullName, name));
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Value == oldName) return;
        await RenameFolderToAsync(dir, dlg.Value);
    }

    /// <summary>
    /// 名前の変更先の検査（問題があればその理由）。同じフォルダーに同じ名前のフォルダー・ファイルがあれば不可
    /// （大文字小文字だけの変更は可）
    /// </summary>
    private static string? ValidateNewName(string path, string name)
    {
        if (RenamePlanner.ValidateName(name) is string error) return error;
        string target = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path))!, name);
        return !string.Equals(target, Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase)
            && (Directory.Exists(target) || File.Exists(target))
            ? "同じ名前のフォルダーまたはファイルがすでにあります" : null;
    }

    /// <summary>フォルダー（ZIP のタイルなら ZIP ファイル）の名前を変え、古いパスを覚えているものを付け替える</summary>
    private async Task RenameFolderToAsync(DirectoryInfo dir, string newName)
    {
        if (dir.Parent is not { } parentDir || _folder == null) return;
        // ZIP のタイルは ZIP ファイルの名前を変える（中身はそのまま）
        bool zip = FolderListing.IsArchiveTile(dir);
        string oldName = dir.Name, oldPath = dir.FullName;
        string newPath = Path.Combine(parentDir.FullName, newName);
        try
        {
            // 大文字小文字だけの変更もこれでできる
            if (zip) File.Move(oldPath, newPath);
            else Directory.Move(oldPath, newPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message + "\n\nフォルダーの中のファイルを開いているアプリがあると変更できません。",
                "フォルダー名を変更できませんでした", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        // 古いパスを覚えているもの（ツリー・戻る / 進む・フォルダジャンプ・ホーム）を新しいパスに付け替える
        _tree.FolderRenamed(oldPath, newPath);
        _tabs.Retarget(oldPath, newPath);
        UpdateTabBar();
        _jumper.Service.FolderRenamed(oldPath, newPath);
        if (_settings.HomeFolder is string home && FolderListing.Retarget(home, oldPath, newPath) is string newHome) SetHome(newHome);
        if (FavoriteFolders.Retarget(Favorites, oldPath, newPath) is { } favorites) UpdateFavorites(favorites);
        await LoadFolderAsync(_folder, NavKind.Reload);
        _grid.SelectPath(newPath);
        Notify(zip ? $"名前を変更しました: {oldName} → {newName}" : $"フォルダー名を変更しました: {oldName} → {newName}");
    }

    // ---- 一覧での名前の直接入力（選択中の項目の名前をもう一度クリック） ----

    private void SetUpNameEdit()
    {
        _grid.ValidateNewName = (path, _, name) =>
        {
            string? error = ValidateNewName(path, name);
            if (error != null) Notify(error);
            return error;
        };
        _grid.NameEdited += async (_, e) =>
        {
            if (e.IsFolder)
            {
                if (_grid.Folders.FirstOrDefault(d => string.Equals(d.FullName, e.Path, StringComparison.OrdinalIgnoreCase)) is { } dir)
                    await RenameFolderToAsync(dir, e.NewName);
            }
            else
            {
                await RenameImageAsync(e.Path, e.NewName);
            }
        };
    }

    /// <summary>画像 1 枚の名前を変える（名前の変更コマンドと同じく Ctrl+Z で元に戻せる）</summary>
    private async Task RenameImageAsync(string path, string newName)
    {
        if (_inArchive || !string.Equals(Path.GetDirectoryName(path), _folder, StringComparison.OrdinalIgnoreCase)) return;
        // 拡張子を変えると開けなくなることがあるので確かめる（エクスプローラーと同じ）
        if (!string.Equals(Path.GetExtension(path), Path.GetExtension(newName), StringComparison.OrdinalIgnoreCase)
            && MessageBox.Show(this, "拡張子を変更すると、ファイルが使えなくなる可能性があります。\n\n変更しますか？", "名前の変更",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        string oldName = Path.GetFileName(path);
        UseWaitCursor = true;
        try
        {
            var op = new RenameOp(path, Path.Combine(Path.GetDirectoryName(path)!, newName));
            var done = await Task.Run(() => RenameExecutor.Execute(new[] { op }));
            FilesRenamed(done);
            Notify($"名前を変更しました: {oldName} → {newName}（Ctrl+Z で元に戻せます）");
        }
        catch (IOException ex)
        {
            MessageBox.Show(this, ex.Message, "名前を変更できませんでした", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            UseWaitCursor = false;
        }
    }

    /// <summary>「新しいフォルダー」、あれば「新しいフォルダー (2)」…（エクスプローラーと同じ付け方）</summary>
    private static string UniqueFolderName(string parent)
    {
        const string baseName = "新しいフォルダー";
        string name = baseName;
        for (int i = 2; Directory.Exists(Path.Combine(parent, name)) || File.Exists(Path.Combine(parent, name)); i++)
            name = $"{baseName} ({i})";
        return name;
    }

    // ---- アドレスバー・戻る / 進む / 上へ ----

    private Control BuildToolBar()
    {
        foreach (var (button, tip) in new[]
                 {
                     (_menuButton, "メニュー (Alt)"), (_sidebarButton, "サイドバーの表示 / 非表示 (Ctrl+Shift+B)"),
                     (_backButton, "戻る (Alt+←)"), (_forwardButton, "進む (Alt+→)"), (_upButton, "上のフォルダへ (Alt+↑ / Backspace)"),
                     (_sortButton, "並び順"), (_inspectorButton, "詳細パネル (Ctrl+I)"),
                     (_terminalButton, "今のフォルダを PowerShell で開く (Ctrl+T)"),
                 })
            _toolTip.SetToolTip(button, tip);
        _toolbar.AddLeft(_menuButton, _sidebarButton, ToolBar.Separator, _backButton, _forwardButton, _upButton);
        _toolbar.SetFill(_addressBox);
        _addressBox.SegmentClicked += async (_, path) => await LoadFolderAsync(path);
        _terminalButton.Click += (_, _) => OpenTerminal(_folder);
        _toolbar.AddRight(_sortButton, _inspectorButton);
        _inspectorButton.Click += (_, _) => ToggleDetails();
        _toolbar.MouseDown += OnMouseBackForward;

        _menuButton.Click += (_, _) => ShowMainMenu(selectFirst: false);
        _mainMenu.Closed += (_, _) =>
        {
            _menuButton.Active = false;
            _menuClosedAt = DateTime.UtcNow;
        };
        _sidebarButton.Click += (_, _) => SetSidebarVisible(_split.Panel1Collapsed);
        _backButton.Click += async (_, _) => await GoBackAsync();
        _forwardButton.Click += async (_, _) => await GoForwardAsync();
        _upButton.Click += async (_, _) => await GoUpAsync();

        AddSortItems(_sortMenu.Items);
        _sortButton.Click += (_, _) =>
        {
            if ((DateTime.UtcNow - _menuClosedAt).TotalMilliseconds < 150) return; // 開いているメニューを閉じるためのクリック
            _sortButton.Active = true;
            _sortMenu.Show(_sortButton, new Point(0, _sortButton.Height));
        };
        _sortMenu.Closed += (_, _) =>
        {
            _sortButton.Active = false;
            _menuClosedAt = DateTime.UtcNow;
        };
        UpdateSortChecks();

        _address.KeyDown += async (_, e) =>
        {
            if (_jumper.MoveSelection(e.KeyCode))
            {
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                if (_jumper.SelectedCommand is { } command) RunCommandCandidate(command);
                else if (_jumper.SelectedPath is string picked) await JumpToAsync(picked);
                else await NavigateFromAddressAsync();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                if (_jumper.ListVisible)
                {
                    _jumper.Hide();
                    return;
                }
                _address.Text = _folder ?? "";
                _grid.Focus();
            }
        };
        // クリックで全体を選択（すぐに上書き入力できる。エクスプローラーと同じ）
        _address.Enter += (_, _) => BeginInvoke(_address.SelectAll);

        return _toolbar;
    }

    // ---- フォルダジャンプ ----

    private void SetUpJump()
    {
        _jumper.FolderPicked += async path => await JumpToAsync(path);
        _jumper.CommandPicked += RunCommandCandidate;
        _jumper.Attach();
    }

    /// <summary>☰ メニューから、アドレスバーの入力に合うコマンドの候補を探す（今使えるかどうかを合わせてから）</summary>
    private List<CommandCandidate> FindCommands(string text, int max)
    {
        UpdateCommandEnabled();
        return MenuSearch.Find(_mainMenu.Items, text, max);
    }

    private void RunCommandCandidate(CommandCandidate command)
    {
        if (!command.Enabled)
        {
            System.Media.SystemSounds.Beep.Play();
            Notify($"「{command.Name}」は今は実行できません（対象の画像を選んでから）");
            // クリックで一覧にフォーカスが移っていたら、入力の続きができるようにアドレスバーへ戻す（入力した文字はそのまま）
            if (!_address.Focused)
            {
                _address.Focus();
                BeginInvoke(() => _address.Select(_address.TextLength, 0));
            }
            return;
        }
        _jumper.Hide();
        _address.Text = _folder ?? "";
        _grid.Focus(); // アドレスバーから離れてから実行する（ダイアログ・キー操作が一覧に戻るように）
        command.Run();
    }

    private async Task JumpToAsync(string path)
    {
        _jumper.Hide();
        if (!Directory.Exists(path))
        {
            System.Media.SystemSounds.Beep.Play();
            Notify($"フォルダが見つかりません（移動・削除された可能性があります）: {path}");
            return;
        }
        _grid.Focus(); // 先にフォーカスを移しておくと、読み込み後にアドレスバーが移動先のパスに更新される
        await LoadFolderAsync(path);
    }

    /// <summary>Ctrl+J: 空のアドレスバーから入力を始める</summary>
    private void StartJump()
    {
        _addressBox.BeginEdit();
        _address.Text = "";
    }

    /// <summary>設定の画質を保存の処理に入れる（未設定なら既定）</summary>
    private void ApplySaveQuality()
    {
        ImageSaver.JpegQuality = _settings.JpegQuality ?? ImageSaver.DefaultQuality;
        ImageSaver.WebpQuality = _settings.WebpQuality ?? ImageSaver.DefaultQuality;
    }

    /// <summary>設定の「画像以外のファイルも表示」「隠しファイル・フォルダーも表示」を一覧の読み込みに入れる</summary>
    private void ApplyListingSettings()
    {
        FolderListing.ShowOtherFiles = _settings.ShowOtherFiles == true;
        FolderListing.ShowHidden = _settings.ShowHidden == true;
    }

    /// <summary>表示の設定を変えた: 開いているフォルダとフォルダツリーを読み直す</summary>
    private async Task ApplyListingSettingsAsync()
    {
        ApplyListingSettings();
        _tree.ResetChildren();
        if (_folder == null) return;
        _ = _tree.RevealAsync(_folder);
        await LoadFolderAsync(_folder, NavKind.Reload);
    }

    private void ShowSaveQuality()
    {
        using var dlg = new SaveQualityDialog(ImageSaver.JpegQuality, ImageSaver.WebpQuality);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        ((ISettingsAccess)this).UpdateSettings(s => s with { JpegQuality = dlg.JpegQuality, WebpQuality = dlg.WebpQuality });
        ApplySaveQuality();
    }

    private void ShowJumpSettings()
    {
        using var dlg = new JumpSettingsDialog(_settings.EffectiveJumpRoots, _settings.UseEverything, _jumper.Service);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        bool rootsChanged = !dlg.Roots.SequenceEqual(_settings.EffectiveJumpRoots, StringComparer.OrdinalIgnoreCase);
        _settings = _settings with { JumpRoots = dlg.Roots.ToList(), UseEverything = dlg.UseEverything };
        try
        {
            _settingsStore.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify($"設定を保存できませんでした（この起動中だけ有効）: {ex.Message}");
        }
        if (rootsChanged) _jumper.Service.Rebuild(_settings.EffectiveJumpRoots);
    }

    private async Task NavigateFromAddressAsync()
    {
        if (FolderListing.Normalize(_address.Text) is string folder)
        {
            _grid.Focus(); // 先にフォーカスを移しておくと、読み込み後にアドレスバーが正規化したパスに更新される
            await LoadFolderAsync(folder);
        }
        else
        {
            System.Media.SystemSounds.Beep.Play();
            Notify($"フォルダが見つかりません: {_address.Text.Trim()}");
            _address.SelectAll();
        }
    }

    private void SetHome(string folder)
    {
        _settings = _settings with { HomeFolder = folder };
        try
        {
            _settingsStore.Save(_settings);
            Notify($"ホームフォルダを設定しました: {folder}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify($"設定を保存できませんでした（この起動中だけ有効）: {ex.Message}");
        }
        _tree.SetHome(HomeFolder);
        if (_folder != null) _ = _tree.RevealAsync(_folder);
    }

    private void ChooseHome()
    {
        using var dlg = new FolderBrowserDialog { InitialDirectory = HomeFolder, Description = "ホームフォルダを選んでください" };
        if (dlg.ShowDialog(this) == DialogResult.OK) SetHome(dlg.SelectedPath);
    }

    // ---- お気に入り ----

    private void AddFavorite(string? folder)
    {
        if (folder == null) return;
        if (ArchivePath.IsArchiveFolder(folder))
        {
            Notify("ZIP の中はお気に入りにできません");
            return;
        }
        if (FavoriteFolders.Contains(Favorites, folder))
        {
            Notify($"もうお気に入りに入っています: {folder}");
            return;
        }
        if (FavoriteFolders.Add(Favorites, folder) is not { } favorites)
        {
            Notify($"お気に入りは {FavoriteFolders.Max} 件までです（使わないものを外してから追加してください）");
            return;
        }
        UpdateFavorites(favorites);
        Notify(favorites.Count <= FavoriteFolders.ShortcutCount
            ? $"お気に入りに追加しました（Ctrl+{favorites.Count} で開けます）: {folder}"
            : $"お気に入りに追加しました: {folder}");
    }

    private void RemoveFavorite(string folder)
    {
        if (FavoriteFolders.Remove(Favorites, folder) is not { } favorites) return;
        UpdateFavorites(favorites);
        Notify($"お気に入りから外しました: {folder}");
    }

    private void MoveFavorite(string folder, int delta)
    {
        if (FavoriteFolders.Move(Favorites, folder, delta) is { } favorites) UpdateFavorites(favorites);
    }

    /// <summary>お気に入りを保存して、ツリー・☰ メニューに出しているものを作り直す</summary>
    private void UpdateFavorites(IReadOnlyList<string> favorites)
    {
        ((ISettingsAccess)this).UpdateSettings(s => s with { Favorites = favorites.Count > 0 ? favorites : null });
        _tree.SetFavorites(Favorites);
        if (_folder != null) _ = _tree.RevealAsync(_folder); // 今のフォルダがお気に入りの中なら、そちら側で選び直す
        BuildFavoritesMenu();
    }

    /// <summary>☰ → 移動 → お気に入り の中身（登録した順。先頭から 9 つは Ctrl+1〜9）</summary>
    private void BuildFavoritesMenu()
    {
        var items = _favoritesMenu.DropDownItems;
        items.Clear();
        var favorites = Favorites;
        if (favorites.Count == 0)
            items.Add(new ToolStripMenuItem("（お気に入りはまだありません）") { Enabled = false });
        for (int i = 0; i < favorites.Count; i++)
        {
            string folder = favorites[i];
            string label = FavoriteFolders.Label(folder).Replace("&", "&&"); // & をアクセスキーの印にしない
            bool shortcut = i < FavoriteFolders.ShortcutCount;
            items.Add(new ToolStripMenuItem(shortcut ? $"&{i + 1}  {label}" : label, null, async (_, _) => await OpenFavoriteAsync(folder))
            {
                ShortcutKeyDisplayString = shortcut ? $"Ctrl+{i + 1}" : null,
                ToolTipText = folder,
            });
        }
        items.Add(new ToolStripSeparator());
        items.Add(_addFavoriteItem);
        items.Add(_removeFavoriteItem);
    }

    /// <summary>
    /// お気に入りを開く。見つからなければお知らせで伝え、ツリーの選択を今のフォルダに戻す。
    /// あるかどうかは別スレッドで確かめる（つながっていないネットワーク上のフォルダ・ドライブは、確かめるだけで長く待たされることがあるので）
    /// </summary>
    private async Task OpenFavoriteAsync(string folder)
    {
        int version = ++_favoriteOpenVersion;
        bool exists = await Task.Run(() => Directory.Exists(folder));
        if (version != _favoriteOpenVersion) return; // 確かめている間に、ほかのお気に入り・ツリーのフォルダを選んだ（後から選んだほうを開く）
        if (!exists)
        {
            System.Media.SystemSounds.Beep.Play();
            Notify($"お気に入りのフォルダが見つかりません（移動・削除された可能性があります）: {folder}");
            if (_folder != null) await _tree.RevealAsync(_folder);
            return;
        }
        if (_address.Focused)
        {
            _jumper.Hide();
            _grid.Focus(); // 先にフォーカスを移しておくと、読み込み後にアドレスバーが移動先のパスに更新される
        }
        await LoadFolderAsync(folder);
    }

    /// <summary>
    /// 修飾キー＋1〜9 なら、その番号（0 から）。Ctrl はお気に入り、Alt は外部アプリ。
    /// テンキーは Ctrl だけ（Alt＋テンキーは Windows の文字コード入力に使う）
    /// </summary>
    private static int? NumberShortcutIndex(Keys keyData, Keys modifier)
    {
        if ((keyData & Keys.Modifiers) != modifier) return null;
        var key = keyData & Keys.KeyCode;
        if (key is >= Keys.D1 and <= Keys.D9) return key - Keys.D1;
        if (modifier == Keys.Control && key is >= Keys.NumPad1 and <= Keys.NumPad9) return key - Keys.NumPad1;
        return null;
    }

    // ---- 外部アプリ ----

    /// <summary>「外部アプリで開く」のメニューを 1 つ作る（中身は BuildExternalAppMenus が入れる）</summary>
    private ToolStripMenuItem ExternalAppsMenu(string text)
    {
        var menu = new ToolStripMenuItem(text);
        _externalMenus.Add(menu);
        return menu;
    }

    /// <summary>登録したアプリ（先頭から 9 つは Alt+1〜9）・プログラムから開く・登録 を、「外部アプリで開く」のメニューすべてに入れ直す</summary>
    private void BuildExternalAppMenus()
    {
        var apps = ExternalApps.Normalize(_settings.ExternalApps);
        _externalCommands = apps.Select(a => new OpenInAppCommand(this, a)).ToList();
        _externalItems.Clear();
        foreach (var menu in _externalMenus)
        {
            menu.DropDownItems.Clear();
            for (int i = 0; i < apps.Count; i++)
            {
                var cmd = _externalCommands[i];
                string label = apps[i].Name.Replace("&", "&&"); // & をアクセスキーの印にしない
                bool shortcut = i < ExternalApps.ShortcutCount;
                var item = new ToolStripMenuItem(shortcut ? $"&{i + 1}  {label}" : label, null, async (_, _) => await OpenInAppAsync(cmd))
                {
                    ShortcutKeyDisplayString = shortcut ? $"Alt+{i + 1}" : null,
                    ToolTipText = apps[i].Path,
                };
                menu.DropDownItems.Add(item);
                _externalItems.Add((item, cmd));
            }
            if (apps.Count > 0) menu.DropDownItems.Add(new ToolStripSeparator());
            var choose = new ToolStripMenuItem("プログラムから開く(&W)...", null, (_, _) => ChooseProgram());
            menu.DropDownItems.Add(choose);
            _externalItems.Add((choose, null));
            menu.DropDownItems.Add(new ToolStripMenuItem("外部アプリの登録(&R)...", null, (_, _) => ShowExternalApps()));
        }
        UpdateCommandEnabled();
    }

    private void ShowExternalApps()
    {
        using var dlg = new ExternalAppsDialog(ExternalApps.Normalize(_settings.ExternalApps), InstalledApps.FindImageApps, StoreApps.FindAll);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var apps = dlg.Apps;
        ((ISettingsAccess)this).UpdateSettings(s => s with { ExternalApps = apps.Count > 0 ? apps : null });
        BuildExternalAppMenus();
    }

    /// <summary>
    /// ほかのアプリへ渡す前に、保存していない補正があれば保存するか聞く（アプリが開くのは保存済みのファイルなので）。やめたら null。
    /// RAW など上書きできない形式は別の JPG に保存するので、元の画像の代わりにその JPG を渡す
    /// </summary>
    private async Task<IReadOnlyList<string>?> SaveBeforeOpenAsync(IReadOnlyList<string> paths)
    {
        if (!_quickLook.HasUnsavedAdjust) return paths;
        (string Source, string Target)? saved = null;
        if (!await _quickLook.ConfirmLeaveAsync((source, target) => saved = (source, target))) return null;
        return saved is not { } s ? paths
            : paths.Select(p => string.Equals(p, s.Source, StringComparison.OrdinalIgnoreCase) ? s.Target : p)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>対象の画像を外部アプリで開く</summary>
    private async Task OpenInAppAsync(OpenInAppCommand cmd)
    {
        var paths = TargetPaths(); // 保存すると一覧を読み直すので、対象は聞く前に決める
        if (CanRun(cmd, paths) && await SaveBeforeOpenAsync(PathsFor(cmd, paths)) is { } ready) await RunCommandAsync(cmd, ready);
    }

    /// <summary>Alt+1〜9: 登録した順のアプリで開く</summary>
    private void OpenInAppByNumber(int index)
    {
        if (index >= _externalCommands.Count)
            Notify(_externalCommands.Count == 0
                ? "外部アプリはまだ登録されていません（☰ → 画像 → 外部アプリで開く → 外部アプリの登録）"
                : $"外部アプリの {index + 1} 番目はまだありません（今は {_externalCommands.Count} 件）");
        else if (!CanRun(_externalCommands[index], TargetPaths()))
            Notify("外部アプリで開く画像を選んでください");
        else
            _ = OpenInAppAsync(_externalCommands[index]);
    }

    /// <summary>「プログラムから開く」に渡す画像（ちょうど 1 枚のときだけ。ZIP の中は渡せない）</summary>
    private string? SingleTargetImage() =>
        !_inArchive && ImagesOnly(TargetPaths()) is { Count: 1 } images ? images[0] : null;

    /// <summary>Windows の「プログラムから開く」を出す（登録していないアプリ用）</summary>
    private async void ChooseProgram()
    {
        if (SingleTargetImage() is not string image || await SaveBeforeOpenAsync(new[] { image }) is not [var path]) return;
        const int ErrorCancelled = 1223;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true, Verb = "openas" })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            // 選ばずに閉じた
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Notify($"開けませんでした: {Path.GetFileName(path)}（{ex.Message}）");
        }
    }

    /// <summary>フォルダツリーの右クリックメニュー（お気に入りの追加・外す・並べ替えと、PowerShell で開く）</summary>
    private void SetUpTreeMenu()
    {
        string? target = null;
        var add = new ToolStripMenuItem("お気に入りに追加", null, (_, _) => AddFavorite(target));
        var remove = new ToolStripMenuItem("お気に入りから外す", null, (_, _) =>
        {
            if (target != null) RemoveFavorite(target);
        });
        var up = new ToolStripMenuItem("お気に入りの中で上へ", null, (_, _) =>
        {
            if (target != null) MoveFavorite(target, -1);
        });
        var down = new ToolStripMenuItem("お気に入りの中で下へ", null, (_, _) =>
        {
            if (target != null) MoveFavorite(target, +1);
        });
        var terminal = new ToolStripMenuItem("PowerShell で開く", null, (_, _) => OpenTerminal(target));
        var newTab = new ToolStripMenuItem("新しいタブで開く", null, async (_, _) =>
        {
            if (target != null) await OpenInNewTabAsync(target);
        });
        var menu = new ContextMenuStrip();
        menu.Items.AddRange(new ToolStripItem[] { newTab, new ToolStripSeparator(), add, remove, up, down, new ToolStripSeparator(), terminal });
        menu.Opening += (_, e) =>
        {
            target = _tree.TakeMenuTarget();
            if (target == null)
            {
                e.Cancel = true; // フォルダの無い所（読み込み中の印・余白）
                return;
            }
            int index = FavoriteFolders.IndexOf(Favorites, target);
            add.Visible = index < 0;
            remove.Visible = up.Visible = down.Visible = index >= 0;
            up.Enabled = index > 0;
            down.Enabled = index >= 0 && index < Favorites.Count - 1;
        };
        _tree.ContextMenuStrip = menu;
    }

    // ---- PowerShell で開く ----

    /// <summary>「PowerShell の開き方」: PowerShell 7・Windows PowerShell・Windows Terminal から選ぶ（設定に覚える）</summary>
    private ToolStripMenuItem BuildTerminalMenu()
    {
        var menu = new ToolStripMenuItem("PowerShell の開き方(&W)");
        var current = TerminalLauncher.Parse(_settings.Terminal);
        foreach (var kind in TerminalLauncher.All)
        {
            var item = new ToolStripMenuItem(TerminalLabel(kind), null, (_, _) => SetTerminal(kind)) { Checked = kind == current };
            _terminalItems.Add((item, kind));
            menu.DropDownItems.Add(item);
        }
        // 入っているかは開くたびに確かめる（後から入れたり外したりできるので）
        menu.DropDownOpening += (_, _) =>
        {
            foreach (var (item, kind) in _terminalItems)
                item.Text = TerminalLauncher.Find(kind) == null ? $"{TerminalLabel(kind)}（見つかりません）" : TerminalLabel(kind);
        };
        return menu;
    }

    private static string TerminalLabel(TerminalKind kind) => kind switch
    {
        TerminalKind.PowerShell7 => "PowerShell 7（無ければ Windows PowerShell）",
        TerminalKind.WindowsTerminal => "Windows Terminal（既定のプロファイル）",
        _ => TerminalLauncher.DisplayName(kind),
    };

    private void SetTerminal(TerminalKind kind)
    {
        foreach (var (item, k) in _terminalItems) item.Checked = k == kind;
        ((ISettingsAccess)this).UpdateSettings(s => s with { Terminal = TerminalLauncher.ToSetting(kind) });
        Notify(TerminalLauncher.Find(kind) == null
            ? $"PowerShell で開くときは {TerminalLauncher.DisplayName(kind)} を使います（今は見つからないので、代わりのもので開きます）"
            : $"PowerShell で開くときは {TerminalLauncher.DisplayName(kind)} を使います");
    }

    /// <summary>フォルダで PowerShell（選んだもの）を開く。ZIP の中なら、その ZIP があるフォルダで開く</summary>
    private void OpenTerminal(string? folder)
    {
        if (folder == null) return;
        var preferred = TerminalLauncher.Parse(_settings.Terminal);
        if (TerminalLauncher.Plan(preferred, folder, TerminalLauncher.Find) is not { } start)
        {
            Notify("PowerShell が見つかりません");
            return;
        }
        if (!Directory.Exists(start.WorkingDirectory))
        {
            Notify($"フォルダが見つかりません: {start.WorkingDirectory}");
            return;
        }
        const int ErrorCancelled = 1223;
        var info = new System.Diagnostics.ProcessStartInfo(start.FileName, start.Arguments)
        {
            UseShellExecute = true,
            WorkingDirectory = start.WorkingDirectory,
        };
        try
        {
            System.Diagnostics.Process.Start(info)?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return; // 確認の画面でやめた
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Notify($"{TerminalLauncher.DisplayName(start.Kind)} を開けませんでした（{ex.Message}）");
            return;
        }
        // 既定（PowerShell 7）のまま Windows PowerShell で開いたときは、毎回知らせない（PowerShell 7 を入れていない人が多いので）
        if (start.FellBack && _settings.Terminal != null)
            Notify($"{TerminalLauncher.DisplayName(preferred)} が見つからないので、{TerminalLauncher.DisplayName(start.Kind)} で開きました");
    }

    // 戻る / 進むは履歴を動かしてから読みに行くので、保存していない補正の確認は履歴を動かす前にする（やめたら履歴もそのまま）
    private async Task GoBackAsync()
    {
        if (!_history.CanGoBack || !await ConfirmUnsavedAdjustAsync()) return;
        if (_history.GoBack() is string path) await LoadFolderAsync(path, NavKind.Back);
    }

    private async Task GoForwardAsync()
    {
        if (!_history.CanGoForward || !await ConfirmUnsavedAdjustAsync()) return;
        if (_history.GoForward() is string path) await LoadFolderAsync(path, NavKind.Forward);
    }

    /// <summary>1 枚表示に保存していない補正があれば、保存するか聞く。先へ進んでよければ true</summary>
    private async Task<bool> ConfirmUnsavedAdjustAsync() => !_quickLook.HasUnsavedAdjust || await _quickLook.ConfirmLeaveAsync();

    private async Task GoUpAsync()
    {
        if (_folder != null && FolderListing.Parent(_folder) is string parent) await LoadFolderAsync(parent);
    }

    private void UpdateNavigationState()
    {
        _backButton.Enabled = _backItem.Enabled = _history.CanGoBack;
        _forwardButton.Enabled = _forwardItem.Enabled = _history.CanGoForward;
        _upButton.Enabled = _upItem.Enabled = _folder != null && FolderListing.Parent(_folder) != null;
        _terminalButton.Enabled = _folder != null;
    }

    /// <summary>マウスの戻る / 進むボタン</summary>
    private async void OnMouseBackForward(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.XButton1) await GoBackAsync();
        else if (e.Button == MouseButtons.XButton2) await GoForwardAsync();
    }

    /// <summary>Backspace で上のフォルダへ（アドレスバーで文字を消しているときは除く）</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Back && !_address.Focused)
        {
            _ = GoUpAsync();
            return true;
        }
        // F2: 一覧で 1 つだけ選んでいれば、その場で名前を入力する（エクスプローラーと同じ）。
        // チェックした画像が対象のとき・2 つ以上のときは名前の変更コマンド（連番など）のダイアログ
        if (keyData == Keys.F2 && _grid.Focused && _target == ActionTarget.Selection && _grid.BeginNameEditOnSelection())
            return true;
        // 一覧の外（ツリーなど）で押したときは、フォルダのタイル 1 つならフォルダー名の変更のダイアログ
        if (keyData == Keys.F2 && !_address.Focused && SelectedSingleFolder() != null)
        {
            _ = RenameFolderAsync();
            return true;
        }
        // アドレスバーでは文字の編集を優先（画像のコピー・削除などにしない）
        if (_address.Focused && keyData is Keys.Delete or (Keys.Control | Keys.C) or (Keys.Control | Keys.X)
                or (Keys.Control | Keys.V) or (Keys.Control | Keys.A) or (Keys.Control | Keys.Z))
            return false;
        if (keyData == Keys.Escape && _grid.Focused && _grid.SelectedCount > 0)
        {
            _grid.ClearSelection();
            return true;
        }
        if (keyData == Keys.F10)
        {
            ShowMainMenu(selectFirst: true);
            return true;
        }
        // Ctrl+1〜9: お気に入りの 1〜9 番目を開く（並びが変わるので、メニューの項目ではなくここで振り分ける）
        if (NumberShortcutIndex(keyData, Keys.Control) is int n)
        {
            var favorites = Favorites;
            if (n < favorites.Count) _ = OpenFavoriteAsync(favorites[n]);
            else Notify(favorites.Count == 0
                ? "お気に入りはまだありません（☰ → 移動 → お気に入り、またはフォルダツリーの右クリックで追加）"
                : $"お気に入りの {n + 1} 番目はまだありません（今は {favorites.Count} 件）");
            return true;
        }
        // Alt+1〜9: 登録した外部アプリで開く（登録を変えると中身が変わるので、これもここで振り分ける）
        if (NumberShortcutIndex(keyData, Keys.Alt) is int app)
        {
            OpenInAppByNumber(app);
            return true;
        }
        if (_menuShortcuts.TryGetValue(keyData, out var item))
        {
            UpdateCommandEnabled(); // 貼り付けなどはクリップボード次第なので押したときに確かめる
            if (item.Enabled)
            {
                item.PerformClick();
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ---- フッターの操作ボタン（画像を選んでいる間） ----

    private void SetUpActionBar()
    {
        var bar = _footer.Actions;
        _targetChecked.Icon = Icons.Dot(Theme.Current.Check);
        _targetSelection.Click += (_, _) => SetTarget(ActionTarget.Selection);
        _targetChecked.Click += (_, _) => SetTarget(ActionTarget.Checked);
        _toolTip.SetToolTip(_targetSelection, "選択中の項目に対して実行");
        _toolTip.SetToolTip(_targetChecked, "チェックした項目に対して実行（選択し直さなくてよい）");
        bar.AddTargets(_targetSelection, _targetChecked);

        IconButton Action(string id, string text, IconPainter icon, bool danger = false)
        {
            var cmd = _registry.Find(id) ?? throw new InvalidOperationException($"コマンドが登録されていません: {id}");
            string shortcut = ShortcutText(cmd);
            var button = new IconButton { Text = text, Icon = icon, Danger = danger, Hint = shortcut, AccessibleName = cmd.Name };
            _toolTip.SetToolTip(button, shortcut.Length > 0 ? $"{cmd.Name.TrimEnd('.')} ({shortcut})" : cmd.Name.TrimEnd('.'));
            button.Click += async (_, _) => await ExecuteAsync(cmd);
            _actionButtons.Add((button, cmd));
            return button;
        }

        // リサイズ ▾: 本体は設定画面、▾ は前回の設定のまま実行
        var resizeMenu = new ContextMenuStrip();
        var resizeMore = new IconButton { DropDown = true, AccessibleName = "リサイズのその他" };
        _toolTip.SetToolTip(resizeMore, "前回の設定のまま実行");
        resizeMore.Click += (_, _) => ShowFooterMenu(resizeMore, resizeMenu, () => BuildResizeMenu(resizeMenu));

        var move = new IconButton { Text = "移動", Icon = Icons.Move, DropDown = true, AccessibleName = "移動" };
        _toolTip.SetToolTip(move, "最近の移動先へ移動（Ctrl を押しながら選ぶとコピー）");
        move.Click += (_, _) => ShowFooterMenu(move, _moveMenu, BuildMoveMenu);
        // 回転 ▾: 右に 90°・左に 90°・180° を選ぶ
        var rotate = new IconButton { Text = "回転", Icon = Icons.Rotate, DropDown = true, AccessibleName = "回転" };
        _toolTip.SetToolTip(rotate, "選んだ画像を回転して上書き保存");
        rotate.Click += (_, _) => ShowFooterMenu(rotate, _rotateMenu, null);
        foreach (var id in new[] { "image.rotateRight", "image.rotateLeft", "image.rotate180" })
            if (_registry.Find(id) is { } cmd) _rotateMenu.Items.Add(CreateCommandItem(cmd, withShortcut: false));
        _rotateMenu.Opening += (_, _) => UpdateCommandEnabled();
        _rotateButton = rotate;
        var more = new IconButton { Icon = Icons.More, AccessibleName = "その他の操作" };
        _toolTip.SetToolTip(more, "その他の操作");
        more.Click += (_, _) => ShowFooterMenu(more, _moreMenu, null);
        bar.AddActions(Action("image.resize", "リサイズ", Icons.Resize), resizeMore, Action("image.crop", "切り抜き", Icons.Crop), Action("image.mask", "モザイク", Icons.Mosaic), Action("image.annotate", "枠・文字", Icons.Annotate), rotate,
            Action("image.adjust", "補正", Icons.Adjust), Action("image.combine", "連結", Icons.Combine), Action("file.rename", "名前", Icons.Rename), move, more);

        var clear = new IconButton { Icon = Icons.Close, AccessibleName = "選択を解除" };
        _toolTip.SetToolTip(clear, "選択を解除 (Esc)");
        clear.Click += (_, _) => _grid.ClearSelection();
        bar.AddTrailing(Action("file.delete", "削除", Icons.Trash, danger: true), clear);

        // ⋯: ボタンに出していない操作
        foreach (var id in new[] { "edit.cut", "edit.copy", "file.copyTo", "file.copyPaths", "file.revealInExplorer" })
            if (_registry.Find(id) is { } cmd) _moreMenu.Items.Add(CreateCommandItem(cmd, withShortcut: false));
        _moreMenu.Items.Add(ExternalAppsMenu("外部アプリで開く"));
        _moreMenu.Items.Add(new ToolStripSeparator());
        _moreMenu.Items.Add(new ToolStripMenuItem("チェックを付ける", null, (_, _) => _grid.SetMarkOnSelected(true)) { ShortcutKeyDisplayString = "Shift+¥" });
        _moreMenu.Items.Add(new ToolStripMenuItem("チェックを外す", null, (_, _) => _grid.SetMarkOnSelected(false)));
        _moreMenu.Opening += (_, _) => UpdateCommandEnabled();
    }

    private string ShortcutText(IImageCommand cmd)
    {
        var keys = Shortcuts.Parse(_registry.ShortcutOf(cmd));
        return keys switch
        {
            Keys.None => "",
            Keys.Delete => "Del",
            _ => new KeysConverter().ConvertToString(keys) ?? "",
        };
    }

    private void SetTarget(ActionTarget target)
    {
        _target = target;
        UpdateCommandStates();
    }

    /// <summary>画像・フォルダを選んでいる間はフッターを操作ボタンに（高さは変えない）。ZIP の中のフォルダには使える操作が無いので数えない</summary>
    private void UpdateActionBar()
    {
        int selected = _grid.SelectedImages.Count + (_inArchive ? 0 : _grid.SelectedFolders.Count), marked = _grid.MarkedCount;
        _footer.ActionMode = selected > 0;
        if (selected == 0) return;
        _targetSelection.Text = $"選択 {selected}";
        _targetSelection.Active = _target == ActionTarget.Selection;
        _targetChecked.Text = $"チェック {marked}";
        _targetChecked.Active = _target == ActionTarget.Checked;
        _footer.Actions.SetShown(_targetChecked, marked > 0);
        _footer.Actions.PerformLayout();
    }

    /// <summary>フッターのボタンから上向きにメニューを開く（開いているときのクリックは閉じるだけ）</summary>
    private void ShowFooterMenu(IconButton button, ContextMenuStrip menu, Action? build)
    {
        if ((DateTime.UtcNow - _menuClosedAt).TotalMilliseconds < 150) return;
        build?.Invoke();
        button.Active = true;
        void Closed(object? s, ToolStripDropDownClosedEventArgs e)
        {
            menu.Closed -= Closed;
            button.Active = false;
            _menuClosedAt = DateTime.UtcNow;
        }
        menu.Closed += Closed;
        menu.Show(button, new Point(0, 0), ToolStripDropDownDirection.AboveRight);
    }

    /// <summary>リサイズ ▾: 前回の設定のまま実行（設定の説明付き）と、設定を開く</summary>
    private void BuildResizeMenu(ContextMenuStrip menu)
    {
        menu.Items.Clear();
        if (_registry.Find("image.resizeQuick") is not { } quick || _registry.Find("image.resize") is not { } dialog) return;
        var options = _settings.Resize;
        var paths = TargetPaths();
        menu.Items.Add(new ToolStripMenuItem(quick.Name, null, async (_, _) => await ExecuteAsync(quick))
        {
            ShortcutKeyDisplayString = ShortcutText(quick),
            Enabled = CanRun(quick, paths),
            ToolTipText = options == null ? "前回の設定がまだありません（設定画面を開きます）" : null,
        });
        menu.Items.Add(new ToolStripMenuItem(options == null ? "（前回の設定なし）"
            : $"{Core.Editing.Converter.Describe(options)}・{Core.Editing.Converter.DescribeOutput(options)}") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("設定を開く...", null, async (_, _) => await ExecuteAsync(dialog))
        {
            ShortcutKeyDisplayString = ShortcutText(dialog),
            Enabled = CanRun(dialog, paths),
        });
    }

    /// <summary>移動 ▾: 最近の移動先（数字キーで選べる。Ctrl を押しながらでコピー）と、探して移動 / コピー</summary>
    private void BuildMoveMenu()
    {
        _moveMenu.Items.Clear();
        var recent = (_settings.RecentDestinations ?? Array.Empty<string>())
            .Where(f => Directory.Exists(f) && !string.Equals(f, _folder, StringComparison.OrdinalIgnoreCase))
            .Take(9).ToList();
        if (_inArchive)
            _moveMenu.Items.Add(new ToolStripMenuItem("ZIP の中の画像はコピーします") { Enabled = false });
        if (recent.Count == 0)
            _moveMenu.Items.Add(new ToolStripMenuItem("最近の移動先はまだありません") { Enabled = false });
        for (int i = 0; i < recent.Count; i++)
        {
            string folder = recent[i];
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
            _moveMenu.Items.Add(new ToolStripMenuItem($"&{i + 1}  {(name.Length > 0 ? name : folder)}", null,
                async (_, _) => await TransferToAsync(folder, move: (ModifierKeys & Keys.Control) == 0))
            {
                ShortcutKeyDisplayString = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder)) ?? "",
                ToolTipText = folder,
            });
        }
        _moveMenu.Items.Add(new ToolStripSeparator());
        foreach (var id in new[] { "file.moveTo", "file.copyTo" })
        {
            if (_registry.Find(id) is not { } cmd) continue;
            _moveMenu.Items.Add(new ToolStripMenuItem(cmd.Name.Replace("フォルダーへ", "フォルダーを探して"), null, async (_, _) => await ExecuteAsync(cmd))
            {
                ShortcutKeyDisplayString = ShortcutText(cmd),
                Enabled = CanRun(cmd, TargetPaths()),
            });
        }
    }

    private async Task TransferToAsync(string folder, bool move)
    {
        // 「フォルダーへ移動」と同じ対象（選択中のフォルダのタイルも）
        var paths = _registry.Find("file.moveTo") is { } cmd ? PathsFor(cmd, TargetPaths()) : TargetPaths();
        if (paths.Count == 0) return;
        ((ISettingsAccess)this).UpdateSettings(s => s.WithRecentDestination(folder));
        try
        {
            // ZIP の中の画像は移動できないので、一時フォルダへ書き出したものをコピーする
            if (_inArchive)
            {
                move = false;
                paths = await Task.Run(() => ArchiveExport.ToFiles(paths));
            }
            await FileTransfer.RunAsync(this, paths, folder, move, Handle);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, move ? "移動できませんでした" : "コピーできませんでした", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ---- ☰ メニュー・サイドバー・テーマ ----

    private void ShowMainMenu(bool selectFirst)
    {
        if (_mainMenu.Visible || (DateTime.UtcNow - _menuClosedAt).TotalMilliseconds < 150) return; // 開いているメニューを閉じるためのクリック
        _menuButton.Active = true;
        _mainMenu.Show(_menuButton, new Point(0, _menuButton.Height));
        if (selectFirst && _mainMenu.Items.Count > 0) _mainMenu.Items[0].Select();
    }

    /// <summary>
    /// ☰ メニューの項目のショートカットを覚えて、項目には表示だけ残す（表示していないメニューのショートカットは
    /// WinForms では働かないため ProcessCmdKey で振り分ける）。Alt だけを押して離すと ☰ を開く
    /// </summary>
    private void SetUpMenuKeys()
    {
        var converter = new KeysConverter();
        void Collect(ToolStripItemCollection items)
        {
            foreach (var item in items.OfType<ToolStripMenuItem>())
            {
                if (item.ShortcutKeys != Keys.None)
                {
                    item.ShortcutKeyDisplayString ??= converter.ConvertToString(item.ShortcutKeys);
                    _menuShortcuts[item.ShortcutKeys] = item;
                    item.ShortcutKeys = Keys.None;
                }
                Collect(item.DropDownItems);
            }
        }
        Collect(_mainMenu.Items);

        var altFilter = new AltKeyFilter(this, () => ShowMainMenu(selectFirst: true));
        Application.AddMessageFilter(altFilter);
        // Alt+Tab でほかのウィンドウへ移ると、Tab と Alt を離したことはそのウィンドウに届く。準備したままにすると、
        // 戻ってきたときの Alt を離したこと（Alt+Tab で戻ると、こちらに届く）で ☰ が開いて残ってしまう
        Deactivate += (_, _) => altFilter.Disarm();
        FormClosed += (_, _) => Application.RemoveMessageFilter(altFilter);
    }

    /// <summary>Alt を押して、ほかのキーを押さずに離したとき（メニューバーと同じ操作で ☰ を開く）</summary>
    private sealed class AltKeyFilter(Form form, Action open) : IMessageFilter
    {
        private const int WmKeyDown = 0x100, WmSysKeyDown = 0x104, WmSysKeyUp = 0x105, WmLButtonDown = 0x201, WmRButtonDown = 0x204;
        private const int VkMenu = 0x12;
        private bool _armed;

        /// <summary>ウィンドウが切り替わった: Alt を押したことを忘れる</summary>
        public void Disarm() => _armed = false;

        public bool PreFilterMessage(ref Message m)
        {
            switch (m.Msg)
            {
                case WmSysKeyDown when (int)m.WParam == VkMenu:
                    if (((long)m.LParam & (1L << 30)) == 0) _armed = Form.ActiveForm == form; // 押し続けの繰り返しは無視
                    break;
                case WmSysKeyDown or WmKeyDown or WmLButtonDown or WmRButtonDown:
                    _armed = false;
                    break;
                case WmSysKeyUp when (int)m.WParam == VkMenu:
                    bool armed = _armed && Form.ActiveForm == form;
                    _armed = false;
                    if (!armed) break;
                    open();
                    return true; // Windows のシステムメニューにフォーカスを移さない
            }
            return false;
        }
    }

    private void SetSidebarVisible(bool visible)
    {
        if (!visible && _tree.ContainsFocus) _grid.Focus(); // 隠れたツリーにフォーカスを残さない
        _split.Panel1Collapsed = !visible;
        _sidebarItem.Checked = visible;
        ((ISettingsAccess)this).UpdateSettings(s => s with { SidebarVisible = visible ? null : false });
    }

    /// <summary>ⓘ / Ctrl+I: 1 枚表示の間はその詳細パネル、それ以外は一覧の右の詳細パネルを出す / 閉じる</summary>
    private void ToggleDetails()
    {
        if (_quickLook.Visible) _quickLook.ToggleDetails();
        else SetInspectorVisible(!_inspectorItem.Checked);
    }

    private void SetInspectorVisible(bool visible)
    {
        _inspectorItem.Checked = _inspectorButton.Active = visible;
        _inspector.Visible = visible && !_quickLook.Visible && !_compare.Visible;
        _footer.SelectionInfo = visible ? "" : _selectionText;
        ((ISettingsAccess)this).UpdateSettings(s => s with { InspectorVisible = visible ? null : false });
    }

    private void SetThemeMode(ThemeMode mode)
    {
        ((ISettingsAccess)this).UpdateSettings(s => s with { Theme = Theme.ToSetting(mode) });
        foreach (var (item, m) in _themeItems) item.Checked = m == mode;
        Theme.SetMode(mode); // 変わっていれば OnThemeChanged が呼ばれる
    }

    private void OnThemeChanged(object? sender, EventArgs e) => ApplyTheme();

    /// <summary>今の配色を画面の各部品に当てる</summary>
    private void ApplyTheme()
    {
        var p = Theme.Current;
        BackColor = p.Background;
        _toolbar.ApplyTheme();
        _footer.ApplyTheme();
        _addressBox.ApplyTheme();
        _tabBar.ApplyTheme();
        _split.BackColor = p.Background;
        _split.Panel1.BackColor = p.Border;
        _split.Panel2.BackColor = p.Background;
        _tree.ApplyTheme();
        _grid.ApplyTheme();
        _jumper.ApplyTheme();
        _inspector.Invalidate();
        Theme.ApplyTitleBar(this);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
    }

    private void RegisterCommands()
    {
        _registry.Register(new CutFilesCommand());
        _registry.Register(new CopyFilesCommand());
        _registry.Register(new PasteFilesCommand(this));
        var resize = new ResizeCommand(this, this);
        _registry.Register(resize);
        _registry.Register(new QuickResizeCommand(this, this, resize));
        _registry.Register(new CropCommand(this));
        _registry.Register(new MaskCommand(this));
        _registry.Register(new AnnotateCommand(this));
        _registry.Register(new AdjustCommand(this, this, OpenAdjustInViewer));
        _registry.Register(new RotateCommand(this, RotateDirection.Right90));
        _registry.Register(new RotateCommand(this, RotateDirection.Left90));
        _registry.Register(new RotateCommand(this, RotateDirection.Half));
        _registry.Register(new CombineCommand(this, this));
        _registry.Register(new RenameCommand(this));
        // フォルダの検索は使うときに _jumper へ頼む（コマンドの登録は _jumper を作るより前に行うので）
        _registry.Register(new MoveToFolderCommand(this, this, (query, ct) => _jumper.SearchFoldersAsync(query, ct)));
        _registry.Register(new CopyToFolderCommand(this, this, (query, ct) => _jumper.SearchFoldersAsync(query, ct)));
        _registry.Register(new DeleteCommand(this));
        _registry.Register(new CopyPathsCommand());
        _registry.Register(new RevealInExplorerCommand());

        foreach (var (shortcut, ids) in _registry.FindShortcutConflicts())
            System.Diagnostics.Debug.WriteLine($"ショートカット重複: {shortcut} → {string.Join(", ", ids)}");
    }

    // ---- メニュー ----

    /// <summary>☰ メニュー（今までのメニューバーの中身をそのまま入れる。ショートカットは SetUpMenuKeys で振り分ける）</summary>
    private ContextMenuStrip BuildMainMenu()
    {
        var menu = new ContextMenuStrip();
        var fileMenu = new ToolStripMenuItem("ファイル(&F)");
        fileMenu.DropDownItems.Add(new ToolStripMenuItem("フォルダを開く(&O)...", null,
            async (_, _) => await ChooseFolderAsync()) { ShortcutKeys = Keys.Control | Keys.O });
        fileMenu.DropDownItems.Add(NewFolderItem(new ToolStripMenuItem("新しいフォルダー(&N)...") { ShortcutKeys = Keys.Control | Keys.N }));
        fileMenu.DropDownItems.Add(RenameFolderItem("フォルダー名の変更(&M)..."));
        fileMenu.DropDownItems.Add(new ToolStripMenuItem("再読み込み(&R)", null,
            (_, _) => RequestRefresh()) { ShortcutKeys = Keys.F5 });
        fileMenu.DropDownItems.Add(new ToolStripSeparator());
        fileMenu.DropDownItems.Add(new ToolStripMenuItem("PowerShell で開く(&P)", null,
            (_, _) => OpenTerminal(_folder)) { ShortcutKeys = Keys.Control | Keys.T });
        fileMenu.DropDownItems.Add(BuildTerminalMenu());
        menu.Items.Add(fileMenu);

        var editMenu = new ToolStripMenuItem("編集(&E)");
        _undoItem = new ToolStripMenuItem("元に戻す(&U)", null, async (_, _) => await UndoRenameAsync())
            { ShortcutKeys = Keys.Control | Keys.Z, Enabled = false };
        editMenu.DropDownItems.Add(_undoItem);
        editMenu.DropDownItems.Add(new ToolStripSeparator());
        editMenu.DropDownItems.Add(new ToolStripMenuItem("すべて選択(&A)", null,
            (_, _) => _grid.SelectAll()) { ShortcutKeys = Keys.Control | Keys.A });
        editMenu.DropDownOpening += (_, _) => UpdateCommandEnabled();
        menu.Items.Add(editMenu);
        menu.Items.Add(BuildMarkMenu());
        menu.Items.Add(BuildViewMenu());
        menu.Items.Add(BuildGoMenu());

        // 登録済みコマンドをカテゴリ名のメニューに追加（同名のメニューがあればそこへ追記）
        foreach (var group in _registry.ByCategory())
        {
            var top = menu.Items.OfType<ToolStripMenuItem>()
                .FirstOrDefault(m => MenuSearch.StripMnemonic(m.Text) == group.Key);
            if (top == null)
            {
                top = new ToolStripMenuItem(group.Key);
                menu.Items.Add(top);
            }
            else
            {
                top.DropDownItems.Add(new ToolStripSeparator());
            }
            foreach (var cmd in group)
                top.DropDownItems.Add(CreateCommandItem(cmd, withShortcut: true));
        }

        // 保存の画質は画像の編集（リサイズ・切り抜き・連結）の保存に使うので、画像メニューの最後に置く
        var imageMenu = menu.Items.OfType<ToolStripMenuItem>().FirstOrDefault(m => MenuSearch.StripMnemonic(m.Text) == "画像");
        if (imageMenu != null)
        {
            imageMenu.DropDownItems.Add(new ToolStripSeparator());
            imageMenu.DropDownItems.Add(ExternalAppsMenu("外部アプリで開く(&X)"));
            imageMenu.DropDownItems.Add(new ToolStripMenuItem("保存の画質(&Q)...", null, (_, _) => ShowSaveQuality()));
        }

        fileMenu.DropDownItems.Add(new ToolStripSeparator());
        fileMenu.DropDownItems.Add(new ToolStripMenuItem("終了(&X)", null, (_, _) => Close()));

        var helpMenu = new ToolStripMenuItem("ヘルプ(&H)");
        var checkOnStartup = new ToolStripMenuItem("起動時に更新を確認(&S)") { CheckOnClick = true, Checked = _settings.CheckUpdatesOnStartup ?? true };
        checkOnStartup.CheckedChanged += (_, _) =>
            ((ISettingsAccess)this).UpdateSettings(s => s with { CheckUpdatesOnStartup = checkOnStartup.Checked });
        helpMenu.DropDownItems.Add(_updates.MenuItem);
        helpMenu.DropDownItems.Add(new ToolStripMenuItem("対応形式(&F)...", null, (_, _) => ShowSupportedFormats()));
        helpMenu.DropDownItems.Add(new ToolStripSeparator());
        helpMenu.DropDownItems.Add(new ToolStripMenuItem("更新を確認(&U)...", null, async (_, _) => await _updates.CheckAsync(manual: true)));
        helpMenu.DropDownItems.Add(checkOnStartup);
        helpMenu.DropDownItems.Add(new ToolStripSeparator());
        helpMenu.DropDownItems.Add(new ToolStripMenuItem("ライセンス(&L)...", null, (_, _) => ShowLicenses()));
        menu.Items.Add(helpMenu);

        // よく使うものを上に（カテゴリで増えたメニューはヘルプの前）
        string[] order = { "ファイル", "編集", "画像", "移動", "表示", "チェック" };
        var sorted = menu.Items.Cast<ToolStripItem>()
            .OrderBy(i => i == helpMenu ? int.MaxValue : Array.IndexOf(order, MenuSearch.StripMnemonic(i.Text)) is var n and >= 0 ? n : order.Length)
            .ToList();
        menu.Items.Clear();
        menu.Items.AddRange(sorted.ToArray());
        return menu;
    }

    /// <summary>移動メニュー</summary>
    private ToolStripMenuItem BuildGoMenu()
    {
        _addFavoriteItem.Click += (_, _) => AddFavorite(_folder);
        _removeFavoriteItem.Click += (_, _) =>
        {
            if (_folder != null) RemoveFavorite(_folder);
        };
        _favoritesMenu.DropDownOpening += (_, _) => UpdateCommandEnabled();
        BuildFavoritesMenu();

        var go = new ToolStripMenuItem("移動(&G)");
        _backItem = new ToolStripMenuItem("戻る(&B)", null, async (_, _) => await GoBackAsync()) { ShortcutKeys = Keys.Alt | Keys.Left };
        _forwardItem = new ToolStripMenuItem("進む(&F)", null, async (_, _) => await GoForwardAsync()) { ShortcutKeys = Keys.Alt | Keys.Right };
        _upItem = new ToolStripMenuItem("上のフォルダへ(&U)", null, async (_, _) => await GoUpAsync()) { ShortcutKeys = Keys.Alt | Keys.Up };
        var openLast = new ToolStripMenuItem("起動時に前回のフォルダを開く(&L)") { CheckOnClick = true, Checked = _settings.OpenLastFolder == true };
        openLast.CheckedChanged += (_, _) =>
            ((ISettingsAccess)this).UpdateSettings(s => s with { OpenLastFolder = openLast.Checked ? true : null });
        go.DropDownItems.AddRange(new ToolStripItem[]
        {
            _backItem, _forwardItem, _upItem,
            new ToolStripMenuItem("ホームへ(&H)", null, async (_, _) => await LoadFolderAsync(HomeFolder)) { ShortcutKeys = Keys.Alt | Keys.Home },
            new ToolStripSeparator(),
            new ToolStripMenuItem("今のフォルダをホームに設定(&S)", null, (_, _) =>
            {
                if (_inArchive) Notify("ZIP の中はホームにできません");
                else if (_folder != null) SetHome(_folder);
            }),
            new ToolStripMenuItem("ホームフォルダを選ぶ(&C)...", null, (_, _) => ChooseHome()),
            openLast,
            new ToolStripSeparator(),
            _favoritesMenu,
            BuildTabMenu(),
            new ToolStripSeparator(),
            new ToolStripMenuItem("アドレスバーに入力(&A)", null, (_, _) => _addressBox.BeginEdit()) { ShortcutKeys = Keys.Control | Keys.L },
            new ToolStripMenuItem("フォルダへジャンプ(&J)", null, (_, _) => StartJump()) { ShortcutKeys = Keys.Control | Keys.J },
            new ToolStripSeparator(),
            new ToolStripMenuItem("フォルダジャンプの設定(&O)...", null, (_, _) => ShowJumpSettings()),
        });
        return go;
    }

    /// <summary>表示メニュー（並び順）</summary>
    private ToolStripMenuItem BuildViewMenu()
    {
        var viewMenu = new ToolStripMenuItem("表示(&V)");
        AddSortItems(viewMenu.DropDownItems);
        viewMenu.DropDownItems.Add(new ToolStripSeparator());
        _sidebarItem = new ToolStripMenuItem("サイドバー(&B)", null, (_, _) => SetSidebarVisible(_split.Panel1Collapsed))
            { Checked = _settings.SidebarVisible ?? true, ShortcutKeys = Keys.Control | Keys.Shift | Keys.B };
        viewMenu.DropDownItems.Add(_sidebarItem);
        _inspectorItem = new ToolStripMenuItem("詳細パネル(&I)", null, (_, _) => ToggleDetails())
            { Checked = _settings.InspectorVisible ?? true, ShortcutKeys = Keys.Control | Keys.I };
        viewMenu.DropDownItems.Add(_inspectorItem);
        var themeMenu = new ToolStripMenuItem("テーマ(&T)");
        foreach (var (label, mode) in new[] { ("システムに合わせる(&S)", ThemeMode.System), ("ライト(&L)", ThemeMode.Light), ("ダーク(&D)", ThemeMode.Dark) })
        {
            var item = new ToolStripMenuItem(label, null, (_, _) => SetThemeMode(mode)) { Checked = Theme.Mode == mode };
            _themeItems.Add((item, mode));
            themeMenu.DropDownItems.Add(item);
        }
        viewMenu.DropDownItems.Add(themeMenu);
        viewMenu.DropDownItems.Add(new ToolStripSeparator());
        var otherFiles = new ToolStripMenuItem("画像以外のファイルも表示(&F)") { CheckOnClick = true, Checked = _settings.ShowOtherFiles == true };
        otherFiles.CheckedChanged += async (_, _) =>
        {
            ((ISettingsAccess)this).UpdateSettings(s => s with { ShowOtherFiles = otherFiles.Checked ? true : null });
            await ApplyListingSettingsAsync();
        };
        var hidden = new ToolStripMenuItem("隠しファイル・フォルダーも表示(&H)") { CheckOnClick = true, Checked = _settings.ShowHidden == true };
        hidden.CheckedChanged += async (_, _) =>
        {
            ((ISettingsAccess)this).UpdateSettings(s => s with { ShowHidden = hidden.Checked ? true : null });
            await ApplyListingSettingsAsync();
        };
        viewMenu.DropDownItems.Add(otherFiles);
        viewMenu.DropDownItems.Add(hidden);
        return viewMenu;
    }

    /// <summary>並び順の項目（☰ の表示メニューとツールバーの並び順ボタンの両方に作る）</summary>
    private void AddSortItems(ToolStripItemCollection items)
    {
        foreach (var (label, mode) in new[]
                 {
                     ("名前順(&N)", SortMode.Name), ("更新日時順(&D)", SortMode.Modified),
                     ("サイズ順(&S)", SortMode.Size), ("手動（ドラッグで並べ替え）(&M)", SortMode.Manual),
                 })
        {
            var item = new ToolStripMenuItem(label, null, async (_, _) => await ChangeSortAsync(mode));
            _sortItems.Add((item, mode));
            items.Add(item);
        }
        items.Add(new ToolStripSeparator());
        foreach (var (label, descending) in new[] { ("昇順(&A)", false), ("降順(&E)", true) })
        {
            var item = new ToolStripMenuItem(label, null, async (_, _) => await ChangeSortDirectionAsync(descending));
            _directionItems.Add((item, descending));
            items.Add(item);
        }
        items.Add(new ToolStripSeparator());
        items.Add(new ToolStripMenuItem("手動の並び順を削除(&R)", null, async (_, _) => await DeleteManualOrderAsync()));
    }

    private void UpdateSortChecks()
    {
        foreach (var (item, mode) in _sortItems) item.Checked = mode == _sortMode;
        // 手動の並びには向きが無い
        bool manual = _sortMode == SortMode.Manual;
        foreach (var (item, descending) in _directionItems)
        {
            item.Enabled = !manual;
            item.Checked = !manual && descending == _autoSort.Descending;
        }
        string name = _sortMode switch
        {
            SortMode.Modified => "更新日時順",
            SortMode.Size => "サイズ順",
            SortMode.Manual => "手動の並び",
            _ => "名前順",
        };
        // エクスプローラーと同じく ↑ が昇順、↓ が降順
        _sortButton.Text = manual ? name : $"{name} {(_autoSort.Descending ? "↓" : "↑")}";
        _toolbar.PerformLayout();
    }

    /// <summary>
    /// チェック（マーク）メニュー。¥ / Shift+¥ は修飾キー無しでメニューのショートカットにできないので
    /// グリッド側のキー処理で受け、メニューには表示だけする
    /// </summary>
    private ToolStripMenuItem BuildMarkMenu()
    {
        var markMenu = new ToolStripMenuItem("チェック(&K)");
        markMenu.DropDownItems.AddRange(new ToolStripItem[]
        {
            new ToolStripMenuItem("チェックを付ける / 外す（複数選択ならまとめて）(&T)", null, (_, _) => _grid.ToggleMarks())
                { ShortcutKeyDisplayString = "¥" },
            new ToolStripMenuItem("選択中の項目にチェック(&M)", null, (_, _) => _grid.SetMarkOnSelected(true))
                { ShortcutKeyDisplayString = "Shift+¥" },
            new ToolStripMenuItem("選択中の項目のチェックを外す(&U)", null, (_, _) => _grid.SetMarkOnSelected(false)),
            new ToolStripSeparator(),
            new ToolStripMenuItem("チェックした項目を選択(&S)", null, (_, _) => _grid.SelectMarked())
                { ShortcutKeys = Keys.Control | Keys.Oem5, ShortcutKeyDisplayString = "Ctrl+¥" },
            new ToolStripSeparator(),
            new ToolStripMenuItem("すべてにチェック(&A)", null, (_, _) => _grid.MarkAll()),
            new ToolStripMenuItem("チェックを反転(&I)", null, (_, _) => _grid.InvertMarks()),
            new ToolStripMenuItem("チェックをすべて外す(&C)", null, (_, _) => _grid.ClearMarks())
                { ShortcutKeys = Keys.Control | Keys.Shift | Keys.Oem5, ShortcutKeyDisplayString = "Ctrl+Shift+¥" },
        });
        return markMenu;
    }

    /// <summary>どの PC でも読める形式（Skia・自前と Windows 標準の WIC）と、この PC の WIC 拡張機能で読める形式を表示</summary>
    private void ShowSupportedFormats()
    {
        var builtInSet = ImageFormats.BuiltInExtensions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        string builtIn = string.Join(" ", ImageFormats.BuiltInExtensions);
        var extra = WicCodecs.Decoders
            .Select(d => (d.FriendlyName, Exts: d.Extensions.Where(e => !builtInSet.Contains(e)).ToList()))
            .Where(d => d.Exts.Count > 0)
            .Select(d => $"・{d.FriendlyName}\n    {string.Join(" ", d.Exts)}");
        string wic = string.Join("\n", extra);
        if (wic.Length == 0) wic = "（なし）";
        MessageBox.Show(this,
            $"どの PC でも読める形式:\n{builtIn}\n\n" +
            $"この PC の Windows 拡張機能で読める形式:\n{wic}\n\n" +
            "HEIC は「HEIF 画像拡張機能」と「HEVC ビデオ拡張機能」、AVIF は「AV1 Video Extension」、\n" +
            "RAW は「Raw Image Extension」を Microsoft Store から入れると読めるようになります。",
            "対応形式", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void ShowLicenses()
    {
        using var dlg = new LicenseDialog(GetType().Assembly.GetName().Version ?? new Version(0, 0, 0));
        dlg.ShowDialog(this);
    }

    private void BuildContextMenu()
    {
        // 項目を増やしすぎないように: ほかの所（フッター・☰・ショートカット）で足りるものは出さず、回転とチェックはサブメニューにまとめ、
        // フォルダーの操作は使えるときだけ出す
        var newFolder = NewFolderItem(new ToolStripMenuItem("新しいフォルダー...") { ShortcutKeyDisplayString = "Ctrl+N" });
        var renameFolder = RenameFolderItem("フォルダー名の変更...");
        var terminal = new ToolStripMenuItem("ここで PowerShell を開く", null, (_, _) => OpenTerminal(_folder)) { ShortcutKeyDisplayString = "Ctrl+T" };
        var openInTab = new ToolStripMenuItem("新しいタブで開く", null, async (_, _) =>
        {
            if (SelectedSingleFolder() is { } dir) await OpenInNewTabAsync(dir.FullName);
        }) { ShortcutKeyDisplayString = "Alt+ダブルクリック" };
        var folderSeparator = new ToolStripSeparator();
        _contextMenu.Items.AddRange(new ToolStripItem[] { openInTab, newFolder, renameFolder, terminal, folderSeparator });

        var checkMenu = new ToolStripMenuItem("チェック");
        checkMenu.DropDownItems.Add(new ToolStripMenuItem("チェックを付ける", null, (_, _) => _grid.SetMarkOnSelected(true))
            { ShortcutKeyDisplayString = "Shift+¥" });
        checkMenu.DropDownItems.Add(new ToolStripMenuItem("チェックを外す", null, (_, _) => _grid.SetMarkOnSelected(false)));
        checkMenu.DropDownItems.Add(new ToolStripMenuItem("チェックした項目を選択", null, (_, _) => _grid.SelectMarked())
            { ShortcutKeyDisplayString = "Ctrl+¥" });
        _contextMenu.Items.Add(checkMenu);

        _contextMenu.Items.Add(ExternalAppsMenu("外部アプリで開く"));

        string[] hidden = { "image.resizeQuick", "file.copyTo" };
        string[] rotateIds = { "image.rotateRight", "image.rotateLeft", "image.rotate180" };
        var rotateMenu = new ToolStripMenuItem("回転");
        foreach (var group in _registry.ByCategory())
        {
            _contextMenu.Items.Add(new ToolStripSeparator());
            foreach (var cmd in group)
            {
                if (hidden.Contains(cmd.Id)) continue;
                if (rotateIds.Contains(cmd.Id))
                {
                    if (rotateMenu.DropDownItems.Count == 0) _contextMenu.Items.Add(rotateMenu); // 最初の回転の位置に置く
                    rotateMenu.DropDownItems.Add(CreateCommandItem(cmd, withShortcut: false));
                    continue;
                }
                _contextMenu.Items.Add(CreateCommandItem(cmd, withShortcut: false));
            }
        }

        _contextMenu.Opening += (_, _) =>
        {
            UpdateCommandEnabled();
            // 新しいフォルダーは画像を選んでいないとき、フォルダー名の変更はフォルダーを 1 つだけ選んでいるときだけ出す
            newFolder.Visible = terminal.Visible = _grid.SelectedImages.Count == 0;
            openInTab.Visible = renameFolder.Visible = SelectedSingleFolder() != null;
            folderSeparator.Visible = newFolder.Visible || renameFolder.Visible;
            rotateMenu.Enabled = rotateMenu.DropDownItems.Cast<ToolStripItem>().Any(i => i.Enabled);
        };
    }

    /// <summary>ショートカットはメインメニュー側だけに割り当て、右クリックメニューは表示のみ（二重発火防止）</summary>
    private ToolStripMenuItem CreateCommandItem(IImageCommand cmd, bool withShortcut)
    {
        var item = new ToolStripMenuItem(cmd.Name, null, async (_, _) => await ExecuteAsync(cmd));
        var keys = Shortcuts.Parse(_registry.ShortcutOf(cmd));
        if (keys != Keys.None)
        {
            if (withShortcut) item.ShortcutKeys = keys;
            else item.ShortcutKeyDisplayString = new KeysConverter().ConvertToString(keys);
        }
        _commandItems.Add((item, cmd));
        return item;
    }

    // ---- コマンド実行 ----

    /// <summary>コマンドの対象（選択中の画像。画像以外のファイルも入る。フォルダのタイルは含まない）</summary>
    private IReadOnlyList<string> SelectedPaths() => _grid.SelectedImages.Select(f => f.FullName).ToList();

    /// <summary>コマンドを実行する対象（フッターで「チェック」を選んでいればチェックした画像、それ以外は選択中の画像）</summary>
    private IReadOnlyList<string> TargetPaths() =>
        _target == ActionTarget.Checked ? _grid.MarkedImages.Select(f => f.FullName).ToList() : SelectedPaths();

    private void UpdateCommandStates()
    {
        var paths = TargetPaths();
        UpdateCommandEnabled(paths);
        UpdateActionBar();

        // 場所はアドレスバーとタイトルに出ているので、ここは件数だけ（選択中の枚数は右側の情報に出る）
        if (!_noticeActive)
            _footer.Status = _folder == null ? "フォルダを開いてください（Ctrl+O / フォルダをドロップ）"
            : $"画像 {ViewItems.Count}"
              + (ViewToGrid != null ? $" · ファイル {_grid.Items.Count - ViewItems.Count}" : "")
              + (_grid.Folders.Count > 0 ? $" · フォルダ {_grid.Folders.Count}" : "");
        _footer.CheckCount = _grid.MarkedCount;
    }

    /// <summary>
    /// メニューの有効 / 無効（無効のままだとショートカットも効かない）。貼り付けはクリップボード次第なので、
    /// メニューを開いたとき・ほかのアプリから戻ったときにも更新する
    /// </summary>
    private void UpdateCommandEnabled(IReadOnlyList<string>? paths = null)
    {
        paths ??= TargetPaths();
        foreach (var (item, cmd) in _commandItems)
            item.Enabled = CanRun(cmd, paths);
        foreach (var (button, cmd) in _actionButtons)
            button.Enabled = CanRun(cmd, paths);
        foreach (var (item, cmd) in _externalItems)
            item.Enabled = cmd != null ? CanRun(cmd, paths) : SingleTargetImage() != null;
        if (_rotateButton != null) _rotateButton.Enabled = _rotateMenu.Items.Cast<ToolStripItem>().Any(i => i.Enabled);
        foreach (var item in _manyTabsItems) item.Enabled = _tabs.Items.Count > 1;
        bool oneFolder = SelectedSingleFolder() != null && !_inArchive;
        foreach (var item in _renameFolderItems) item.Enabled = oneFolder;
        foreach (var item in _newFolderItems) item.Enabled = _folder != null && !_inArchive;
        bool favorite = _folder != null && FavoriteFolders.Contains(Favorites, _folder);
        _addFavoriteItem.Enabled = _folder != null && !_inArchive && !favorite;
        _removeFavoriteItem.Enabled = favorite;
    }

    private const string ArchiveReadOnlyMessage = "ZIP の中は見るだけです（コピー・フォルダーへコピーはできます）";

    /// <summary>今このコマンドを使えるか。ZIP の中では、ZIP を書き換えないコマンド（コピーなど）だけ</summary>
    private bool CanRun(IImageCommand cmd, IReadOnlyList<string> paths) =>
        cmd.CanExecute(PathsFor(cmd, paths)) && (!_inArchive || cmd is IWorksInArchive);

    /// <summary>
    /// コマンドに渡すパス。フォルダも扱うコマンド（コピーなど）には、選択中のフォルダのタイルも画像の前に加える
    /// （チェックした画像が対象のときと、ZIP の中のフォルダ（本当のフォルダではない）は加えない）。
    /// 画像として読むコマンド（リサイズ・切り抜きなど）には、画像以外のファイルを除いて渡す
    /// </summary>
    private IReadOnlyList<string> PathsFor(IImageCommand cmd, IReadOnlyList<string> paths)
    {
        if (cmd is not IWorksOnAnyFile && ViewToGrid != null) paths = ImagesOnly(paths);
        if (cmd is not IWorksOnFolders || _target != ActionTarget.Selection || _inArchive) return paths;
        var folders = _grid.SelectedFolders;
        return folders.Count == 0 ? paths : folders.Select(d => d.FullName).Concat(paths).ToList();
    }

    // 選択が変わるたびにコマンドの数だけ呼ばれるので、同じ一覧に対する結果は使い回す
    private (IReadOnlyList<string> Source, IReadOnlyList<string> Images)? _imagesOnly;

    private IReadOnlyList<string> ImagesOnly(IReadOnlyList<string> paths)
    {
        if (_imagesOnly is { } cached && ReferenceEquals(cached.Source, paths)) return cached.Images;
        var images = paths.Where(ImageFormats.IsSupported).ToList();
        _imagesOnly = (paths, images);
        return images;
    }

    private async Task ExecuteAsync(IImageCommand cmd)
    {
        var paths = TargetPaths();
        if (CanRun(cmd, paths)) await RunCommandAsync(cmd, PathsFor(cmd, paths));
    }

    private async Task RunCommandAsync(IImageCommand cmd, IReadOnlyList<string> paths)
    {
        try
        {
            await cmd.ExecuteAsync(new CommandContext(paths, this));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, $"{cmd.Name} に失敗しました",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        UpdateCommandEnabled(); // コピー・切り取りで貼り付けができるようになる
    }

    /// <summary>
    /// フッターにお知らせを出す。少しの間は件数の表示で上書きしない（実行後の読み直しで、結果のお知らせがすぐ消えないように）
    /// </summary>
    public void Notify(string message)
    {
        _footer.Status = message;
        _noticeActive = true;
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    private bool _noticeActive;
    private readonly System.Windows.Forms.Timer _noticeTimer = new() { Interval = 6000 };

    public string? CurrentFolder => _folder;

    private async Task TransferDroppedAsync(FileDrop drop)
    {
        try
        {
            await FileTransfer.RunAsync(this, drop.Paths, drop.Folder, drop.Move, Handle);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, drop.Move ? "移動できませんでした" : "コピーできませんでした", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    public async Task FilesAddedAsync(string folder, IReadOnlyList<string> paths)
    {
        // 貼り付けている間に別のフォルダへ移っていたら何もしない
        if (!string.Equals(folder, _folder, StringComparison.OrdinalIgnoreCase)) return;
        await LoadFolderAsync(folder, NavKind.Reload);
        if (paths.Count > 0 && string.Equals(folder, _folder, StringComparison.OrdinalIgnoreCase)) _grid.SelectPaths(paths);
    }

    AppSettings ISettingsAccess.Settings => _settings;

    void ISettingsAccess.UpdateSettings(Func<AppSettings, AppSettings> change)
    {
        _settings = change(_settings);
        _quickLook.Adjust.Last = _settings.LastAdjust?.Normalize(); // まとめて補正で覚えた値も、1 枚表示の「前回の補正」に
        try
        {
            _settingsStore.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify($"設定を保存できませんでした（この起動中だけ有効）: {ex.Message}");
        }
    }

    public void FilesRenamed(IReadOnlyList<RenameOp> ops)
    {
        if (_folder == null || ops.Count == 0) return;
        _lastRename = (ops, _orderStore.Load(_folder), _sortMode);
        ApplyRenamed(ops, restore: null);
    }

    /// <summary>
    /// 名前の変更を画面・チェック・手動の並び順に反映する。
    /// 手動の並びで、変更後の名前順（今の向き）と並びが一致したら（並べ替え → 連番の振り直しが済んだ）保存した並び順は消して名前順に戻す。
    /// restore を渡したとき（元に戻す）は、変更前の並び順と種類をそのまま復元する
    /// </summary>
    private void ApplyRenamed(IReadOnlyList<RenameOp> ops, (IReadOnlyList<string>? SavedOrder, SortMode Mode)? restore)
    {
        if (_folder == null) return;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var op in ops) map[op.From] = op.To;
        var items = _grid.Items.Select(f => map.TryGetValue(f.FullName, out var to) ? ImageFile.From(new FileInfo(to)) : f).ToList();

        try
        {
            if (restore is { } r)
            {
                var (savedOrder, mode) = r;
                _sortMode = mode;
                if (savedOrder != null) _orderStore.Save(_folder, savedOrder);
                else _orderStore.Delete(_folder);
            }
            else if (_sortMode == SortMode.Manual)
            {
                var names = items.Select(f => f.Name).ToList();
                if (names.SequenceEqual(FileSorting.Sort(items, SortMode.Name, _autoSort.Descending).Select(f => f.Name)))
                {
                    _orderStore.Delete(_folder);
                    _sortMode = SortMode.Name;
                }
                else
                {
                    _orderStore.Save(_folder, names);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify($"並び順を保存できませんでした: {ex.Message}");
        }

        UpdateSortChecks();
        var saved = _sortMode == SortMode.Manual ? _orderStore.Load(_folder) : null;
        _grid.SetItems(FolderLoader.Arrange(items, _sortMode, saved, _autoSort.Descending), reload: true, renamed: map);
        _undoItem.Enabled = _lastRename != null;
        _undoItem.Text = _lastRename != null ? "元に戻す: 名前の変更(&U)" : "元に戻す(&U)";
    }

    private void ClearUndo()
    {
        _lastRename = null;
        _undoItem.Enabled = false;
        _undoItem.Text = "元に戻す(&U)";
    }

    public void FilesRemoved(IReadOnlyList<string> paths)
    {
        if (_folder == null || paths.Count == 0) return;
        var gone = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        // 消えた・移ったフォルダは、古いパスを覚えているもの（ツリー・戻る / 進む）から外す。
        // 今の一覧に無いものも（フォルダを切り取ってから、別のフォルダで貼り付けたとき）
        _tree.FoldersRemoved(gone);
        _tabs.Remove(gone);
        UpdateNavigationState();
        // フォルダのタイル（ZIP も）を一覧から外す
        int firstFolder = _grid.Folders.ToList().FindIndex(d => gone.Contains(d.FullName));
        var folders = firstFolder < 0 ? _grid.Folders : _grid.Folders.Where(d => !gone.Contains(d.FullName)).ToList();
        int first = _grid.Items.ToList().FindIndex(f => gone.Contains(f.FullName));
        if (first < 0)
        {
            if (firstFolder < 0) return; // 別のフォルダへ移っていた
            // フォルダだけが消えた: 消した位置にある次のフォルダ（無ければ最後のフォルダ）を選ぶ
            _grid.SetContents(folders, _grid.Items, reload: true);
            if (folders.Count > 0) _grid.SelectPath(folders[Math.Min(firstFolder, folders.Count - 1)].FullName);
            return;
        }
        var items = _grid.Items.Where(f => !gone.Contains(f.FullName)).ToList();
        // 消したファイルの名前の変更は元に戻せない
        if (_lastRename is { } last && last.Ops.Any(o => gone.Contains(o.To))) ClearUndo();
        if (_sortMode == SortMode.Manual) SaveManualOrder(items);

        bool peeking = _quickLook.Visible;
        _grid.SetContents(folders, items, reload: true); // 表示中の画像が消えるので Quick Look は一度閉じる
        if (items.Count == 0) return;
        // エクスプローラーと同じく、消した位置にある次の画像を選ぶ（Quick Look ならそのまま次を表示）
        int next = Math.Clamp(first, 0, items.Count - 1);
        if (peeking && ViewItems.Count > 0)
        {
            // 1 枚表示は次の画像へ（間に画像以外のファイルがあれば飛ばす）。一覧の選択も、表示する画像に合わせる
            int view = next;
            if (ViewToGrid is { } map)
            {
                int at = Array.BinarySearch(map, first); // 消した位置かその後ろにある最初の画像（無ければ最後の画像）
                view = Math.Min(at >= 0 ? at : ~at, map.Length - 1);
            }
            _grid.SelectImage(ToGridIndex(view));
            _quickLook.Open(ViewItems, view, byKey: false);
            return;
        }
        _grid.SelectImage(next);
    }

    private async Task UndoRenameAsync()
    {
        if (_lastRename is not { } last) return;
        var (ops, savedOrder, mode) = last;
        var reverse = ops.Reverse().Select(o => new RenameOp(o.To, o.From)).ToList();
        UseWaitCursor = true;
        try
        {
            var done = await Task.Run(() => RenameExecutor.Execute(reverse));
            _lastRename = null;
            ApplyRenamed(done, (savedOrder, mode));
            Notify($"{done.Count} 件の名前を元に戻しました");
        }
        catch (IOException ex)
        {
            MessageBox.Show(this, ex.Message, "元に戻せませんでした", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            UseWaitCursor = false;
        }
    }

    /// <summary>
    /// 開いているフォルダが外で変わった（エクスプローラーでの削除・ほかのアプリでの編集など）: 選択と位置を保ったまま読み直す。
    /// フォルダそのものが無くなっていたら、残っている親のフォルダへ移る
    /// </summary>
    private async Task OnFolderChangedAsync(string folder)
    {
        if (!string.Equals(folder, _folder, StringComparison.OrdinalIgnoreCase)) return;
        if (Directory.Exists(folder))
        {
            await LoadFolderAsync(folder, NavKind.Reload, quiet: true);
            return;
        }
        if (ExistingParent(folder) is not { } parent) return;
        await LoadFolderAsync(parent);
        NotifyMovedToParent(folder);
    }

    public async void RequestRefresh()
    {
        if (_folder != null) await LoadFolderAsync(_folder);
    }

    // ---- フォルダ読み込み ----

    private async Task ChooseFolderAsync()
    {
        using var dlg = new FolderBrowserDialog { InitialDirectory = _folder ?? "" };
        if (dlg.ShowDialog(this) == DialogResult.OK) await LoadFolderAsync(dlg.SelectedPath);
    }

    /// <param name="quiet">外での変化を受けた読み直し（「読み込み中…」を出さず、読めなければフッターに出すだけ）</param>
    /// <param name="tab">開くタブ（無ければ今のタブ）。ほかのタブ・新しいタブなら、読めてからそのタブに切り替える（読めなければ今のタブのまま）</param>
    private async Task LoadFolderAsync(string folder, NavKind kind = NavKind.New, bool quiet = false, FolderTab? tab = null)
    {
        tab ??= _tabs.Active;
        bool reload = tab == _tabs.Active && string.Equals(_folder, folder, StringComparison.OrdinalIgnoreCase);
        // 別のフォルダへ移ると 1 枚表示は閉じるので、保存していない補正があれば先に聞く（やめたらツリーの選択を今のフォルダに戻す）
        if (!reload && !await ConfirmUnsavedAdjustAsync())
        {
            if (_folder != null) await _tree.RevealAsync(_folder);
            return;
        }
        reload = tab == _tabs.Active && string.Equals(_folder, folder, StringComparison.OrdinalIgnoreCase); // 聞いている間に変わっていないか
        int version = ++_loadVersion;
        if (!reload) _noticeActive = false; // 別のフォルダへ移ったら、前のフォルダでのお知らせは消す
        // 別のフォルダへ移る間は見張りを止める（前のフォルダの変化で読み直して、移る途中の読み込みを打ち切らないように）
        if (!reload) _watcher.Watch(null);
        if (!_noticeActive && !quiet) _footer.Status = "読み込み中…";
        FolderContents? contents;
        try
        {
            contents = await _loader.LoadAsync(folder, reload, _sortMode, _autoSort);
        }
        catch (Exception ex)
        {
            // 切り替え先のタブのフォルダが、見ていない間に無くなっていた: 残っている上のフォルダを開く
            if (kind == NavKind.Tab)
            {
                string? parent = await Task.Run(() => FolderListing.CanOpen(folder) ? null : ExistingParent(folder));
                if (version != _loadVersion) return; // 確かめている間に別のフォルダが開かれた
                if (parent != null)
                {
                    await LoadFolderAsync(parent, tab: tab);
                    if (_tabs.Active == tab) NotifyMovedToParent(folder);
                    return;
                }
            }
            _watcher.Watch(_inArchive ? null : _folder); // 今のフォルダのまま
            if (quiet)
            {
                Notify($"フォルダを読み直せませんでした: {ex.Message}");
                return;
            }
            MessageBox.Show(this, ex.Message, "フォルダを開けません", MessageBoxButtons.OK, MessageBoxIcon.Error);
            UpdateCommandStates();
            return;
        }
        // 読んでいる間に別のフォルダが開かれた（古い結果は出さない。見張りも、後から開いたほうに任せる）
        if (contents == null) return;
        // 読んでいる間にそのタブが閉じられた: 今のタブのまま
        if (tab.Closed)
        {
            _watcher.Watch(_inArchive ? null : _folder);
            UpdateCommandStates();
            return;
        }
        var (folders, files, mode, inArchive) = contents;
        if (tab != _tabs.Active)
        {
            // 離れるタブの状態を覚えてから切り替える。1 枚表示・比較は閉じる（同じフォルダのタブでも）
            if (_folder != null) _history.Navigate(_folder); // 戻る / 進む の途中で切り替えたら、開いているフォルダに合わせ直す
            _tabs.Active.View = _grid.CaptureState();
            _quickLook.ItemsChanged(Array.Empty<ImageFile>());
            _compare.Close();
            _tabs.Activate(tab);
        }

        if (!reload) ClearUndo();
        _folder = tab.Folder = folder;
        // ZIP の中は見張らない（ZIP が外で書き換えられたら F5 で読み直す）。ZIP の外へ出たら開いていた ZIP を閉じる
        if (_inArchive && !inArchive) ZipStore.CloseAll();
        _inArchive = _grid.ArchiveMode = _quickLook.ArchiveMode = inArchive;
        _watcher.Watch(inArchive ? null : folder);
        _sortMode = mode;
        if (kind == NavKind.New) _history.Navigate(folder);
        // フォルダジャンプの記録は本当のフォルダだけ
        if (!reload && !inArchive)
        {
            _jumper.RecordVisit(folder);
        }
        UpdateSortChecks();
        UpdateTabBar(); // 一覧の高さが変わるので、スクロール位置を戻す前に
        _grid.SetContents(folders, files, reload, restore: kind == NavKind.Tab ? tab.View : null);
        if (!_address.Focused) _address.Text = folder;
        _addressBox.Path = folder;
        if (!reload) _ = _tree.RevealAsync(folder);
        Text = $"{FolderTitle(folder)} - {AppTitle}";
        UpdateNavigationState();
        UpdateCommandStates();
    }

    /// <summary>タイトル・タブに出す名前（ドライブならパスのまま）</summary>
    private static string FolderTitle(string folder) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } name ? name : folder;

    /// <summary>無くなったフォルダの、残っている一番近い上のフォルダ（無ければ null）</summary>
    private static string? ExistingParent(string folder)
    {
        string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder));
        while (parent != null && !Directory.Exists(parent)) parent = Path.GetDirectoryName(parent);
        return parent;
    }

    private void NotifyMovedToParent(string gone) => Notify($"{FolderTitle(gone)} が無くなったので、上のフォルダを開きました");

    // ---- タブ ----

    private void SetUpTabBar()
    {
        _tabBar.TabSelected += async (_, i) => await SwitchTabAsync(_tabs.Items[i]);
        _tabBar.TabCloseRequested += async (_, i) => await CloseTabAsync(_tabs.Items[i]);
        _tabBar.NewTabRequested += async (_, _) => await NewTabAsync();
    }

    private ToolStripMenuItem BuildTabMenu()
    {
        var menu = new ToolStripMenuItem("タブ(&T)");
        menu.DropDownItems.Add(new ToolStripMenuItem("新しいタブ(&N)", null, async (_, _) => await NewTabAsync())
            { ShortcutKeys = Keys.Control | Keys.Shift | Keys.T });
        _manyTabsItems.Add(new ToolStripMenuItem("タブを閉じる(&C)", null, async (_, _) => await CloseTabAsync(_tabs.Active))
            { ShortcutKeys = Keys.Control | Keys.W });
        _manyTabsItems.Add(new ToolStripMenuItem("次のタブ(&X)", null, async (_, _) => await StepTabAsync(+1))
            { ShortcutKeys = Keys.Control | Keys.Tab });
        _manyTabsItems.Add(new ToolStripMenuItem("前のタブ(&P)", null, async (_, _) => await StepTabAsync(-1))
            { ShortcutKeys = Keys.Control | Keys.Shift | Keys.Tab });
        menu.DropDownItems.AddRange(_manyTabsItems.ToArray<ToolStripItem>());
        return menu;
    }

    /// <summary>タブの並びを描き直す。1 つだけなら隠す</summary>
    private void UpdateTabBar()
    {
        _tabBar.SetTabs(_tabs.Items.Select(t => (FolderTitle(t.Folder ?? ""), t.Folder ?? "")).ToList(), _tabs.ActiveIndex);
        _tabBar.Visible = _tabs.Items.Count > 1;
        foreach (var item in _manyTabsItems) item.Enabled = _tabs.Items.Count > 1;
    }

    /// <summary>新しいタブでホームを開く（ホームが開けなければ今のフォルダ）</summary>
    private Task NewTabAsync() => OpenInNewTabAsync(FolderListing.CanOpen(HomeFolder) ? HomeFolder : _folder);

    private async Task OpenInNewTabAsync(string? folder)
    {
        if (folder == null) return;
        LeaveAddress();
        // まだ何も開いていなければ、空のタブを残さずそこで開く
        await LoadFolderAsync(folder, tab: _folder == null ? null : new FolderTab());
    }

    private async Task SwitchTabAsync(FolderTab tab)
    {
        if (tab.Folder == null || (tab == _tabs.Active && _switchingTo == null)) return;
        _switchingTo = tab;
        LeaveAddress();
        try
        {
            // 切り替えの途中で今のタブに戻したら、読み直して切り替えを打ち切る
            await LoadFolderAsync(tab.Folder, tab == _tabs.Active ? NavKind.Reload : NavKind.Tab, tab: tab);
        }
        finally
        {
            if (_switchingTo == tab) _switchingTo = null;
        }
    }

    private Task StepTabAsync(int delta) => SwitchTabAsync(_tabs.Next(_switchingTo ?? _tabs.Active, delta));

    /// <summary>タブを閉じる（最後の 1 つは閉じない）。今のタブなら、となりのタブに切り替わってから閉じる</summary>
    private async Task CloseTabAsync(FolderTab tab)
    {
        if (tab == _tabs.Active)
        {
            if (_tabs.After(tab) is not { } next) return;
            await SwitchTabAsync(next); // 補正の保存でやめた・開けなかったときは今のタブのまま
        }
        if (_tabs.Close(tab)) UpdateTabBar();
    }

    /// <summary>アドレスバーの入力をやめて一覧へ（読み込み後に、アドレスバーが移動先のパスに更新される）</summary>
    private void LeaveAddress()
    {
        _favoriteOpenVersion++; // 確かめている途中のお気に入りは開かない（後から選んだタブのほうを出す）
        _jumper.Hide();
        if (_address.Focused) _grid.Focus();
    }

    // ---- 並び順 ----

    private async Task ChangeSortAsync(SortMode mode)
    {
        _sortMode = mode;
        // 手動以外は、手動の並びを保存していないフォルダでも次から使うように覚える
        if (mode != SortMode.Manual) RememberAutoSort(_autoSort with { Mode = mode });
        UpdateSortChecks();
        if (_folder == null) return;
        string folder = _folder;
        var saved = mode == SortMode.Manual ? await Task.Run(() => _orderStore.Load(folder)) : null;
        _grid.SetItems(FolderLoader.Arrange(_grid.Items, mode, saved, _autoSort.Descending), reload: true);
    }

    /// <summary>昇順 / 降順を変える（手動の並びのときは使えない）</summary>
    private async Task ChangeSortDirectionAsync(bool descending)
    {
        if (_sortMode == SortMode.Manual) return;
        RememberAutoSort(_autoSort with { Descending = descending });
        await ChangeSortAsync(_sortMode);
    }

    private void RememberAutoSort(SortPreference sort)
    {
        if (sort == _autoSort) return;
        _autoSort = sort;
        ((ISettingsAccess)this).UpdateSettings(s => s with
        {
            SortMode = sort.Mode == SortMode.Name ? null : sort.Mode,
            SortDescending = sort.Descending ? true : null,
        });
    }

    /// <summary>ドラッグで並べ替えた: 手動に切り替えて今の並びを保存</summary>
    private void SaveManualOrder() => SaveManualOrder(_grid.Items);

    private void SaveManualOrder(IReadOnlyList<ImageFile> items)
    {
        if (_folder == null) return;
        _sortMode = SortMode.Manual;
        UpdateSortChecks();
        try
        {
            _orderStore.Save(_folder, items.Select(f => f.Name).ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify($"並び順を保存できませんでした: {ex.Message}");
        }
    }

    private async Task DeleteManualOrderAsync()
    {
        if (_folder == null) return;
        _orderStore.Delete(_folder);
        Notify("手動の並び順を削除しました");
        if (_sortMode == SortMode.Manual) await ChangeSortAsync(_autoSort.Mode);
    }

    private static string? DroppedFolder(DragEventArgs e) =>
        // 一覧から出たドラッグ（ZIP の中の画像だと中身を求めると書き出してしまう）は見ない。ZIP を落とせば開く
        !ThumbnailGrid.IsGridDrag(e.Data) && e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths && FolderListing.IsFolderOrArchive(paths[0])
            ? paths[0] : null;
}
