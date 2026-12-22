// サムネイルグリッド
// 見えているセル＋前後 1 画面分だけサムネイルを要求するので、メモリと処理量はファイル数ではなく画面の広さで決まる
// 並びは「サブフォルダのタイル（先頭）＋画像」。セル番号 i < FolderCount がフォルダ、それ以降が画像（画像番号 = i - FolderCount）。
// チェック・手動の並べ替え・コマンドの対象は画像だけ。
// 「画像以外のファイルも表示」の設定のときは、画像以外のファイルも画像と同じ並びに入る（ImageFile.IsImage が false。
// サムネイルの代わりにエクスプローラーと同じサムネイル / アイコンを出す。開くのは本体が関連付けられたアプリで行う）。
// チェック・並べ替え・選択は画像以外のファイルにも同じように効く（チェックで集めて移動・削除できるように）
using System.Drawing.Drawing2D;
using ImageViewer.App.Commands;
using ImageViewer.App.Theming;
using ImageViewer.Core.Archives;
using ImageViewer.Core.Imaging;
using ImageViewer.Core.Navigation;
using ImageViewer.Core.Ordering;
using ImageViewer.Core.Thumbnails;

namespace ImageViewer.App.Grid;

public sealed class ThumbnailGrid : Control
{
    private readonly VScrollBar _scroll = new() { Dock = DockStyle.Right, Enabled = false };
    private readonly SelectionModel _selection = new();
    private readonly MarkSet _marks = new();
    private readonly System.Windows.Forms.Timer _autoScroll = new() { Interval = 30 };
    private readonly ThumbnailService _thumbnails;

    private IReadOnlyList<DirectoryInfo> _folders = Array.Empty<DirectoryInfo>();
    private IReadOnlyList<ImageFile> _items = Array.Empty<ImageFile>();
    private ThumbnailKey[] _keys = Array.Empty<ThumbnailKey>();
    private Dictionary<string, int> _indexByPath = new(StringComparer.OrdinalIgnoreCase); // パス → セル番号
    private Bitmap? _folderIcon, _archiveIcon;
    private bool _folderIconLoaded, _archiveIconLoaded;

    private int F => _folders.Count;
    private int CellCount => _folders.Count + _items.Count;
    private bool IsFolder(int cell) => cell < _folders.Count;
    private string CellPath(int cell) => IsFolder(cell) ? _folders[cell].FullName : _items[cell - F].FullName;
    private string CellName(int cell) => IsFolder(cell) ? _folders[cell].Name : _items[cell - F].Name;

    // 見た目の寸法（px、DPI 反映済み）
    private int _thumb;
    private readonly int _pad, _gap;
    private int TextHeight => Font.Height + _pad;

    /// <summary>選択が変わった</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>チェックが変わった</summary>
    public event EventHandler? MarksChanged;

    /// <summary>ドラッグで並べ替えた（新しい並びは Items）</summary>
    public event EventHandler? OrderChanged;

    /// <summary>エクスプローラー等からフォルダが（フォルダのタイル以外の場所に）ドロップされた</summary>
    public event EventHandler<string>? FolderDropped;

    /// <summary>フォルダのタイルに画像・ファイルがドロップされた（移動 / コピーは本体が行う）</summary>
    public event EventHandler<FileDrop>? FilesDroppedOnFolder;

    /// <summary>エクスプローラー等へドラッグして、画像・フォルダが移動された（元の場所から無くなった）</summary>
    public event EventHandler<IReadOnlyList<string>>? FilesMovedOut;

    /// <summary>画像（画像以外のファイルも）をダブルクリックまたは Enter（1 枚表示を開く・ファイルを開く用）。引数は画像番号</summary>
    public event EventHandler<int>? ItemActivated;

    /// <summary>並び・中身が入れ替わった（フォルダ移動・再読み込み・並べ替え・リネーム）</summary>
    public event EventHandler? ContentsChanged;

    /// <summary>画像（画像以外のファイルも）の上で Space（Quick Look を開く）。引数は画像番号</summary>
    public event EventHandler<int>? PeekRequested;

    /// <summary>チェックを付け外しするキー（その場に留まる）/ 付け外しして次へ進むキー</summary>
    public Keys MarkKey { get; set; } = Keys.Oem5;
    public Keys MarkNextKey { get; set; } = Keys.Oem7;

    /// <summary>
    /// ZIP の中を表示している（見るだけ）。フォルダのタイルへのドロップを受けず、
    /// ほかのアプリへのドラッグは一時フォルダへ書き出したコピーを渡す
    /// </summary>
    public bool ArchiveMode { get; set; }

    /// <summary>フォルダのタイルをダブルクリックまたは Enter（そのフォルダへ移動）</summary>
    public event EventHandler<DirectoryInfo>? FolderActivated;

    /// <summary>フォルダのタイルを新しいタブで開く（Alt+ダブルクリック・中クリック）</summary>
    public event EventHandler<DirectoryInfo>? FolderOpenInNewTab;
    private int _middleDown = -1;

    /// <summary>サムネイルの表示サイズを変えられる範囲（論理 px。DPI は掛ける前）</summary>
    public const int MinThumbnailSize = 64, MaxThumbnailSize = 320, ThumbnailSizeStep = 16;

    /// <summary>
    /// 作るサムネイルの大きさの段階（論理 px）。表示サイズ以上で一番小さい段階で作り、縮小して描く。
    /// スライダーを動かしても段階をまたがない限り作り直さない
    /// </summary>
    private static readonly int[] GenerationSteps = { 96, 160, 256, 320 };

    /// <summary>表示サイズが変わった（Ctrl+ホイールで変えたときも。引数は論理 px）</summary>
    public event EventHandler<int>? ThumbnailSizeChanged;

    /// <param name="thumbnailSize">サムネイルの表示サイズ（論理 px）</param>
    public ThumbnailGrid(ThumbnailService thumbnails, int thumbnailSize = 160)
    {
        _thumbnails = thumbnails;
        _thumb = LogicalToDeviceUnits(Math.Clamp(thumbnailSize, MinThumbnailSize, MaxThumbnailSize));
        _thumbnails.SetSize(GenerationSizeFor(_thumb));
        _pad = LogicalToDeviceUnits(6);
        _gap = LogicalToDeviceUnits(8);

        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        AllowDrop = true;
        // 日本語入力がオンだと ¥ や ^ が文字入力に取られてキーとして届かないので、このコントロールでは使わない
        ImeMode = ImeMode.Disable;
        BackColor = Theme.Current.Background;
        ForeColor = Theme.Current.Text;

        Controls.Add(_scroll);
        _scroll.HandleCreated += (_, _) => Theme.ApplyNativeTheme(_scroll);
        _scroll.ValueChanged += (_, _) =>
        {
            LayoutNameEditor();
            Invalidate();
            RequestThumbnails();
        };
        _thumbnails.ThumbnailReady += OnThumbnailReady;
        _autoScroll.Tick += OnAutoScrollTick;
        _nameEditDelay.Tick += OnNameEditDelayTick;
        // 選んだ項目の名前を折り返すと下へはみ出すので、最後の行でも見えるようにスクロールの範囲を合わせる
        SelectionChanged += (_, _) => UpdateScrollBar();
    }

    // ---- 公開 API ----

    /// <summary>今の配色で描き直す</summary>
    public void ApplyTheme()
    {
        BackColor = Theme.Current.Background;
        ForeColor = Theme.Current.Text;
        Theme.ApplyNativeTheme(_scroll);
        Invalidate();
    }

    /// <summary>画像（フォルダのタイルは含まない。設定によっては画像以外のファイルも入る）</summary>
    public IReadOnlyList<ImageFile> Items => _items;
    public IReadOnlyList<DirectoryInfo> Folders => _folders;

    /// <summary>選択中の画像（画面の並び順）。コマンドの対象</summary>
    public IReadOnlyList<ImageFile> SelectedImages =>
        _selection.SelectedIndices.Where(i => !IsFolder(i)).Select(i => _items[i - F]).ToList();

    /// <summary>選択中のフォルダのタイル</summary>
    public IReadOnlyList<DirectoryInfo> SelectedFolders =>
        _selection.SelectedIndices.Where(IsFolder).Select(i => _folders[i]).ToList();

    /// <summary>選択中の画像の番号（Items での位置）</summary>
    private IEnumerable<int> SelectedImageIndices => _selection.SelectedIndices.Where(i => !IsFolder(i)).Select(i => i - F);

    public int SelectedCount => _selection.Count;

    /// <summary>画像だけを入れ替える（フォルダのタイルはそのまま）。並べ替え・リネーム後に使う</summary>
    public void SetItems(IReadOnlyList<ImageFile> items, bool reload = false, IReadOnlyDictionary<string, string>? renamed = null) =>
        SetContents(_folders, items, reload, renamed);

    /// <param name="reload">同じフォルダの読み直し（F5・並べ替え・リネーム後）なら true。チェック・選択・スクロール位置を引き継ぐ</param>
    /// <param name="restore">タブを切り替えて戻ってきたとき: 前に CaptureState で覚えたチェック・選択・スクロール位置に戻す（無くなったものは外す）</param>
    /// <param name="renamed">名前を変えたファイル（元のパス → 新しいパス）。チェックと選択を付け替える</param>
    public void SetContents(IReadOnlyList<DirectoryInfo> folders, IReadOnlyList<ImageFile> items, bool reload = false,
        IReadOnlyDictionary<string, string>? renamed = null, GridState? restore = null)
    {
        EndBand();
        CancelNameEdit(); // 読み直しで項目が入れ替わるので、入力中の名前は捨てる
        string Map(string path) => renamed != null && renamed.TryGetValue(path, out var to) ? to : path;
        var selectedPaths = reload ? _selection.SelectedIndices.Select(i => Map(CellPath(i))).ToList() : new List<string>();
        int focusCell = _selection.Focus;
        string? focusPath = reload && focusCell >= 0 && focusCell < CellCount ? Map(CellPath(focusCell)) : null;
        if (renamed != null) _marks.Remap(renamed);
        int scrollY = reload ? ScrollY : 0;
        if (restore != null)
        {
            selectedPaths = restore.Selected.ToList();
            focusPath = restore.Focus;
            scrollY = restore.ScrollY;
            _marks.Clear();
            _marks.Set(restore.Marked, true);
        }

        _folders = folders;
        _items = items;
        _keys = items.Select(ThumbnailKey.From).ToArray();
        _indexByPath = new Dictionary<string, int>(CellCount, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < CellCount; i++) _indexByPath[CellPath(i)] = i;

        _selection.Reset(CellCount);
        if (reload || restore != null)
        {
            _marks.Retain(items.Select(f => f.FullName));
            _selection.Select(selectedPaths.Where(_indexByPath.ContainsKey).Select(p => _indexByPath[p]));
            if (focusPath != null && _indexByPath.TryGetValue(focusPath, out int f)) _selection.SetFocus(f);
        }
        else
        {
            _marks.Clear();
        }

        UpdateScrollBar();
        SetScroll(scrollY);
        Invalidate();
        RequestThumbnails();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        MarksChanged?.Invoke(this, EventArgs.Empty);
        ContentsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>今のチェック・選択・スクロール位置（SetContents の restore に渡すと戻る）</summary>
    public GridState CaptureState() => new(
        _selection.SelectedIndices.Select(CellPath).ToList(),
        _selection.Focus >= 0 && _selection.Focus < CellCount ? CellPath(_selection.Focus) : null,
        MarkedImages.Select(f => f.FullName).ToList(),
        ScrollY);

    public void SelectAll()
    {
        _selection.SelectAll();
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- サムネイルの大きさ ----

    /// <summary>表示サイズ（論理 px）</summary>
    public int ThumbnailSize
    {
        get => DeviceToLogical(_thumb);
        set => SetThumbnailSize(value, raiseEvent: false);
    }

    private int DeviceToLogical(int px) => (int)Math.Round(px * 96.0 / DeviceDpi);

    private int GenerationSizeFor(int devicePx)
    {
        foreach (int step in GenerationSteps)
        {
            int d = LogicalToDeviceUnits(step);
            if (d >= devicePx) return d;
        }
        return devicePx;
    }

    private void SetThumbnailSize(int logical, bool raiseEvent)
    {
        logical = Math.Clamp(logical, MinThumbnailSize, MaxThumbnailSize);
        int device = LogicalToDeviceUnits(logical);
        if (device == _thumb) return;

        // 表示の先頭にあった項目が、大きさを変えた後も先頭に来るようにする
        var (first, _) = CurrentLayout.VisibleRange(ScrollY, ClientSize.Height);
        _thumb = device;
        _thumbnails.SetSize(GenerationSizeFor(device)); // 段階が同じなら何もしない（作ってあるものを縮小して描く）
        _folderIcon?.Dispose();
        _archiveIcon?.Dispose();
        _folderIcon = _archiveIcon = null;
        _folderIconLoaded = _archiveIconLoaded = false;

        UpdateScrollBar();
        if (CellCount > 0) SetScroll(CurrentLayout.CellBounds(Math.Min(first, CellCount - 1)).Top - _gap);
        Invalidate();
        RequestThumbnails();
        if (raiseEvent) ThumbnailSizeChanged?.Invoke(this, logical);
    }

    /// <summary>画像（Items での番号）だけを選択して見える位置へ</summary>
    public void SelectImage(int imageIndex)
    {
        if (imageIndex < 0 || imageIndex >= _items.Count) return;
        _selection.Click(F + imageIndex);
        EnsureVisible(F + imageIndex);
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// その画像のサムネイルが描かれている位置（クライアント座標）。1 枚表示を開く / 閉じる動きの起点と行き先に使う。
    /// サムネイルがまだ無い・画面に見えていないときは null
    /// </summary>
    public Rectangle? ImageThumbBounds(int imageIndex)
    {
        if (imageIndex < 0 || imageIndex >= _items.Count || imageIndex >= _keys.Length) return null;
        if (_thumbnails.TryGet(_keys[imageIndex], out var bmp) != ThumbnailState.Ready) return null;
        var cell = CurrentLayout.CellBounds(F + imageIndex);
        cell.Offset(0, -ScrollY);
        var image = Fit(bmp!.Size, ThumbArea(cell));
        return image.IntersectsWith(ClientRectangle) ? image : null;
    }

    public bool IsImageMarked(int imageIndex) => imageIndex >= 0 && imageIndex < _items.Count && _marks.IsMarked(_items[imageIndex].FullName);

    public void ToggleImageMark(int imageIndex)
    {
        if (imageIndex < 0 || imageIndex >= _items.Count) return;
        _marks.Toggle(_items[imageIndex].FullName);
        OnMarksChanged();
    }

    /// <summary>指定したパスの項目（フォルダのタイルも）だけを選択して見える位置へ</summary>
    public void SelectPath(string path)
    {
        if (!_indexByPath.TryGetValue(path, out int i)) return;
        _selection.Click(i);
        EnsureVisible(i);
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>指定したパスの項目（フォルダのタイルも）を選択して、先頭を見える位置へ。貼り付けたものの選択に使う</summary>
    public void SelectPaths(IEnumerable<string> paths)
    {
        _selection.Select(paths.Where(_indexByPath.ContainsKey).Select(p => _indexByPath[p]));
        if (_selection.Count > 0) EnsureVisible(_selection.Focus);
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- チェック ----

    public int MarkedCount => _marks.Count;

    /// <summary>チェックした画像（画面の並び順）</summary>
    public IReadOnlyList<ImageFile> MarkedImages => _items.Where(f => _marks.IsMarked(f.FullName)).ToList();

    /// <summary>選択を解除する（フォーカスの位置は残す）</summary>
    public void ClearSelection()
    {
        if (_selection.Count == 0) return;
        _selection.Clear();
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>セルにチェックがあるか（フォルダは常に false）</summary>
    private bool IsMarked(int cell) => !IsFolder(cell) && _marks.IsMarked(_items[cell - F].FullName);

    /// <summary>現在位置（フォーカス枠）の画像のチェックを付け外し。位置は動かさない（フォルダでは何もしない）</summary>
    public void ToggleFocusedMark()
    {
        int focus = _selection.Focus;
        if (focus < F || focus >= CellCount) return;
        _marks.Toggle(_items[focus - F].FullName);
        OnMarksChanged();
    }

    /// <summary>
    /// ¥ の動き: 画像を 2 枚以上選んでいれば選択中の画像をまとめて付け外し（1 枚でも無しがあれば全部に付け、
    /// 全部付いていれば全部外す）。1 枚以下なら今の位置の画像を付け外し
    /// </summary>
    public void ToggleMarks()
    {
        var selected = SelectedImages;
        if (selected.Count >= 2)
        {
            _marks.ToggleGroup(selected.Select(f => f.FullName).ToList());
            OnMarksChanged();
        }
        else
        {
            ToggleFocusedMark();
        }
    }

    /// <summary>選択中の画像にまとめてチェックを付ける / 外す</summary>
    public void SetMarkOnSelected(bool marked)
    {
        _marks.Set(SelectedImages.Select(f => f.FullName), marked);
        OnMarksChanged();
    }

    public void MarkAll()
    {
        _marks.Set(_items.Select(f => f.FullName), true);
        OnMarksChanged();
    }

    public void InvertMarks()
    {
        _marks.Invert(_items.Select(f => f.FullName));
        OnMarksChanged();
    }

    public void ClearMarks()
    {
        _marks.Clear();
        OnMarksChanged();
    }

    /// <summary>チェックした画像を選択に変える（コマンドは選択中の画像を対象にするので、チェック分を処理する前に使う）</summary>
    public void SelectMarked()
    {
        _selection.Select(Enumerable.Range(F, _items.Count).Where(IsMarked));
        EnsureVisible(_selection.Focus);
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnMarksChanged()
    {
        Invalidate();
        MarksChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- 配置・スクロール ----

    private GridLayout CurrentLayout => new(CellCount, ClientSize.Width - _scroll.Width,
        _thumb + _pad * 2, _thumb + _pad * 2 + TextHeight, _gap);

    private int ScrollY => _scroll.Value;

    /// <summary>一覧の全体の高さ。選んだ項目の名前を折り返して下へはみ出す分も含める</summary>
    private int ContentHeight
    {
        get
        {
            var layout = CurrentLayout;
            var (index, extra) = ExpandedName();
            if (index < 0) return layout.ContentHeight;
            return Math.Max(layout.ContentHeight, layout.CellBounds(index).Bottom + extra + _gap);
        }
    }

    private void UpdateScrollBar()
    {
        int content = ContentHeight, view = Math.Max(1, ClientSize.Height);
        _scroll.Enabled = content > view;
        _scroll.Minimum = 0;
        _scroll.Maximum = Math.Max(0, content - 1);
        _scroll.LargeChange = view;
        _scroll.SmallChange = Math.Max(1, CurrentLayout.RowHeight);
        SetScroll(ScrollY); // 範囲が縮んだときに収める
        LayoutNameEditor();  // 大きさ・列数が変わると名前の位置も変わる
    }

    private void SetScroll(int y)
    {
        int max = Math.Max(0, ContentHeight - ClientSize.Height);
        _scroll.Value = Math.Clamp(y, 0, max);
    }

    private void EnsureVisible(int index)
    {
        if (index < 0) return;
        UpdateScrollBar(); // 折り返した名前の分だけ範囲が変わっていることがある
        var r = CurrentLayout.CellBounds(index);
        if (ExpandedName() is var (expanded, extra) && expanded == index) r.Height += extra;
        if (r.Top - _gap < ScrollY) SetScroll(r.Top - _gap);
        else if (r.Bottom + _gap > ScrollY + ClientSize.Height) SetScroll(r.Bottom + _gap - ClientSize.Height);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateScrollBar();
        RequestThumbnails();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        UpdateScrollBar();
        Invalidate();
    }

    // ---- サムネイル要求 ----

    /// <summary>表示中 → 下方向 1 画面 → 上方向 1 画面 の順で要求（それ以外の待ちは捨てられる）</summary>
    private void RequestThumbnails()
    {
        if (_items.Count == 0)
        {
            _thumbnails.Schedule(Array.Empty<ThumbnailKey>());
            return;
        }
        var layout = CurrentLayout;
        var (first, count) = layout.VisibleRange(ScrollY, ClientSize.Height);
        int page = Math.Max(count, layout.Columns);
        var order = new List<ThumbnailKey>(count + page * 2);
        void Add(int cell)
        {
            if (!IsFolder(cell) && HasThumbnail(_items[cell - F])) order.Add(_keys[cell - F]);
        }
        for (int i = first; i < first + count; i++) Add(i);
        for (int i = first + count; i < Math.Min(CellCount, first + count + page); i++) Add(i);
        for (int i = first - 1; i >= Math.Max(0, first - page); i--) Add(i);
        _thumbnails.Schedule(order);
    }

    /// <summary>サムネイル（画像以外のファイルはアイコンも）を作れるか。ZIP の中の画像以外のファイルはシェルが扱えないので作らない</summary>
    private bool HasThumbnail(ImageFile file) => file.IsImage || !ArchiveMode;

    private void OnThumbnailReady(ThumbnailKey key)
    {
        if (!_indexByPath.TryGetValue(key.Path, out int i) || IsFolder(i) || i - F >= _keys.Length || _keys[i - F] != key) return;
        var r = CurrentLayout.CellBounds(i);
        r.Offset(0, -ScrollY);
        if (r.IntersectsWith(ClientRectangle)) Invalidate(r);
    }

    // ---- セル内の配置（描画と当たり判定で共通） ----

    private Rectangle ThumbArea(Rectangle cell) => new(cell.X + _pad, cell.Y + _pad, _thumb, _thumb);

    private Rectangle NameArea(Rectangle cell) =>
        new(cell.X + _pad / 2, cell.Y + _pad + _thumb + _pad / 2, cell.Width - _pad, TextHeight);

    /// <summary>枠内に中央寄せした画像の位置。枠より小さければ等倍（拡大しない）</summary>
    private static Rectangle Fit(Size image, Rectangle area)
    {
        double scale = Math.Min(1.0, Math.Min((double)area.Width / image.Width, (double)area.Height / image.Height));
        int w = Math.Max(1, (int)Math.Round(image.Width * scale)), h = Math.Max(1, (int)Math.Round(image.Height * scale));
        return new Rectangle(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }

    /// <summary>
    /// クリックで項目を掴める場所（サムネイルの正方形の枠と名前の行。画像の縦横比や名前の長さに関係なく同じ広さ）。
    /// セルの外周の余白は「空き」扱いにして、そこからドラッグすると範囲選択になる
    /// </summary>
    private int HitTest(Point client)
    {
        var p = new Point(client.X, client.Y + ScrollY);
        var layout = CurrentLayout;
        // 折り返した名前は下のセルの上に重ねて描くので、先に確かめる
        var (expanded, extra) = ExpandedName();
        if (expanded >= 0)
        {
            var name = NameArea(layout.CellBounds(expanded));
            name.Height += extra;
            if (name.Contains(p)) return expanded;
        }
        int i = layout.IndexAt(p.X, p.Y);
        if (i < 0) return -1;
        var cell = layout.CellBounds(i);
        return ThumbArea(cell).Contains(p) || NameArea(cell).Contains(p) ? i : -1;
    }

    /// <summary>名前の文字が描かれている範囲（中央寄せ。長ければ名前の枠いっぱい。折り返していれば折り返した全体）</summary>
    private Rectangle NameTextBounds(int index, Rectangle cell)
    {
        var name = NameArea(cell);
        var (expanded, extra) = ExpandedName();
        if (expanded == index) return new Rectangle(name.X, name.Y, name.Width, name.Height + extra);
        int textWidth = Math.Min(name.Width, TextRenderer.MeasureText(DisplayName(index, name.Width), Font, Size.Empty, MeasureNameFlags).Width);
        return new Rectangle(name.X + (name.Width - textWidth) / 2, name.Y, textWidth, name.Height);
    }

    // ---- 描画 ----

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        var layout = CurrentLayout;
        var (first, count) = layout.VisibleRange(ScrollY, ClientSize.Height);
        var (expanded, extra) = ExpandedName();
        for (int i = first; i < first + count; i++)
        {
            if (i == expanded) continue;
            var cell = layout.CellBounds(i);
            cell.Offset(0, -ScrollY);
            if (cell.IntersectsWith(e.ClipRectangle)) DrawCell(g, i, cell);
        }
        // 名前を折り返した項目は、下のセルに重なるので最後に描く（セルが画面の上に隠れていても、はみ出した名前は見えることがある）
        if (expanded >= 0)
        {
            var cell = layout.CellBounds(expanded);
            cell.Offset(0, -ScrollY);
            if ((cell with { Height = cell.Height + extra }).IntersectsWith(e.ClipRectangle)) DrawCell(g, expanded, cell, extra);
        }

        if (_bandVisible)
        {
            var band = BandRect;
            band.Offset(0, -ScrollY);
            using var fill = new SolidBrush(Color.FromArgb(40, Theme.Current.SelectionBorder));
            using var border = new Pen(Theme.Current.SelectionBorder);
            g.FillRectangle(fill, band);
            g.DrawRectangle(border, band.X, band.Y, Math.Max(0, band.Width - 1), Math.Max(0, band.Height - 1));
        }

        if (_dropIndex >= 0)
        {
            var marker = _dropMarker;
            marker.Offset(0, -ScrollY);
            using var brush = new SolidBrush(Theme.Current.SelectionBorder);
            g.FillRectangle(brush, marker);
        }
    }

    /// <param name="extra">名前を折り返して下へ伸ばす高さ（px）。0 なら 1 行</param>
    private void DrawCell(Graphics g, int index, Rectangle cell, int extra = 0)
    {
        var p = Theme.Current;
        bool selected = _selection.IsSelected(index) || index == _dropFolder; // ドロップ先のフォルダも選択と同じ色で示す
        var nameColor = selected ? p.SelectionText : p.Text;
        if (selected)
        {
            // 角の丸い地と、フォーカスがあるときは青い枠（ほかの部品を操作中は地の色だけ）
            float radius = LogicalToDeviceUnits(6);
            var r = new RectangleF(cell.X + 0.5f, cell.Y + 0.5f, cell.Width - 1, cell.Height + extra - 1);
            Chrome.Icons.FillRounded(g, r, radius, p.SelectionFill);
            if (Focused)
            {
                var oldMode = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = Chrome.Icons.RoundedRect(RectangleF.Inflate(r, -0.75f, -0.75f), radius);
                using var border = new Pen(p.SelectionBorder, 1.5f);
                g.DrawPath(border, path);
                g.SmoothingMode = oldMode;
            }
        }
        if (Focused && index == _selection.Focus)
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(cell with { Height = cell.Height + extra }, -3, -3), p.Text, selected ? p.SelectionFill : p.Background);

        var area = ThumbArea(cell);
        if (IsFolder(index))
        {
            if (IsArchiveTile(index)) DrawArchiveIcon(g, FolderIconBounds(area), CellPath(index));
            else DrawFolderIcon(g, FolderIconBounds(area));
            DrawName(g, index, cell, nameColor, extra);
            return;
        }

        var file = _items[index - F];
        Bitmap? bmp = null;
        switch (HasThumbnail(file) ? _thumbnails.TryGet(_keys[index - F], out bmp) : ThumbnailState.Failed)
        {
            case ThumbnailState.Ready:
                var dest = Fit(bmp!.Size, area);
                g.InterpolationMode = dest.Width < bmp.Width ? InterpolationMode.HighQualityBilinear : InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(bmp, dest);
                break;
            case ThumbnailState.Failed:
                using (var placeholder = new SolidBrush(p.Placeholder)) g.FillRectangle(placeholder, area);
                // 画像以外のファイルでアイコンが取れなかったものは、拡張子だけを出す
                TextRenderer.DrawText(g, file.Extension.TrimStart('.').ToUpperInvariant() + (file.IsImage ? "\n読めません" : ""),
                    Font, area, p.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                break;
            default:
                using (var placeholder = new SolidBrush(p.Placeholder)) g.FillRectangle(placeholder, Rectangle.Inflate(area, -_thumb / 8, -_thumb / 8));
                break;
        }

        if (IsMarked(index)) DrawCheckBadge(g, area);

        DrawName(g, index, cell, nameColor, extra);
    }

    private const TextFormatFlags NameFlags = TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

    // 名前の幅を測るときは EndEllipsis を外す（Size.Empty と一緒に渡すと、どの名前も「…」だけの幅に測られて、
    // NameFitter がどの名前も収まると判断し、描くときに末尾が「…」で切られて拡張子が見えなくなる）
    private const TextFormatFlags MeasureNameFlags = NameFlags & ~TextFormatFlags.EndEllipsis;

    private void DrawName(Graphics g, int index, Rectangle cell, Color color, int extra)
    {
        var area = NameArea(cell);
        if (extra > 0)
        {
            area.Height += extra;
            TextRenderer.DrawText(g, WrappedName(index).Text, Font, area, color, WrappedNameFlags);
            return;
        }
        TextRenderer.DrawText(g, DisplayName(index, area.Width), Font, area, color, NameFlags);
    }

    // ---- 選んだ項目の名前の折り返し（エクスプローラーと同じく、1 行に入りきらない名前を下のセルに重ねて全部出す） ----

    // TextBoxControl: 空白の無い長い名前も、枠の幅で文字の途中から折り返す
    private const TextFormatFlags WrappedNameFlags =
        TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix;

    private const int MaxWrappedNameLines = 5;

    // 描画・クリックの判定のたびに測り直さないよう、最後に測った 1 件を覚えておく
    private (string Name, int Width, Font Font, string Text, int Height)? _wrappedName;

    /// <summary>
    /// 名前を折り返して出す項目と、1 行の高さより下へ伸ばす高さ（px）。無ければ (-1, 0)。
    /// 選択中でフォーカスのある項目（1 つだけ選んでいればその項目）の名前が 1 行に入りきらないときだけ。名前の入力中は出さない
    /// </summary>
    private (int Index, int Extra) ExpandedName()
    {
        int i = _selection.Focus;
        if (i < 0 || i >= CellCount || !_selection.IsSelected(i) || _nameEditor != null) return (-1, 0);
        int extra = WrappedName(i).Height - Font.Height;
        return extra > 0 ? (i, extra) : (-1, 0);
    }

    /// <summary>折り返して出す名前とその高さ。MaxWrappedNameLines 行を超える名前は、拡張子を残して途中を「…」にする</summary>
    private (string Text, int Height) WrappedName(int index)
    {
        string name = CellName(index);
        int width = NameArea(CurrentLayout.CellBounds(index)).Width;
        if (_wrappedName is { } c && c.Name == name && c.Width == width && c.Font == Font) return (c.Text, c.Height);

        int max = Font.Height * MaxWrappedNameLines;
        int Measure(string s) => TextRenderer.MeasureText(s, Font, new Size(width, int.MaxValue), WrappedNameFlags).Height;
        // NameFitter は「幅に収まるか」で詰めるので、「max の高さに収まれば 0、収まらなければ 1」を幅 0 と比べさせる
        string text = NameFitter.Fit(name, 0, s => Measure(s) <= max ? 0 : 1, keepExtension: !IsFolder(index) || IsArchiveTile(index));
        int height = Math.Min(Measure(text), max);
        _wrappedName = (name, width, Font, text, height);
        return (text, height);
    }

    /// <summary>セルに出す名前。長ければ拡張子を残して途中を「…」にする（普通のフォルダは末尾を「…」）</summary>
    private string DisplayName(int index, int width) =>
        NameFitter.Fit(CellName(index), width, s => TextRenderer.MeasureText(s, Font, Size.Empty, MeasureNameFlags).Width,
            keepExtension: !IsFolder(index) || IsArchiveTile(index));

    /// <summary>フォルダのアイコンの位置（サムネイル枠の中央、枠の 6 割の大きさ）</summary>
    private Rectangle FolderIconBounds(Rectangle area)
    {
        int size = _thumb * 6 / 10;
        return new Rectangle(area.X + (area.Width - size) / 2, area.Y + (area.Height - size) / 2, size, size);
    }

    /// <summary>
    /// フォルダのアイコン。フォルダごとには取らず、普通のフォルダのアイコンを 1 回だけ取って使い回す（軽さ優先）。
    /// 取れなければ簡単なフォルダの形を描く
    /// </summary>
    private void DrawFolderIcon(Graphics g, Rectangle r)
    {
        if (!_folderIconLoaded)
        {
            _folderIconLoaded = true;
            _folderIcon = ShellThumbnail.TryGetIcon(AppContext.BaseDirectory, r.Width);
        }
        if (_folderIcon != null)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(_folderIcon, Fit(_folderIcon.Size, r));
            return;
        }
        using var body = new SolidBrush(Color.FromArgb(240, 196, 80));
        using var tab = new SolidBrush(Color.FromArgb(224, 170, 50));
        g.FillRectangle(tab, r.X, r.Y + r.Height / 6, r.Width * 2 / 5, r.Height / 6);
        g.FillRectangle(body, r.X, r.Y + r.Height / 4, r.Width, r.Height * 5 / 8);
    }

    /// <summary>ZIP のタイル（ZIP の中のフォルダは普通のフォルダのタイル）</summary>
    private bool IsArchiveTile(int cell) => IsFolder(cell) && !ArchiveMode && FolderListing.IsArchiveTile(_folders[cell]);

    /// <summary>
    /// ZIP のアイコン。フォルダと同じく、最初の ZIP のアイコンを 1 回だけ取って使い回す。
    /// 取れなければフォルダの形にファスナーの線を重ねる
    /// </summary>
    private void DrawArchiveIcon(Graphics g, Rectangle r, string path)
    {
        if (!_archiveIconLoaded)
        {
            _archiveIconLoaded = true;
            _archiveIcon = ShellThumbnail.TryGetIcon(path, r.Width);
        }
        if (_archiveIcon != null)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(_archiveIcon, Fit(_archiveIcon.Size, r));
            return;
        }
        DrawFolderIcon(g, r);
        using var zipper = new Pen(Color.FromArgb(120, 90, 30), Math.Max(1f, r.Width / 24f)) { DashStyle = DashStyle.Dash };
        g.DrawLine(zipper, r.X + r.Width / 2, r.Y + r.Height / 4, r.X + r.Width / 2, r.Y + r.Height * 7 / 8);
    }

    /// <summary>サムネイル枠の左上に丸いチェックの印（画像の上に重ねても見えるよう白い縁取り付き）</summary>
    private void DrawCheckBadge(Graphics g, Rectangle area)
    {
        int d = LogicalToDeviceUnits(22);
        var r = new Rectangle(area.X, area.Y, d, d);
        var oldMode = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var fill = new SolidBrush(Theme.Current.Check))
            g.FillEllipse(fill, r);
        using (var ring = new Pen(Color.White, Math.Max(1.5f, d / 12f)))
            g.DrawEllipse(ring, r);
        using (var tick = new Pen(Color.White, Math.Max(2f, d / 9f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            g.DrawLines(tick, new[]
            {
                new PointF(r.X + d * 0.27f, r.Y + d * 0.52f),
                new PointF(r.X + d * 0.44f, r.Y + d * 0.68f),
                new PointF(r.X + d * 0.74f, r.Y + d * 0.34f),
            });
        g.SmoothingMode = oldMode;
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    // ---- マウス ----

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _nameEditDelay.Stop();
        _nameEditWaiting = null;
        bool wasFocused = Focused;
        Focus();
        int index = HitTest(e.Location);
        bool ctrl = (ModifierKeys & Keys.Control) != 0, shift = (ModifierKeys & Keys.Shift) != 0;
        _middleDown = e.Button == MouseButtons.Middle ? index : -1;

        if (e.Button == MouseButtons.Left)
        {
            if (index < 0)
            {
                // 空きからのドラッグは範囲選択。動かさずに離せば、修飾キーなしなら選択解除だけになる
                BeginBand(e.Location, ctrl ? BandMode.Toggle : shift ? BandMode.Add : BandMode.Replace);
            }
            else
            {
                if (shift) _selection.ShiftClick(index, keepOthers: ctrl);
                else if (ctrl) _selection.CtrlClick(index);
                else if (_selection.IsSelected(index))
                {
                    _pendingClick = index; // 複数選択のままドラッグできるよう、単独選択は離したときに
                    // 1 つだけ選んでいる項目の名前をもう一度クリック: 少し待ってダブルクリックでなければ名前の入力を始める（エクスプローラーと同じ）
                    if (wasFocused && e.Clicks == 1 && _selection.Count == 1 && !ArchiveMode && IsOnName(index, e.Location))
                        _nameEditCandidate = index;
                }
                else _selection.Click(index);
                // Ctrl で選択を外した画像はドラッグの対象にしない
                if (_selection.IsSelected(index))
                {
                    _dragCandidate = true;
                    _dragOrigin = e.Location;
                }
            }
        }
        else if (e.Button == MouseButtons.Right && index >= 0 && !_selection.IsSelected(index))
        {
            // 未選択の画像を右クリックしたら、それを選択してからメニューを出す（エクスプローラーと同じ）
            _selection.Click(index);
        }
        else
        {
            return;
        }
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragCandidate && (e.Button & MouseButtons.Left) != 0)
        {
            var drag = SystemInformation.DragSize;
            if (Math.Abs(e.X - _dragOrigin.X) >= drag.Width || Math.Abs(e.Y - _dragOrigin.Y) >= drag.Height)
                StartDrag();
            return;
        }
        if (!_selection.IsBanding) return;
        _bandMouse = e.Location;
        UpdateBand();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Middle)
        {
            int index = HitTest(e.Location);
            if (index >= 0 && index == _middleDown && IsFolder(index)) FolderOpenInNewTab?.Invoke(this, _folders[index]);
            _middleDown = -1;
        }
        if (e.Button != MouseButtons.Left) return;
        EndBand();
        _dragCandidate = false;
        if (_nameEditCandidate >= 0)
        {
            _nameEditWaiting = CellPath(_nameEditCandidate);
            _nameEditCandidate = -1;
            _nameEditDelay.Interval = SystemInformation.DoubleClickTime;
            _nameEditDelay.Start();
        }
        if (_pendingClick >= 0)
        {
            // ドラッグせずに離した: 通常のクリックとして、その画像だけを選択
            _selection.Click(_pendingClick);
            _pendingClick = -1;
            Invalidate();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) EndBand(); // Alt+Tab 等でキャプチャを失ったら範囲選択を終える
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        _nameEditDelay.Stop();
        _nameEditWaiting = null;
        int index = HitTest(e.Location);
        if (e.Button != MouseButtons.Left || index < 0) return;
        if (IsFolder(index) && ModifierKeys == Keys.Alt) FolderOpenInNewTab?.Invoke(this, _folders[index]);
        else Activate(index);
    }

    private void Activate(int cell)
    {
        if (IsFolder(cell)) FolderActivated?.Invoke(this, _folders[cell]);
        else ItemActivated?.Invoke(this, cell - F);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if ((ModifierKeys & Keys.Control) != 0)
        {
            // Ctrl+ホイールでサムネイルの大きさ（エクスプローラーと同じ）
            SetThumbnailSize(ThumbnailSize + Math.Sign(e.Delta) * ThumbnailSizeStep, raiseEvent: true);
            return;
        }
        SetScroll(ScrollY - e.Delta * CurrentLayout.RowHeight / 120);
        if (_selection.IsBanding) UpdateBand();
    }

    // ---- ドラッグ＆ドロップ（並べ替え・フォルダへの移動 / コピー・ほかのアプリへファイルを渡す） ----
    // 画像どうしの間に落とせば並べ替え、フォルダのタイルに落とせばそのフォルダへ移動 / コピー、
    // エクスプローラー等に落とせばそちらで移動 / コピー（どちらもエクスプローラーと同じく、同じドライブなら移動・Ctrl でコピー）

    private const string ReorderFormat = "ImaGeViewer.Reorder";

    /// <summary>一覧から出たドラッグか（ZIP の中の画像は、中身を求めると一時フォルダへ書き出すので、先にこれで見分ける）</summary>
    public static bool IsGridDrag(IDataObject? data) => data?.GetDataPresent(ReorderFormat) == true;
    private readonly string _dragToken = Guid.NewGuid().ToString("N"); // 自分から出たドラッグかの判定用
    private bool _dragCandidate;
    private Point _dragOrigin;
    private int _pendingClick = -1;
    private int _dropIndex = -1;
    private Rectangle _dropMarker;
    private bool _dragOverSelf;
    private int _dropFolder = -1;   // ドロップ先として強調しているフォルダのタイル
    private bool _droppedInside;    // 自分から出たドラッグをこのグリッドに落とした
    private bool _dragHasImages;    // 自分から出たドラッグに画像が入っている（フォルダだけなら並べ替えの位置は出さない）

    private void StartDrag()
    {
        _dragCandidate = false;
        _pendingClick = -1;
        _nameEditCandidate = -1;
        // フォルダのタイル（ZIP も）もフォルダごと渡す。ZIP の中のフォルダは本当のフォルダではないので渡さない
        bool archive = ArchiveMode;
        var images = SelectedImages.Select(f => f.FullName);
        var paths = (archive ? images : SelectedFolders.Select(d => d.FullName).Concat(images)).ToArray();
        if (paths.Length == 0) return;
        _dragHasImages = SelectedImageIndices.Any();

        // ZIP の中の画像は、一時フォルダへ書き出したものをコピーで渡す（移動はできない）
        var data = archive ? ArchiveDragData.Create(paths) : new DataObject();
        if (!archive) data.SetData(DataFormats.FileDrop, paths);
        data.SetData(ReorderFormat, _dragToken);
        _droppedInside = false;
        try
        {
            DoDragDrop(data, archive ? DragDropEffects.Copy : DragDropEffects.Copy | DragDropEffects.Move);
        }
        finally
        {
            _dragOverSelf = false;
            SetDropIndex(-1, Rectangle.Empty);
            SetDropFolder(-1);
        }
        // エクスプローラー等が移動した分は一覧から外す。移動したかは戻り値では分からない（移動を自分で行った相手は
        // 「何もしていない」を返す）ので、ファイルが残っているかで確かめる。
        // このグリッドのフォルダ・ツリーへ落とした分は、ドロップを終えてから本体が移動して反映する
        if (!_droppedInside && !archive)
        {
            var gone = paths.Where(p => !File.Exists(p) && !Directory.Exists(p)).ToList();
            if (gone.Count > 0) FilesMovedOut?.Invoke(this, gone);
        }
    }

    /// <summary>
    /// ドラッグ中のマウスの下にあるフォルダのタイル（無ければ -1）。タイルのどこでも受け付ける。
    /// ZIP のタイルと ZIP の中のフォルダには落とせない（ZIP は書き換えない）
    /// </summary>
    private int FolderCellAt(Point client)
    {
        int i = CurrentLayout.IndexAt(client.X, client.Y + ScrollY);
        return i >= 0 && IsFolder(i) && !ArchiveMode && !IsArchiveTile(i) ? i : -1;
    }

    private void SetDropFolder(int cell)
    {
        if (cell == _dropFolder) return;
        _dropFolder = cell;
        Invalidate();
    }

    private bool IsOwnDrag(DragEventArgs e) =>
        e.Data?.GetDataPresent(ReorderFormat) == true && e.Data.GetData(ReorderFormat) as string == _dragToken;

    private static string? DroppedFolder(DragEventArgs e) =>
        e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } p && FolderListing.IsFolderOrArchive(p[0]) ? p[0] : null;

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        OnDragOver(e);
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        var client = PointToClient(new Point(e.X, e.Y));
        bool own = IsOwnDrag(e);

        // 上下の端に近づいたら自動スクロール（DragOver はマウスを止めていても繰り返し来る）
        int edge = Math.Max(_thumb / 3, LogicalToDeviceUnits(24));
        if (client.Y < edge) SetScroll(ScrollY - Math.Max(4, (edge - client.Y) / 2));
        else if (client.Y > ClientSize.Height - edge) SetScroll(ScrollY + Math.Max(4, (client.Y - ClientSize.Height + edge) / 2));

        // フォルダのタイルの上: そのフォルダへ移動 / コピー
        int folderCell = FolderCellAt(client);
        if (folderCell >= 0)
        {
            e.Effect = FileTransfer.ChooseEffect(e, FileTransfer.DraggedPaths(e), _folders[folderCell].FullName);
            SetDropFolder(e.Effect != DragDropEffects.None ? folderCell : -1);
            SetDropIndex(-1, Rectangle.Empty);
            _dragOverSelf = false; // 移動 / コピーのカーソルを出す
            return;
        }
        SetDropFolder(-1);

        if (!own)
        {
            e.Effect = DroppedFolder(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
            return;
        }
        _dragOverSelf = true;
        e.Effect = DragDropEffects.Copy;

        var (index, marker) = CurrentLayout.InsertionAt(client.X, client.Y + ScrollY, Math.Max(2, LogicalToDeviceUnits(3)));
        // フォルダのタイルの間には入れられない（並べ替えは画像どうしだけ）
        if (!_dragHasImages || index < F || (index == F && F > 0 && IsBeforeFirstImageRowStart(marker))) SetDropIndex(-1, Rectangle.Empty);
        else SetDropIndex(index, marker);
    }

    protected override void OnDragLeave(EventArgs e)
    {
        base.OnDragLeave(e);
        _dragOverSelf = false;
        SetDropIndex(-1, Rectangle.Empty);
        SetDropFolder(-1);
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        bool own = IsOwnDrag(e);
        if (own) _droppedInside = true;
        int folderCell = _dropFolder;
        SetDropFolder(-1);
        if (folderCell >= 0 && folderCell < _folders.Count)
        {
            SetDropIndex(-1, Rectangle.Empty);
            var paths = FileTransfer.DraggedPaths(e);
            string target = _folders[folderCell].FullName;
            var effect = FileTransfer.ChooseEffect(e, paths, target);
            if (effect != DragDropEffects.None)
            {
                // ドラッグ元（エクスプローラー等）を待たせないよう、実際の移動 / コピーはドロップを終えてから
                var drop = new FileDrop(paths.ToList(), target, effect == DragDropEffects.Move);
                BeginInvoke(() => FilesDroppedOnFolder?.Invoke(this, drop));
            }
            // 移動はこちらで行うので、ドラッグ元には「移動した」を返さない（返すとドラッグ元が元のファイルを消すことがある）
            e.Effect = effect == DragDropEffects.Move ? DragDropEffects.None : effect;
            return;
        }
        if (!own)
        {
            if (DroppedFolder(e) is string folder) FolderDropped?.Invoke(this, folder);
            return;
        }
        int insertAt = _dropIndex;
        SetDropIndex(-1, Rectangle.Empty);
        if (insertAt < 0) return;

        var order = ManualOrder.Move(_items.Count, SelectedImageIndices, insertAt - F);
        if (order.Select((from, to) => from == to).All(same => same)) return; // 動いていない
        SetItems(order.Select(i => _items[i]).ToList(), reload: true);
        OrderChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>グリッド内へのドラッグ中はコピーの「+」ではなく通常の矢印にする（並べ替えなので）</summary>
    protected override void OnGiveFeedback(GiveFeedbackEventArgs e)
    {
        base.OnGiveFeedback(e);
        if (!_dragOverSelf) return;
        e.UseDefaultCursors = false;
        Cursor.Current = Cursors.Default;
    }

    /// <summary>
    /// 挿入位置が最初の画像の直前でも、縦線が最後のフォルダの右側（同じ行の途中）に出るなら
    /// それは「フォルダの後ろ」なので受け付けない（最初の画像の左に出るときだけ受け付ける）
    /// </summary>
    private bool IsBeforeFirstImageRowStart(Rectangle marker)
    {
        var firstImage = CurrentLayout.CellBounds(F);
        return marker.Top != firstImage.Top || marker.Right > firstImage.Left + _gap;
    }

    private void SetDropIndex(int index, Rectangle marker)
    {
        if (index == _dropIndex && marker == _dropMarker) return;
        _dropIndex = index;
        _dropMarker = marker;
        Invalidate();
    }

    // ---- ドラッグ範囲選択 ----
    // 枠の始点はコンテンツ座標で持つので、ドラッグ中にスクロールしても始点は画像に張り付いたまま

    private Point _bandStart;     // コンテンツ座標
    private Point _bandMouse;     // クライアント座標（最新のマウス位置）
    private bool _bandVisible;    // ドラッグ量がしきい値を超えて枠を出したか

    private Rectangle BandRect
    {
        get
        {
            var end = BandEnd;
            int x = Math.Min(_bandStart.X, end.X), y = Math.Min(_bandStart.Y, end.Y);
            // 幅 0 の縦線でも当たるよう最低 1px
            return new Rectangle(x, y, Math.Abs(end.X - _bandStart.X) + 1, Math.Abs(end.Y - _bandStart.Y) + 1);
        }
    }

    /// <summary>枠の終点（コンテンツ座標）。画面外にはみ出た分はコンテンツの範囲に収める</summary>
    private Point BandEnd => new(
        Math.Clamp(_bandMouse.X, 0, ClientSize.Width - _scroll.Width - 1),
        Math.Clamp(_bandMouse.Y + ScrollY, 0, Math.Max(0, CurrentLayout.ContentHeight - 1)));

    private void BeginBand(Point client, BandMode mode)
    {
        _selection.BeginBand(mode);
        _bandMouse = client;
        _bandStart = new Point(client.X, client.Y + ScrollY);
        _bandVisible = false;
        Capture = true;
        _autoScroll.Start();
    }

    private void UpdateBand()
    {
        if (!_bandVisible)
        {
            var drag = SystemInformation.DragSize;
            var end = BandEnd;
            if (Math.Abs(end.X - _bandStart.X) < drag.Width && Math.Abs(end.Y - _bandStart.Y) < drag.Height) return;
            _bandVisible = true;
        }
        _selection.UpdateBand(CurrentLayout.IndicesIntersecting(BandRect));
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void EndBand()
    {
        if (!_selection.IsBanding) return;
        _autoScroll.Stop();
        _selection.EndBand();
        _bandVisible = false;
        Capture = false;
        Invalidate();
    }

    /// <summary>ドラッグ中にマウスが上下の端を越えたら、越えた量に応じた速さでスクロール</summary>
    private void OnAutoScrollTick(object? sender, EventArgs e)
    {
        if (!_selection.IsBanding) return;
        int over = _bandMouse.Y < 0 ? _bandMouse.Y : _bandMouse.Y > ClientSize.Height ? _bandMouse.Y - ClientSize.Height : 0;
        if (over == 0) return;
        int step = Math.Sign(over) * Math.Clamp(Math.Abs(over), 4, CurrentLayout.RowHeight);
        int before = ScrollY;
        SetScroll(ScrollY + step);
        if (ScrollY != before) UpdateBand();
    }

    // ---- 名前の直接入力（選択中の項目の名前をもう一度クリック。エクスプローラーと同じ） ----
    // 入力欄はこのグリッドの上に重ねる。Enter・ほかをクリックで確定、Esc でやめる。
    // 名前の検査と実際の変更は本体が行う（画像は元に戻せる名前の変更、フォルダ・ZIP はフォルダー名の変更と同じ）

    /// <summary>入力された名前を検査する（パス・フォルダのタイルか・新しい名前 → 問題があればその理由。null なら OK）</summary>
    public Func<string, bool, string, string?>? ValidateNewName { get; set; }

    /// <summary>名前が入力された（検査は済み。変わっていないときは起きない）</summary>
    public event EventHandler<NameEditedEventArgs>? NameEdited;

    private readonly System.Windows.Forms.Timer _nameEditDelay = new();
    private int _nameEditCandidate = -1;   // 押したときに名前の上だった（離したら待ち始める）
    private string? _nameEditWaiting;      // 離してから待っている項目
    private string? _nameEditPath;         // 入力している項目
    private NameEditBox? _nameEditor;

    private bool IsOnName(int index, Point client)
    {
        var cell = CurrentLayout.CellBounds(index);
        return NameTextBounds(index, cell).Contains(client.X, client.Y + ScrollY);
    }

    private void OnNameEditDelayTick(object? sender, EventArgs e)
    {
        _nameEditDelay.Stop();
        string? path = _nameEditWaiting;
        _nameEditWaiting = null;
        // 待っている間に選び直した・読み直した・ほかを操作していたらやめる
        if (path == null || !Focused || ArchiveMode || _selection.Count != 1 || !_indexByPath.TryGetValue(path, out int cell)
            || !_selection.IsSelected(cell)) return;
        BeginNameEdit(cell);
    }

    /// <summary>
    /// 選択中の項目が 1 つなら、その名前の入力を始める（F2。エクスプローラーと同じ）。
    /// 始めたら true。2 つ以上・未選択・ZIP の中では false（呼び出し側は一括の名前の変更などに回す）
    /// </summary>
    public bool BeginNameEditOnSelection()
    {
        if (ArchiveMode || _selection.Count != 1) return false;
        int cell = _selection.SelectedIndices.First();
        _nameEditDelay.Stop();
        _nameEditWaiting = null;
        BeginNameEdit(cell);
        return true;
    }

    private void BeginNameEdit(int cell)
    {
        CancelNameEdit();
        EnsureVisible(cell);
        string name = CellName(cell);
        var editor = new NameEditBox
        {
            Text = name, Font = Font, BorderStyle = BorderStyle.FixedSingle,
            BackColor = Theme.Current.Field, ForeColor = Theme.Current.Text,
            // グリッドは日本語入力を使わない設定なので、引き継がずにアドレスバーと同じ扱いにする
            ImeMode = ImeMode.NoControl,
        };
        editor.Commit += (_, _) => EndNameEdit(commit: true, keepOnError: true);
        editor.Cancel += (_, _) => EndNameEdit(commit: false, keepOnError: false);
        editor.LostFocus += (_, _) => EndNameEdit(commit: true, keepOnError: false);
        editor.TextChanged += (_, _) => LayoutNameEditor();
        _nameEditor = editor;
        _nameEditPath = CellPath(cell);
        // 折り返して出していた名前を 1 行に戻す（入力欄が上に重なる）。はみ出していた分だけスクロールの範囲も変わる
        // （UpdateScrollBar が入力欄の位置も合わせる）
        UpdateScrollBar();
        Invalidate();
        Controls.Add(editor);
        editor.Focus();
        // ファイルは拡張子の前まで、フォルダは全体を選んでおく
        int dot = name.LastIndexOf('.');
        bool plainFolder = IsFolder(cell) && !IsArchiveTile(cell);
        editor.Select(0, !plainFolder && dot > 0 ? dot : name.Length);
    }

    /// <summary>入力欄を項目の名前の位置に合わせる（幅は入力した長さに合わせて、セルより広くもなる）</summary>
    private void LayoutNameEditor()
    {
        if (_nameEditor is not { } editor || _nameEditPath == null) return;
        if (!_indexByPath.TryGetValue(_nameEditPath, out int index)) return;
        var cell = CurrentLayout.CellBounds(index);
        cell.Offset(0, -ScrollY);
        var name = NameArea(cell);
        int area = Math.Max(1, ClientSize.Width - _scroll.Width);
        int width = Math.Min(area, Math.Max(cell.Width, TextRenderer.MeasureText(editor.Text + "  ", Font).Width + LogicalToDeviceUnits(8)));
        int x = Math.Clamp(cell.X + (cell.Width - width) / 2, 0, Math.Max(0, area - width));
        editor.SetBounds(x, name.Y, width, editor.PreferredHeight);
    }

    /// <summary>名前の入力をやめる（入力した名前は捨てる）</summary>
    public void CancelNameEdit() => EndNameEdit(commit: false, keepOnError: false);

    /// <param name="keepOnError">名前に問題があれば入力を続ける（Enter のとき）。false ならやめる（ほかをクリックしたとき）</param>
    private void EndNameEdit(bool commit, bool keepOnError)
    {
        if (_nameEditor is not { } editor || _nameEditPath is not { } path) return;
        string newName = editor.Text.Trim();
        bool exists = _indexByPath.TryGetValue(path, out int cell);
        bool isFolder = exists && IsFolder(cell);
        bool changed = commit && exists && newName != Path.GetFileName(path);
        if (changed && ValidateNewName?.Invoke(path, isFolder, newName) != null)
        {
            if (keepOnError)
            {
                System.Media.SystemSounds.Beep.Play();
                return;
            }
            changed = false;
        }

        // 先に入力中の状態を解いてから閉じる（フォーカスが移るときの LostFocus で、もう一度ここに来ても何もしない）
        _nameEditor = null;
        _nameEditPath = null;
        if (editor.Focused) Focus();
        editor.Visible = false;
        BeginInvoke(() =>
        {
            Controls.Remove(editor);
            editor.Dispose();
        });
        // 名前の折り返しが戻るので、スクロールの範囲を合わせ直す（入力中にウィンドウの大きさが変わると、範囲は 1 行のままになっている）
        UpdateScrollBar();
        Invalidate();
        if (changed) NameEdited?.Invoke(this, new NameEditedEventArgs(path, isFolder, newName));
    }

    /// <summary>名前の入力欄。Enter で確定・Esc でやめる。本体のショートカット（Delete・Ctrl+C など）には渡さず文字の編集に使う</summary>
    private sealed class NameEditBox : TextBox
    {
        public event EventHandler? Commit;
        public event EventHandler? Cancel;

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Enter or Keys.Tab:
                    Commit?.Invoke(this, EventArgs.Empty);
                    return true;
                case Keys.Escape:
                    Cancel?.Invoke(this, EventArgs.Empty);
                    return true;
                case Keys.Control | Keys.A:
                    SelectAll();
                    return true;
                default:
                    return false; // 親（本体のショートカット）には回さず、文字の編集として処理させる
            }
        }
    }

    // ---- キーボード ----

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down
            or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown
        || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (CellCount == 0) return;
        var layout = CurrentLayout;
        int cols = layout.Columns;
        int pageItems = Math.Max(1, ClientSize.Height / layout.RowHeight) * cols;
        int focus = _selection.Focus;

        // チェック: MarkKey（既定 ¥）はその場で付け外し（Shift 付きは選択中の画像にチェック）、
        // MarkNextKey（既定 ^）は付け外しして次へ。どちらも設定で変えられる
        if (!e.Control && !e.Alt && (e.KeyCode == MarkKey || e.KeyCode == MarkNextKey))
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            bool multiple = SelectedImages.Count >= 2;
            int lastSelected = multiple ? _selection.SelectedIndices.Max() : -1;
            if (e.KeyCode == MarkKey)
            {
                if (e.Shift) SetMarkOnSelected(true);
                else ToggleMarks();
                return;
            }
            // ^: 付け外ししてから次へ（複数選択なら、選んだ範囲の次の画像へ）
            ToggleMarks();
            if (multiple) _selection.MoveTo(lastSelected + 1, shift: false, ctrl: false);
            else _selection.Move(1, shift: false, ctrl: false);
            EnsureVisible(_selection.Focus);
            Invalidate();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        switch (e.KeyCode)
        {
            case Keys.Space when !e.Control && !e.Alt && focus >= F:
                // Quick Look（押したまま / 短く押す の判定は開いた側で行う）
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (!e.Shift) PeekRequested?.Invoke(this, focus - F);
                return;
            case Keys.Left: _selection.Move(-1, e.Shift, e.Control); break;
            case Keys.Right: _selection.Move(1, e.Shift, e.Control); break;
            case Keys.Up: _selection.Move(-cols, e.Shift, e.Control); break;
            case Keys.Down: _selection.Move(cols, e.Shift, e.Control); break;
            case Keys.PageUp: _selection.Move(-pageItems, e.Shift, e.Control); break;
            case Keys.PageDown: _selection.Move(pageItems, e.Shift, e.Control); break;
            case Keys.Home: _selection.MoveTo(0, e.Shift, e.Control); break;
            case Keys.End: _selection.MoveTo(CellCount - 1, e.Shift, e.Control); break;
            case Keys.Space when e.Control && focus >= 0: _selection.CtrlClick(focus); break;
            case Keys.Enter when focus >= 0:
                Activate(focus);
                e.Handled = true;
                return;
            default:
                return;
        }
        e.Handled = true;
        EnsureVisible(_selection.Focus);
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _thumbnails.ThumbnailReady -= OnThumbnailReady;
            _autoScroll.Dispose();
            _nameEditDelay.Dispose();
            _folderIcon?.Dispose();
            _archiveIcon?.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>一覧で名前が入力された項目</summary>
public sealed class NameEditedEventArgs(string path, bool isFolder, string newName) : EventArgs
{
    public string Path { get; } = path;

    /// <summary>フォルダ（ZIP も）のタイル</summary>
    public bool IsFolder { get; } = isFolder;

    public string NewName { get; } = newName;
}
