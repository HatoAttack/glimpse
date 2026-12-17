// リサイズ・形式変換 / 切り抜き / 連結（image-sizechange から移植した処理）の動作確認
using ImageViewer.Core.Editing;
using ImageViewer.Core.Settings;
using ImageViewer.Core.Imaging;
using SkiaSharp;

static class EditingTests
{
    static readonly Px Red = Px.Red, Blue = Px.Blue;

    public static void Run(Action<bool, string> check, string dir)
    {
        Directory.CreateDirectory(dir);
        string P(string name) => Path.Combine(dir, name);

        // ---- 出力名 ----
        var o = new ConvertOptions { ReplaceSearch = "DSC", ReplaceWith = "photo", Suffix = "_s", Lowercase = true, Format = OutputFormat.Webp };
        check(Converter.BuildDestName("DSC001.JPG", o) == "photo001_s.webp", "出力名: 置換 → 末尾 → 小文字化、拡張子は出力形式に");
        check(Converter.BuildDestName("a.JPG", new ConvertOptions()) == "a.JPG", "出力名: 形式そのままなら拡張子もそのまま");
        check(Converter.BuildDestName("a.HEIC", new ConvertOptions()) == "a.jpg", "出力名: 書き出せない形式（HEIC）の「そのまま」は JPG");
        check(Converter.BuildDestName("a.jpg", new ConvertOptions { Suffix = "_s", UseSuffix = false }) == "a.jpg", "出力名: 「末尾に付ける」がオフなら文字列があっても付けない");

        // ---- 計画 ----
        {
            var img = new TestImage(40, 20, Px.Red);
            img.Save(P("a.png"));
            img.Save(P("a.jpg"));
            img.Save(P("b.png"));
        }
        Directory.CreateDirectory(P("resized"));
        File.WriteAllText(P(Path.Combine("resized", "b.png")), "old");
        var plan = Converter.Plan(new[] { P("a.png"), P("a.jpg"), P("b.png") }, new ConvertOptions { Format = OutputFormat.Png });
        check(plan[0].Status == ConvertStatus.Error && plan[1].Status == ConvertStatus.Error, "計画: a.png と a.jpg が両方 a.png になるのはエラー");
        check(plan[2].Status == ConvertStatus.Skip && plan[2].Target == P(Path.Combine("resized", "b.png")), "計画: 出力先（resized）に同名があれば飛ばす");
        plan = Converter.Plan(new[] { P("b.png") }, new ConvertOptions { OutputMode = OutputFolderMode.Same, Overwrite = true });
        check(plan[0].Status == ConvertStatus.Ok && plan[0].ReplacesSource, "計画: 同じフォルダ・同じ名前・上書きなら元の画像を置き換える");
        plan = Converter.Plan(new[] { P("b.png") }, new ConvertOptions { OutputMode = OutputFolderMode.Custom, CustomFolder = P("out") });
        check(plan[0].Target == P(Path.Combine("out", "b.png")), "計画: 指定のフォルダ");

        // ---- 前回の設定のまま実行してよいか（新しいファイルを作るだけのときだけ） ----
        var quick = new ConvertOptions();
        check(Converter.QuickRunBlocker(Converter.Plan(new[] { P("a.png") }, quick), quick) == null, "そのまま実行: resized に新しく作るだけなら実行できる");
        check(Converter.QuickRunBlocker(Converter.Plan(new[] { P("b.png") }, quick), quick)?.Contains("変換する画像がありません") == true,
            "そのまま実行: 全部飛ばすなら設定画面へ");
        var replace = new ConvertOptions { OutputMode = OutputFolderMode.Same, Overwrite = true };
        check(Converter.QuickRunBlocker(Converter.Plan(new[] { P("b.png") }, replace), replace)?.Contains("置き換える") == true, "そのまま実行: 元の画像を置き換えるなら設定画面へ");
        var overwrite = new ConvertOptions { Overwrite = true };
        check(Converter.QuickRunBlocker(Converter.Plan(new[] { P("b.png") }, overwrite), overwrite)?.Contains("上書き") == true, "そのまま実行: 上書きになるなら設定画面へ");
        var clash = new ConvertOptions { Format = OutputFormat.Png };
        check(Converter.QuickRunBlocker(Converter.Plan(new[] { P("a.png"), P("a.jpg") }, clash), clash) != null, "そのまま実行: 出力名が重なるなら設定画面へ");
        // 確かめた後に保存先ができたら上書きしない（ほかの処理が同時に作った等）
        var racePlan = Converter.Plan(new[] { P("a.png") }, quick with { Suffix = "_race" });
        string raced = racePlan[0].Target;
        File.WriteAllText(raced, "other");
        var raceResult = Converter.Run(racePlan, quick with { Suffix = "_race", Overwrite = true }, createOnly: true);
        check(raceResult.Converted == 0 && raceResult.Skipped == 1 && raceResult.Errors.Count == 0 && File.ReadAllText(raced) == "other",
            "そのまま実行: 実行中に保存先ができたら上書きせずに飛ばす");
        raceResult = Converter.Run(racePlan, quick with { Suffix = "_race" });
        check(raceResult.Skipped == 1 && File.ReadAllText(raced) == "other", "上書きしない設定: 実行中に保存先ができたら飛ばす");
        check(!Directory.GetFiles(P("resized"), "*.tmp").Any(), "飛ばしたときも一時ファイルが残らない");
        var noFolder = new ConvertOptions { OutputMode = OutputFolderMode.Custom };
        check(Converter.QuickRunBlocker(Converter.Plan(new[] { P("a.png") }, noFolder), noFolder) != null, "そのまま実行: 出力先の指定が無いなら設定画面へ");

        // ---- 変換 ----
        string src = P("photo.jpg");
        SplitImage(2000, 1000).Save(src, new TestExif { Orientation = 6, Artist = "someone" }); // 時計回り 90° で正立 → 1000x2000
        var opts = new ConvertOptions { LongEdge = 600, Format = OutputFormat.Png };
        var result = Converter.Run(Converter.Plan(new[] { src }, opts), opts);
        string outPng = P(Path.Combine("resized", "photo.png"));
        {
            var img = TestImage.Load(outPng);
            check(result.Converted == 1 && img.Width == 300 && img.Height == 600 && !TestImage.HasExif(outPng) && img[150, 10].Near(Px.Red, 39),
                $"リサイズ: 回転を反映して長辺 600（{img.Width}x{img.Height}）・PNG へ・メタデータを消す");
        }
        check(!Directory.GetFiles(P("resized"), "*.tmp").Any(), "一時ファイルが残らない");

        opts = new ConvertOptions { LongEdge = 5000, StripMetadata = false, Suffix = "_big", OutputMode = OutputFolderMode.Same };
        Converter.Run(Converter.Plan(new[] { src }, opts), opts);
        check(TestImage.SizeOf(P("photo_big.jpg")) == (1000, 2000) && TestImage.ReadExif(P("photo_big.jpg"))?.Artist == "someone",
            "拡大しない（既定）・メタデータを残す");
        opts = opts with { NoUpscale = false, Suffix = "_up", LongEdge = 3000, Format = OutputFormat.Webp };
        Converter.Run(Converter.Plan(new[] { src }, opts), opts);
        check(TestImage.SizeOf(P("photo_up.webp")) == (1500, 3000), $"拡大あり・WEBP へ（{TestImage.SizeOf(P("photo_up.webp"))}）");

        // ---- 幅 × 高さをぴったり指定 ----
        var exact = new ConvertOptions { ExactSize = true, ExactWidth = 560, ExactHeight = 315 };
        check(Converter.OutputGeometry(1920, 1078, new ConvertOptions { LongEdge = 560 }) is (_, 560, 314),
            "長辺の指定: 16:9 より少し低い画像は短い辺が 1px 足りなくなる（比率を保つので）");
        check(Converter.OutputGeometry(1120, 629, new ConvertOptions { LongEdge = 560 }) is (_, 560, 315), "長辺の指定: ちょうど .5 は切り上げる（314.5 → 315）");
        check(Converter.OutputGeometry(1920, 1078, exact) is ({ Left: 2, Top: 0, Width: 1916, Height: 1078 }, 560, 315),
            "幅 × 高さの指定: 比率が合わない分は中央から切って、ぴったりの大きさにする（横を切る）");
        check(Converter.OutputGeometry(1920, 1080, exact) is ({ Left: 0, Top: 0, Width: 1920, Height: 1080 }, 560, 315), "幅 × 高さの指定: 比率が同じなら切らない");
        check(Converter.OutputGeometry(1000, 2000, exact) is ({ Left: 0, Top: 718, Width: 1000, Height: 563 }, 560, 315), "幅 × 高さの指定: 縦長の画像は上下を切る");
        check(Converter.OutputGeometry(400, 300, exact) is ({ Width: 400, Height: 300 }, 400, 300)
              && Converter.OutputGeometry(400, 300, exact with { NoUpscale = false }) is ({ Left: 0, Top: 37, Width: 400, Height: 225 }, 560, 315),
            "幅 × 高さの指定: 指定より小さい画像は「拡大しない」ならそのまま、オフなら切って拡大");
        opts = new ConvertOptions { ExactSize = true, ExactWidth = 200, ExactHeight = 100, Suffix = "_exact", OutputMode = OutputFolderMode.Same };
        Converter.Run(Converter.Plan(new[] { src }, opts), opts);
        var exactSize = TestImage.SizeOf(P("photo_exact.jpg"));
        check(exactSize == (200, 100), $"幅 × 高さの指定: 保存した画像がぴったりの大きさ（{exactSize}）");
        check(Converter.Describe(exact).StartsWith("560 × 315px"), "幅 × 高さの指定: 設定の説明に大きさを出す");

        string transparent = P("clear.png");
        new TestImage(10, 10, Px.Transparent).Save(transparent);
        opts = new ConvertOptions { LongEdge = ConvertOptions.KeepSize, Format = OutputFormat.Jpeg, OutputMode = OutputFolderMode.Same };
        Converter.Run(Converter.Plan(new[] { transparent }, opts), opts);
        {
            var img = TestImage.Load(P("clear.jpg"));
            check(img.Width == 10 && img[5, 5].Near(Px.White, 39), "サイズそのまま JPG へ（透過は白）");
        }

        File.WriteAllText(P("broken.png"), "not an image");
        opts = new ConvertOptions { OutputMode = OutputFolderMode.Same, Suffix = "_x" };
        result = Converter.Run(Converter.Plan(new[] { P("broken.png"), transparent }, opts), opts);
        check(result.Converted == 1 && result.Errors.Count == 1 && !File.Exists(P("broken_x.png")), "読めない画像はエラーにして続ける（書きかけを残さない）");

        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            result = Converter.Run(Converter.Plan(new[] { transparent }, opts with { Suffix = "_c" }), opts with { Suffix = "_c" }, null, cts.Token);
            check(result.Canceled && result.Converted == 0, "中断");
        }

        bool tooBig = false;
        try
        {
            using var img = new ApiImage(ImageSaver.WebpMaxEdge + 1, 1);
            ImageSaver.Save(img, P("wide.webp"));
        }
        catch (NotSupportedException) { tooBig = true; }
        check(tooBig && !File.Exists(P("wide.webp")), "WEBP の上限を超えるとエラー");

        // ---- 保存の画質 ----
        long SavedSize(string name)
        {
            using var img = new ApiImage(64, 64);
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 64; x++)
                    img[x, y] = new Px((byte)(x * 4), (byte)(y * 4), (byte)((x * y) % 256));
            ImageSaver.Save(img, P(name));
            return new FileInfo(P(name)).Length;
        }
        ImageSaver.JpegQuality = 20;
        long low = SavedSize("q20.jpg");
        ImageSaver.JpegQuality = 98;
        long high = SavedSize("q98.jpg");
        check(low < high, "画質: JPEG の画質を上げるとファイルが大きくなる");
        ImageSaver.JpegQuality = 0;
        ImageSaver.WebpQuality = 500;
        check(ImageSaver.JpegQuality == ImageSaver.MinQuality && ImageSaver.WebpQuality == ImageSaver.MaxQuality, "画質: 範囲外は 1〜100 に丸める");
        ImageSaver.JpegQuality = ImageSaver.WebpQuality = ImageSaver.DefaultQuality;

        // リサイズ・形式変換の画質: 保存の画質の設定より、変換で指定した画質を使う（指定しなければ設定のまま）
        SavedSize("q_src.png");
        long Converted(string name, OutputFormat format, int? quality)
        {
            Converter.ConvertOne(P("q_src.png"), P(name), new ConvertOptions { LongEdge = ConvertOptions.KeepSize, Format = format, Quality = quality });
            return new FileInfo(P(name)).Length;
        }
        long jpegDefault = Converted("c_default.jpg", OutputFormat.Jpeg, null);
        check(Converted("c_q20.jpg", OutputFormat.Jpeg, 20) < jpegDefault && jpegDefault < Converted("c_q100.jpg", OutputFormat.Jpeg, 100)
              && jpegDefault == Converted("c_q90.jpg", OutputFormat.Jpeg, ImageSaver.DefaultQuality),
            "変換の画質: JPG は指定した画質で書く（指定なしは保存の画質の設定）");
        check(Converted("c_q20.webp", OutputFormat.Webp, 20) < Converted("c_q100.webp", OutputFormat.Webp, 100), "変換の画質: WEBP も指定した画質で書く");
        check(Converted("c_q0.jpg", OutputFormat.Jpeg, 0) == Converted("c_q1.jpg", OutputFormat.Jpeg, 1), "変換の画質: 範囲外は 1〜100 に丸める");

        // ---- 切り抜き ----
        var (cx, cy, cw, ch) = Cropper.CenterRect(400, 300, 1.0);
        check(cx == 50 && cy == 0 && cw == 300 && ch == 300, "切り抜き: 中央の 1:1");
        check(Cropper.Flip(4.0 / 3, true) == 0.75, "切り抜き: 縦横の入れ替え");
        check(Cropper.ClampBox(-3, 2.4, 500, 99.6, 400, 300) == new SKRectI(0, 2, 400, 100), "切り抜き: 画像の範囲に丸める");

        // 枠の引き継ぎ（iPhone のスクショを 1:2 で、中央より少し下を切り抜く例）
        var shot = (X0: 0.0, Y0: 150.0, X1: 1179.0, Y1: 2508.0); // 1179 × 2556 の画像の、中央より少し下の 1:2
        check(Cropper.CarryRect(shot, 1179, 2556, 1179, 2556) == (0, 150, 1179, 2508), "切り抜き: 同じ大きさの画像には同じ範囲");
        var half = Cropper.CarryRect(shot, 1179, 2556, 590, 1278); // 同じ縦横比で半分の大きさ
        check(Math.Abs(half.Y0 - 75) < 1 && Math.Abs((half.X1 - half.X0) * 2 - (half.Y1 - half.Y0)) < 0.01,
            $"切り抜き: 大きさが違えば割合で合わせ、アスペクト比は保つ（{half}）");
        var wide = Cropper.CarryRect(shot, 1179, 2556, 1000, 1000); // 縦横比が違う画像
        check(wide.X0 >= 0 && wide.Y0 >= 0 && wide.X1 <= 1000 && wide.Y1 <= 1000
              && Math.Abs((wide.X1 - wide.X0) * 2 - (wide.Y1 - wide.Y0)) < 0.01, $"切り抜き: 縦横比が違っても画像からはみ出さない（{wide}）");
        var edge = Cropper.CarryRect((300, 200, 400, 300), 400, 300, 200, 300); // 右端の枠を幅の狭い画像へ
        check(edge.X1 <= 200 && edge.X0 >= 0, $"切り抜き: 端に寄せた枠も画像の中に収める（{edge}）");
        Cropper.CropCenter(src, 1.0, Cropper.OutputPathFor(src, dir));
        string second = Cropper.OutputPathFor(src, dir);
        check(second == P("photo_crop (2).jpg"), "切り抜き: 同名があれば (2) を付ける");
        Cropper.CropCarried(src, (0, 0, 100, 50), 200, 100, P("carried.png"));
        {
            var (cw2, ch2) = TestImage.SizeOf(P("carried.png"));
            using var whole = ImageLoader.Load(src); // 回転を反映した大きさで比べる
            // 200 × 100 の画像での 100 × 50 の枠を、縦横同じ倍率（小さい方の比）で合わせた大きさになる
            double carry = Math.Min(whole.Width / 200.0, whole.Height / 100.0);
            check(Math.Abs(cw2 - 100 * carry) <= 1 && Math.Abs(ch2 - 50 * carry) <= 1,
                $"切り抜き: 一括で枠を引き継いで切り抜く（{whole.Width}x{whole.Height} → {cw2}x{ch2}）");
        }
        var cropSize = TestImage.SizeOf(P("photo_crop.jpg"));
        check(cropSize == (1000, 1000), $"切り抜き: 回転を反映した画像の中央 1:1（{cropSize}）");

        // 上書き（保存先が元のファイル）
        new TestImage(200, 100, Px.Red).Save(P("over.png"));
        Cropper.CropCenter(P("over.png"), 1.0, P("over.png"));
        var overSize = TestImage.SizeOf(P("over.png"));
        check(overSize == (100, 100), $"切り抜き: 元のファイルに上書きできる（{overSize}）");
        using (var whole = ImageLoader.Load(P("over.png")))
            Cropper.SaveCrop(whole, new SKRectI(0, 0, 40, 30), P("over.png"), P("over.png"));
        overSize = TestImage.SizeOf(P("over.png"));
        check(overSize == (40, 30), $"切り抜き: 表示中の画像の範囲で上書きできる（{overSize}）");
        TestImage.SaveFrames(P("over.gif"), new[] { new TestImage(20, 20, Px.Red), new TestImage(20, 20, Px.Blue) }, new[] { 10, 10 });
        long gifSize = new FileInfo(P("over.gif")).Length;
        bool refused = false;
        try { Cropper.CropCenter(P("over.gif"), 1.0, P("over.gif")); }
        catch (NotSupportedException) { refused = true; }
        check(refused && new FileInfo(P("over.gif")).Length == gifSize, "切り抜き: アニメーションは上書きしない（元のまま）");

        // ---- モザイク・ぼかし ----
        check(Masker.EffectSize(3000, 2000, 3) == 30 && Masker.EffectSize(10, 10, 1) == 2, "モザイク: マスの大きさは長い辺に対する割合（最小 2px）");
        check(Masker.EffectSize(300, 300, 99) == Masker.EffectSize(300, 300, Masker.MaxLevel), "モザイク: 強さは 1〜10 に丸める");
        var carried = Masker.CarryRegions(new[] { MaskRegion.Rect(10, 20, 30, 40) }, 100, 100, 200, 50);
        check(carried.Count == 1 && (carried[0].X0, carried[0].Y0, carried[0].X1, carried[0].Y1) == (20, 10, 60, 20),
            $"モザイク: 大きさが違う画像には縦横それぞれ割合で範囲を合わせる（{carried[0]}）");
        // 左半分が赤・右半分が青の画像。左の 20 × 20 だけにかけると、そこは市松から 1 色になり、外は変わらない
        using (var img = new ApiImage(40, 40, Blue))
        {
            for (int y = 0; y < 20; y++)
                for (int x = 0; x < 20; x++)
                    img[x, y] = (x + y) % 2 == 0 ? Red : Blue;
            var before = img[30, 30];
            Masker.Apply(img, new[] { MaskRegion.Rect(0, 0, 20, 20) }, MaskEffect.Mosaic, 10);
            check(img[0, 0] == img[9, 9] && img[0, 0] == img[1, 0], "モザイク: 範囲の中はマスごとに 1 色");
            check(img[30, 30] == before && img[20, 0] == Blue, "モザイク: 範囲の外は変えない");
            // マスより小さい範囲（ドラッグし始めの数 px など）でも例外にならず、マスを範囲に合わせてかける
            for (int y = 30; y < 34; y++)
                for (int x = 30; x < 34; x++)
                    img[x, y] = (x + y) % 2 == 0 ? Red : Blue;
            bool thrown = false;
            try
            {
                Masker.Apply(img, new[] { MaskRegion.Rect(30, 30, 34, 34), MaskRegion.Rect(0, 30, 1, 35) }, MaskEffect.Mosaic, 10);
                Masker.Apply(img, new[] { MaskRegion.Rect(30, 30, 34, 34) }, MaskEffect.Blur, 10);
                // ぼかしも、差し渡しが範囲より大きいと例外になる（ボックスぼかしで実際に起きた）。1〜3px の範囲や円でも止まらない
                foreach (var effect in new[] { MaskEffect.Blur, MaskEffect.BoxBlur })
                    foreach (int w in new[] { 1, 2, 3, 5 })
                        Masker.Apply(img, new[] { MaskRegion.Rect(0, 0, w, 12), new MaskRegion(MaskShape.Ellipse, 10, 10, 10 + w, 13) }, effect, 40);
            }
            catch (ArgumentException) { thrown = true; }
            check(!thrown && img[30, 30] == img[33, 33], "モザイク: マスより小さい範囲でも失敗せず、範囲を 1 マスにする");
        }
        using (var img = new ApiImage(40, 40, Blue))
        {
            for (int y = 0; y < 40; y++)
                for (int x = 0; x < 40; x++)
                    img[x, y] = (x + y) % 2 == 0 ? Red : Blue;
            Masker.Apply(img, new[] { MaskRegion.Rect(0, 0, 20, 40), MaskRegion.Rect(-5, -5, -5, -5) }, MaskEffect.Blur, 8);
            var mid = img[10, 20];
            check(mid.R is > 60 and < 200 && mid.B is > 60 and < 200, $"ぼかし: 範囲の中は混ざる（{mid}）");
            check(img[30, 20] == ((30 + 20) % 2 == 0 ? Red : Blue), "ぼかし: 範囲の外は変えない（画像の外の範囲は無視する）");
        }
        // 円・楕円と自由な形: 外枠の中でも、形の外は変えない
        static ApiImage Checker()
        {
            var c = new ApiImage(40, 40);
            for (int y = 0; y < 40; y++)
                for (int x = 0; x < 40; x++)
                    c[x, y] = (x + y) % 2 == 0 ? Red : Blue;
            return c;
        }
        var ellipse = new MaskRegion(MaskShape.Ellipse, 0, 0, 40, 40);
        check(ellipse.Contains(20, 20) && !ellipse.Contains(1, 1), "円: 中心は中、外枠の角は外");
        using (var img = Checker())
        {
            Masker.Apply(img, new[] { ellipse }, MaskEffect.Blur, 8);
            var mid = img[20, 20];
            check(mid.R is > 60 and < 200 && img[0, 0] == Red && img[39, 0] == Blue, $"円: 円の中だけ混ざり、外枠の角は変えない（{mid}）");
        }
        var triangle = MaskRegion.FromPath(new[] { (0.0, 0.0), (40.0, 0.0), (0.0, 40.0) });
        check(triangle is { Shape: MaskShape.Freehand, Width: 40, Height: 40 } && triangle.Contains(5, 5) && !triangle.Contains(35, 35),
            "自由な形: なぞった点から外枠と形を作る（中・外の判定）");
        check(MaskRegion.FromPath(new[] { (0.0, 0.0), (10.0, 10.0) }) == null, "自由な形: 点が 3 つ未満なら作らない");
        using (var img = Checker())
        {
            Masker.Apply(img, new[] { triangle! }, MaskEffect.Blur, 8);
            var inside = img[5, 5];
            check(inside.R is > 60 and < 200 && img[35, 35] == Red && img[30, 31] == Blue, $"自由な形: 形の中だけ混ざり、外は変えない（{inside}）");
        }
        // ボックスぼかし・塗りつぶし: 形の中だけ変え、外は変えない（塗りつぶしは黒一色）
        using (var img = Checker())
        {
            Masker.Apply(img, new[] { ellipse }, MaskEffect.BoxBlur, 8);
            var mid = img[20, 20];
            check(mid.R is > 60 and < 200 && img[0, 0] == Red, $"ボックスぼかし: 円の中だけ混ざる（{mid}）");
        }
        using (var img = Checker())
        {
            var black = new Px(0, 0, 0);
            Masker.Apply(img, new[] { triangle!, MaskRegion.Rect(30, 30, 40, 40) }, MaskEffect.Fill, 0);
            check(img[5, 5] == black && img[35, 35] == black && img[29, 31] == Red && img[25, 25] == Red,
                "塗りつぶし: 自由な形・四角の中を黒で塗り、外は変えない（強さは使わない）");
        }
        check(Masker.OutputPathFor(P("mask.png"), dir, MaskEffect.BoxBlur) == P("mask_boxblur.png")
              && Masker.OutputPathFor(P("mask.png"), dir, MaskEffect.Fill) == P("mask_fill.png"), "保存先の名前は _boxblur / _fill");
        var moved = Masker.CarryRegions(new[] { triangle! }, 40, 40, 80, 80)[0];
        check(moved.Contains(10, 10) && !moved.Contains(70, 70), "自由な形: 大きさの違う画像へ引き継ぐと形ごと伸びる");

        // 傾けた・倒した四角（赤枠と同じ持ち方: 傾ける前の四角と、傾き・左右の辺の倒れ）
        var diamond = MaskRegion.Rect(10, 10, 30, 30) with { Angle = 45 };
        var (dl, dt, dr, db) = diamond.Bounds;
        check(diamond.Transformed && diamond.Contains(20, 20) && diamond.Contains(6.5, 20) && !diamond.Contains(11, 11)
              && Math.Abs(dl - (20 - 10 * Math.Sqrt(2))) < 1e-9 && Math.Abs(db - (20 + 10 * Math.Sqrt(2))) < 1e-9,
            $"傾けた四角: 45° 回すとひし形（中・外の判定と、四隅が収まる四角 {dl:0.##},{dt:0.##}〜{dr:0.##},{db:0.##}）");
        var slanted = MaskRegion.Rect(10, 10, 30, 30) with { Skew = 45 };
        check(slanted.Transformed && slanted.Contains(35, 11) && !slanted.Contains(12, 11) && slanted.Contains(5, 29) && !slanted.Contains(28, 29)
              && slanted.Width == 20 && slanted.Height == 20,
            "倒した四角: 上の辺が右へ、下の辺が左へずれる平行四辺形（幅・高さは変えない）");
        // 大きさを変えた後の形が画像からはみ出すか（100×100 の画像で 45° 回した 40×40 の正方形）
        var turned = MaskRegion.Rect(30, 30, 70, 70) with { Angle = 45 };
        var grown = turned.WithBounds(30, 30, 90, 90); // 下の角を引いて大きくした: 四隅が画像の外へ出る
        var overEdge = MaskRegion.Rect(80, 30, 120, 70) with { Angle = 45 };
        check(turned.StaysInside(turned, 100, 100) && !grown.StaysInside(turned, 100, 100)
              && overEdge.WithBounds(85, 35, 115, 65).StaysInside(overEdge, 100, 100) && !overEdge.WithBounds(80, 30, 130, 80).StaysInside(overEdge, 100, 100),
            "傾けた四角: 大きさを変えて画像の外へ出るなら変えない（既にはみ出していれば、それより外へ出なければよい）");
        check(!MaskRegion.Rect(0, 0, 10, 10).Transformed && !(new MaskRegion(MaskShape.Ellipse, 0, 0, 10, 10) with { Angle = 30 }).Transformed,
            "傾けていない四角と、四角以外は傾けない");
        using (var img = Checker())
        {
            var black = new Px(0, 0, 0);
            Masker.Apply(img, new[] { diamond }, MaskEffect.Fill, 0);
            check(img[20, 20] == black && img[7, 20] == black && img[11, 11] == Red && img[29, 10] == Blue,
                "傾けた四角: 塗りつぶしは形の中だけ（四隅が収まる四角の角は変えない）");
        }
        using (var img = Checker())
        {
            Masker.Apply(img, new[] { slanted }, MaskEffect.Blur, 8);
            var inside = img[30, 12];
            check(inside.R is > 60 and < 200 && img[12, 11] == Blue && img[28, 29] == Blue, $"倒した四角: ぼかしは形の中だけ（{inside}）");
        }

        new TestImage(60, 30, Px.Red).Save(P("mask.png"));
        string maskOut = Masker.OutputPathFor(P("mask.png"), dir, MaskEffect.Mosaic);
        check(maskOut == P("mask_mosaic.png") && Masker.OutputPathFor(P("mask.png"), dir, MaskEffect.Blur) == P("mask_blur.png"),
            "モザイク: 保存先の名前は _mosaic / _blur");
        using (var whole = ImageLoader.Load(P("mask.png")))
        {
            Masker.SaveMasked(whole, new[] { MaskRegion.Rect(0, 0, 10, 10) }, MaskEffect.Mosaic, 5, P("mask.png"), maskOut);
            check(whole.Width == 60 && TestImage.FromApi(whole)[0, 0] == Red, "モザイク: 保存しても表示中の画像は変えない");
        }
        check(File.Exists(maskOut), "モザイク: 別の名前で保存できる");
        Masker.MaskCarried(P("mask.png"), new[] { MaskRegion.Rect(0, 0, 10, 10) }, 60, 30, MaskEffect.Blur, 5, P("mask.png"));
        check(TestImage.SizeOf(P("mask.png")) == (60, 30), "モザイク: 元のファイルに上書きできる（大きさはそのまま）");
        refused = false;
        try { Masker.MaskCarried(P("over.gif"), new[] { MaskRegion.Rect(0, 0, 10, 10) }, 20, 20, MaskEffect.Mosaic, 5, P("over.gif")); }
        catch (NotSupportedException) { refused = true; }
        check(refused && new FileInfo(P("over.gif")).Length == gifSize, "モザイク: アニメーションは上書きしない（元のまま）");

        // ---- 枠・矢印 ----
        var frame = new Annotation(AnnotationKind.Frame, 20, 20, 80, 60, Red, 4, 0, 4, false);
        using (var img = new ApiImage(100, 80, Blue))
        {
            Annotator.Draw(img, new[] { frame });
            check(img[20, 40] == Red && img[50, 20] == Red && img[79, 59] == Red && img[18, 18] == Red, "枠: 線の中心が四角の辺を通り、丸みが 0 なら外側の角まで塗る");
            check(img[50, 40] == Blue && img[10, 10] == Blue && img[50, 63] == Blue, "枠: 中と外は変えない");
        }
        using (var img = new ApiImage(100, 80, Blue))
        {
            Annotator.Draw(img, new[] { frame with { CornerRadius = 20 } });
            check(img[18, 18] == Blue && img[20, 40] == Red && img[50, 20] == Red, "枠: 角の丸みを付けると角が丸くなる（辺はそのまま）");
        }
        var tilted = frame with { Angle = 90 };
        check(tilted.Distance(50, 10) < 0 && tilted.Distance(20, 40) > 0 && tilted.Distance(50, 40) > 0,
            "枠: 傾けると中心を軸に回る（90° なら横長が縦長に。中は線にならない）");
        var (tl, tt, tr, tb) = (frame with { Angle = 45 }).Bounds;
        double half45 = (30 + 20) / Math.Sqrt(2); // 半分の大きさ 30 × 20 を 45° 傾けたときの、外枠の半分の幅・高さ
        check(Math.Abs(tl - (50 - half45)) < 1e-9 && Math.Abs(tr - (50 + half45)) < 1e-9 && Math.Abs(tt - (40 - half45)) < 1e-9 && Math.Abs(tb - (40 + half45)) < 1e-9,
            "枠: 傾けた枠の外枠は四隅が収まる四角");
        using (var img = new ApiImage(100, 80, Blue))
        {
            Annotator.Draw(img, new[] { tilted });
            check(img[50, 10] == Red && img[20, 40] == Blue && img[50, 40] == Blue, "枠: 傾けた枠を描ける");
        }
        check(frame.Corners[0] == (20, 20) && frame.Corners[2] == (80, 60), "枠: 傾けていない枠の四隅は (X0, Y0)〜(X1, Y1)");
        var skewed = frame with { Skew = 45 }; // 上の辺は右へ 20、下の辺は左へ 20 ずれる
        var sc = skewed.Corners;
        check(Math.Abs(sc[0].X - 40) < 1e-9 && Math.Abs(sc[1].X - 100) < 1e-9 && Math.Abs(sc[2].X - 60) < 1e-9 && Math.Abs(sc[3].X - 0) < 1e-9 && sc[0].Y == 20 && sc[2].Y == 60,
            "枠: 倒すと上の辺が右へ、下の辺が左へずれた平行四辺形になる（幅・高さはそのまま）");
        // 左の辺の真ん中は (20, 40)。辺に垂直（左上へ）に太さの半分 2 だけ離れた所が縁
        check(Math.Abs(skewed.Distance(20, 40) + 2) < 1e-6 && Math.Abs(skewed.Distance(20 - Math.Sqrt(2), 40 - Math.Sqrt(2))) < 1e-6
              && Math.Abs(skewed.Distance(70, 20) + 2) < 1e-6 && skewed.Distance(30, 50) > 0,
            "枠: 倒した枠も線の太さはどの辺も同じ（左右の辺から垂直に測る）");
        check((frame with { Skew = 999 }).Shear == Math.Tan(Annotator.MaxSkew * Math.PI / 180) && (frame with { Skew = 30, Kind = AnnotationKind.Arrow }).Shear == 0,
            "枠: 倒せるのは ±75° まで。枠のほかは倒さない");
        using (var img = new ApiImage(100, 80, Blue))
        {
            Annotator.Draw(img, new[] { skewed });
            check(img[70, 20] == Red && img[19, 40] == Red && img[50, 40] == Blue && img[50, 30] == Blue && img[10, 25] == Blue, "枠: 倒した枠を描ける");
        }
        using (var img = new ApiImage(200, 100, Blue))
        {
            // 75° 倒すと右上の角は 15° の尖った角になり、線の外側が角の先へ 3 / sin 7.5° ≒ 23px 伸びる（角は (137.3, 40)）
            Annotator.Draw(img, new[] { new Annotation(AnnotationKind.Frame, 60, 40, 100, 60, Red, 6, 0, 4, false) { Skew = 75 } });
            check(img[149, 38] == Red, "枠: 大きく倒したときの尖った角の先も切れずに描く");
        }
        check((frame with { CornerRadius = 999 }).Distance(19.5, 19.5) == (frame with { CornerRadius = 20 }).Distance(19.5, 19.5),
            "枠: 角の丸みは短い辺の半分まで");
        using (var img = new ApiImage(100, 80, Blue))
        {
            Annotator.Draw(img, new[] { frame with { Thickness = 12 } });
            check(img[15, 40] == Red && img[25, 40] == Red && img[27, 40] == Blue, "枠: 太さを変えると線が両側に太る");
        }
        using (var img = new ApiImage(100, 80, Blue))
        {
            Annotator.Draw(img, new[] { frame with { Shadow = true } });
            check(img[50, 63].B < 255 && img[50, 63].R == 0 && img[50, 16] == Blue && img[20, 40] == Red, "枠: 影は右下にだけ落ちる（線の色は変えない）");
        }
        var arrow = new Annotation(AnnotationKind.Arrow, 10, 40, 90, 40, Red, 4, 0, 4, false);
        using (var img = new ApiImage(100, 80, Blue))
        {
            Annotator.Draw(img, new[] { arrow });
            check(img[50, 40] == Red && img[50, 45] == Blue && img[76, 45] == Red && img[86, 40] == Red, "矢印: 軸と、(X1, Y1) 側に先端の三角を描く");
            check(img[95, 40] == Blue && img[5, 40] == Blue && img[60, 50] == Blue, "矢印: 端より先と横は変えない");
        }
        using (var img = new ApiImage(100, 80, Blue))
        {
            Annotator.Draw(img, new[] { arrow with { HeadSize = 8 }, arrow with { X0 = 50, Y0 = 70, X1 = 50, Y1 = 70 } });
            check(img[60, 50] == Red && img[50, 70] == Blue, "矢印: 先端の大きさを変えると三角が大きくなる（長さ 0 の矢印は描かない）");
        }
        using (var img = new ApiImage(100, 80, Blue))
        {
            // 底辺の幅 16 のまま、高さを 16 → 32 に（根元は x = 58）
            Annotator.Draw(img, new[] { arrow with { HeadLength = 2 } });
            check(img[70, 43] == Red && img[59, 46] == Red && img[59, 49] == Blue, "矢印: 先端の長さを変えると、底辺の幅は変えずに三角が長くなる");
        }
        using (var img = new ApiImage(100, 80, Blue))
        {
            Annotator.Draw(img, new[] { arrow });
            check(img[70, 43] == Blue, "矢印: 先端の長さが初めの値（1）なら、三角は底辺と同じ高さ");
        }
        var bent = arrow with { Bend = 0.5 }; // 右へ進む矢印を下へふくらませた半円（中心 (50, 40)、半径 40）
        using (var img = new ApiImage(100, 100, Blue))
        {
            Annotator.Draw(img, new[] { bent });
            check(img[50, 79] == Red && img[22, 68] == Red && img[50, 40] == Blue && img[50, 30] == Blue, "矢印: 曲げると両端を通る弧になる（正なら進む向きの右へふくらむ）");
            check(img[90, 50] == Red && img[95, 40] == Blue, "矢印: 曲げた矢印も先端に三角を描く（弧に沿った向き）");
        }
        check(bent.Distance(50.5, 79.5) < 0 && bent.Distance(50, 40) > 10 && Math.Abs(bent.Bounds.Bottom - 80) < 1e-6 && bent.Bounds.Top == 40,
            "矢印: 曲げた矢印は弧の上が線の上（クリックで選べる）。収まる四角は弧のふくらみまで");
        using (var img = new ApiImage(100, 100, Blue))
        {
            Annotator.Draw(img, new[] { arrow with { Bend = -0.3 } });
            check(img[50, 16] == Red && img[50, 64] == Blue, "矢印: 負に曲げると左（右へ進む矢印は上）へふくらむ");
        }
        check(Math.Abs((bent with { Bend = 99 }).PointAlong(0.5).Y - 120) < 1e-6 && (bent with { Kind = AnnotationKind.Frame }).Arc == null && bent.Scale(0.5).Bend == 0.5,
            "矢印: 曲がりは MaxBend まで。矢印のほかは曲げない。縮小しても曲がり具合は同じ");
        // ---- 文字・番号・吹き出し（書体は PC によって違うので、文字の形そのものでなく位置と色で確かめる） ----
        var White = new Px(255, 255, 255);
        var label = new Annotation(AnnotationKind.Text, 20, 20, 0, 0, Red, 2, 4, 4, false) { Text = "AB", FontSize = 20 };
        using (var img = new ApiImage(200, 120, Blue))
        {
            Annotator.Draw(img, new[] { label });
            var (bx, by, bw, bh) = label.Body;
            int inside = 0, outside = 0;
            for (int y = 0; y < img.Height; y++)
                for (int x = 0; x < img.Width; x++)
                {
                    if (img[x, y] == Blue) continue;
                    if (x >= bx - 1 && x <= bx + bw && y >= by - 1 && y <= by + bh) inside++;
                    else outside++;
                }
            check(inside > 20 && outside == 0 && bx == 20 && by == 20 && bw > 10 && bh >= 20, "文字: (X0, Y0) を左上にした本体の中にだけ描く");
        }
        var boxed = label with { Background = TextBackground.Box, Fill = White };
        var (ox, oy, ow, oh) = boxed.Body;
        using (var img = new ApiImage(200, 120, Blue))
        {
            Annotator.Draw(img, new[] { boxed });
            int midY = (int)(oy + oh / 2);
            check(ow > label.Body.Width && img[(int)ox, midY] == Red && img[(int)ox + 4, midY] == White && img[(int)ox - 3, midY] == Blue,
                "文字: 帯は余白を足した角丸の四角（線は色、中は中の色）");
        }
        using (var img = new ApiImage(200, 120, Blue))
        {
            var Green = new Px(0, 128, 0);
            Annotator.Draw(img, new[] { boxed with { TextColor = Green } });
            int green = 0, red = 0; // 縁から離れた中の画素（文字）の色
            for (int y = (int)oy + 4; y < oy + oh - 4; y++)
                for (int x = (int)ox + 4; x < ox + ow - 4; x++)
                {
                    if (img[x, y] == Green) green++;
                    else if (img[x, y] == Red) red++;
                }
            check(green > 10 && red == 0 && img[(int)ox, (int)(oy + oh / 2)] == Red, "文字: 文字の色は縁の色と別に決められる（決めなければ縁と同じ色）");
        }
        check((label with { FontName = "この名前の書体は無い" }).Body == label.Body && (label with { FontName = Annotator.DefaultFontName }).Body == label.Body
            && Annotator.FontNames().Contains(Annotator.DefaultFontName), "文字: 書体を選べる（無い書体・空の名前は初めの書体で描く）");
        // 2 行目が短い文字: 左寄せなら 2 行目は本体の左側に、右寄せなら右側に描く（本体の大きさは同じ）
        var lines = label with { Text = "ABCDEFGH\nI" };
        var (lx, ly, lw, lh) = lines.Body;
        int InkAt(TextLineAlign align, bool left)
        {
            using var img = new ApiImage(300, 120, Blue);
            Annotator.Draw(img, new[] { lines with { Align = align } });
            int count = 0;
            for (int y = (int)(ly + lh / 2); y < ly + lh; y++)
                for (int x = left ? (int)lx : (int)(lx + lw * 0.75); x < (left ? lx + lw * 0.25 : lx + lw); x++)
                    if (img[x, y] != Blue) count++;
            return count;
        }
        check(InkAt(TextLineAlign.Left, left: true) > 0 && InkAt(TextLineAlign.Left, left: false) == 0
            && InkAt(TextLineAlign.Right, left: false) > 0 && InkAt(TextLineAlign.Right, left: true) == 0
            && InkAt(TextLineAlign.Center, left: true) == 0 && InkAt(TextLineAlign.Center, left: false) == 0
            && (lines with { Align = TextLineAlign.Left }).Body == lines.Body, "文字: 行を 左 / 中央 / 右 にそろえられる（本体の大きさは変わらない）");
        var thick = boxed with { Thickness = 12 };
        using (var img = new ApiImage(200, 120, Blue))
        {
            Annotator.Draw(img, new[] { thick with { TextColor = new Px(0, 128, 0) } });
            var (kx, ky, kw, kh) = thick.Body;
            int covered = 0; // 縁の内側にある、縁の色の画素（文字に被った縁）
            for (int y = (int)ky + 13; y < ky + kh - 13; y++)
                for (int x = (int)kx + 13; x < kx + kw - 13; x++)
                    if (img[x, y] == Red) covered++;
            check(kw == ow + 20 && kh == oh + 20 && covered == 0 && img[(int)kx + 6, (int)(ky + kh / 2)] == Red && img[(int)kx - 2, (int)(ky + kh / 2)] == Blue,
                "文字: 縁を太くすると本体が外へ広がる（文字には被らない）");
        }
        // 本体の大きさは文字と別に決められる（文字が収まる大きさより小さくはならない）
        var roomy = boxed with { BoxWidth = 150, BoxHeight = 60 };
        check(roomy.Body is { Width: 150, Height: 60 } && (boxed with { BoxWidth = 5, BoxHeight = 5 }).Body == boxed.Body && roomy.MinBody == (ow, oh)
            && roomy.Scale(0.5).Body is { Width: 75, Height: 30 }, "文字: 本体の大きさを文字と別に決められる（文字より小さくはならない）");
        int InkIn(TextLineAlign align, double from, double to)
        {
            using var img = new ApiImage(200, 120, Blue);
            Annotator.Draw(img, new[] { roomy with { Align = align, TextColor = new Px(0, 128, 0) } });
            int count = 0;
            for (int y = (int)oy + 4; y < oy + 56; y++)
                for (int x = (int)(ox + from); x < ox + to; x++)
                    if (img[x, y] != White) count++;
            return count;
        }
        check(InkIn(TextLineAlign.Left, 4, 50) > 0 && InkIn(TextLineAlign.Left, 75, 146) == 0 && InkIn(TextLineAlign.Right, 100, 146) > 0 && InkIn(TextLineAlign.Right, 4, 75) == 0
            && InkIn(TextLineAlign.Center, 4, 40) == 0 && InkIn(TextLineAlign.Center, 110, 146) == 0 && InkIn(TextLineAlign.Center, 50, 100) > 0,
            "文字: 本体が文字より広ければ、左 / 中央 / 右 に寄せる");
        var balloon = boxed with { Background = TextBackground.Balloon, X1 = ox + ow / 2, Y1 = oy + oh + 30 };
        using (var img = new ApiImage(200, 120, Blue))
        {
            Annotator.Draw(img, new[] { balloon });
            int tipX = (int)(ox + ow / 2), bottom = (int)(oy + oh);
            check(img[tipX, bottom + 10] == White && img[tipX, bottom + 34] == Blue && img[tipX + 20, bottom + 10] == Blue,
                "吹き出し: 本体から (X1, Y1) へ向かうしっぽを付ける");
        }
        using (var img = new ApiImage(200, 120, Blue))
        {
            Annotator.Draw(img, new[] { boxed with { Background = TextBackground.Balloon, X1 = ox + 5, Y1 = oy + 5 } });
            check(img[(int)(ox + ow / 2), (int)(oy + oh) + 6] == Blue, "吹き出し: しっぽの先が本体の中なら、しっぽは描かない");
        }
        var movedBalloon = balloon.MoveBody(5, 7);
        check(movedBalloon is { X0: 25, Y0: 27 } && movedBalloon.X1 == balloon.X1 && movedBalloon.Y1 == balloon.Y1 && movedBalloon.Bounds.Bottom == balloon.Y1,
            "吹き出し: 本体を動かしても、しっぽの先は指している所に残る");
        check(balloon.Distance(ox + ow / 2, oy + oh + 10) < 0 && balloon.Distance(ox + ow / 2, oy + oh / 2) < 0 && balloon.Distance(ox - 20, oy) > 10,
            "吹き出し: 本体としっぽの上は距離が負（クリックで選ぶ判定用）");
        var number = new Annotation(AnnotationKind.Number, 100, 20, 0, 0, Red, 2, 0, 4, false) { Text = "3", FontSize = 20 };
        using (var img = new ApiImage(200, 120, Blue))
        {
            Annotator.Draw(img, new[] { number });
            var (nx, ny, nw, nh) = number.Body;
            int digit = 0; // 丸の中の、丸の色でない画素（数字）
            for (int y = (int)ny + 4; y < ny + nh - 4; y++)
                for (int x = (int)nx + 4; x < nx + nw - 4; x++)
                    if (img[x, y] != Red) digit++;
            check(nw == nh && img[(int)(nx + nw / 2), (int)ny + 2] == Red && img[(int)nx + 1, (int)ny + 1] == Blue && digit > 10,
                "番号: 色で塗った丸の中に数字を描く");
            check((number with { Text = "123" }).Body.Width > nw, "番号: 桁が増えたら丸を大きくする");
        }
        var halfLabel = boxed.Scale(0.5);
        check(halfLabel.FontSize == 10 && Math.Abs(halfLabel.Body.Width - ow / 2) < 0.001 && Math.Abs(halfLabel.Body.Height - oh / 2) < 0.001,
            "文字: 縮小した画像には文字の大きさも本体も同じ倍率で描く");
        check((label with { Text = "AB\nCD" }).Body.Height > label.Body.Height * 1.9 && Annotator.DefaultFontSize(4000, 3000) == 100 && Annotator.DefaultFontSize(200, 100) == 14,
            "文字: 改行で行が増える。大きさの初めの値は長い辺に対する割合（最小 14px）");

        var halfFrame = frame.Scale(0.5);
        check(halfFrame is { X0: 10, Y0: 10, X1: 40, Y1: 30, Thickness: 2 }, "枠・矢印: 縮小した画像には位置も太さも同じ倍率で描く");
        check(frame.Distance(20, 40) < 0 && frame.Distance(50, 40) > 10 && arrow.Distance(50, 40) < 0 && arrow.Distance(50, 60) > 10,
            "枠・矢印: 線の上は距離が負、枠の中や離れた所は正（クリックで選ぶ判定用）");
        check(Annotator.DefaultThickness(4000, 3000) == 20 && Annotator.DefaultThickness(100, 100) == 2, "枠・矢印: 太さの初めの値は長い辺に対する割合（最小 2px）");
        string markOut = Annotator.OutputPathFor(P("mask.png"), dir);
        check(markOut == P("mask_mark.png"), "枠・矢印: 保存先の名前は _mark");
        using (var whole = ImageLoader.Load(P("mask.png")))
        {
            var before = TestImage.FromApi(whole)[5, 5];
            Annotator.SaveAnnotated(whole, new[] { new Annotation(AnnotationKind.Frame, 2, 2, 20, 20, Blue, 4, 0, 4, true) }, P("mask.png"), markOut);
            check(TestImage.FromApi(whole)[2, 10] == before, "枠・矢印: 保存しても表示中の画像は変えない");
        }
        {
            var img = TestImage.Load(markOut);
            check(img.Width == 60 && img[2, 10] == Px.Blue, "枠・矢印: 別の名前で保存できる");
        }
        refused = false;
        using (var gif = ImageLoader.Load(P("over.gif")))
        {
            try { Annotator.SaveAnnotated(gif, new[] { frame }, P("over.gif"), P("over.gif")); }
            catch (NotSupportedException) { refused = true; }
        }
        check(refused && new FileInfo(P("over.gif")).Length == gifSize, "枠・矢印: アニメーションは上書きしない（元のまま）");

        // ---- 連結 ----
        using (var a = new ApiImage(100, 50, Red))
        using (var b = new ApiImage(40, 100, Blue))
        {
            var imgs = new SKBitmap[] { a, b };
            using (var r = Combiner.Combine(imgs, new CombineOptions { Spacing = 10, Padding = 5 }))
                check(r.Width == 100 + 40 + 10 + 10 && r.Height == 100 + 10 && Near(TestImage.FromApi(r)[0, 0], new Px(255, 255, 255)) && Near(TestImage.FromApi(r)[5, 5], Red),
                    $"連結: 横・そのまま・間隔と余白（{r.Width}x{r.Height}）");
            using (var r = Combiner.Combine(imgs, new CombineOptions { Normalize = CombineNormalize.Min }))
                check(r.Width == 100 + 20 && r.Height == 50, $"連結: 横・高さを小さい方に（{r.Width}x{r.Height}）");
            using (var r = Combiner.Combine(imgs, new CombineOptions { Layout = CombineLayout.Vertical, Normalize = CombineNormalize.Fixed, TargetPx = 200 }))
                check(r.Width == 200 && r.Height == 100 + 500, $"連結: 縦・幅を指定 px に（{r.Width}x{r.Height}）");
            using (var r = Combiner.Combine(new SKBitmap[] { a, b, a }, new CombineOptions { Layout = CombineLayout.Grid, Columns = 2, Transparent = true }))
                check(r.Width == 200 && r.Height == 200 && TestImage.FromApi(r)[199, 199] == Px.Transparent, $"連結: グリッド 2 列・透明（{r.Width}x{r.Height}）");
            using (var r = Combiner.Combine(imgs, new CombineOptions { Layout = CombineLayout.Grid, Columns = 5 }))
                check(r.Width == 200, "連結: 列の数が枚数より多ければ枚数に合わせる");
            var green = new Px(0, 255, 0);
            using (var r = Combiner.Combine(imgs, new CombineOptions { Spacing = 10, Padding = 5, LineWidth = 4, LineColor = "#00ff00" }))
            {
                var img = TestImage.FromApi(r);
                // 1 枚目の右端は x=104、間隔 10 の半分を空けて x=110〜113 に線、さらに 5 空けて x=119 から 2 枚目
                check(r.Width == 100 + 40 + 10 + 4 + 10 && img[111, 5] == green && img[111, 104] == green && img[109, 5] != green && img[114, 5] != green
                      && img[111, 2] != green && Near(img[104, 5], Red) && Near(img[119, 5], Blue),
                    $"連結: 横・境目に線（間隔の真ん中、余白には引かない）（{r.Width}x{r.Height}）");
            }
            using (var r = Combiner.Combine(imgs, new CombineOptions { Layout = CombineLayout.Vertical, LineWidth = 3, LineColor = "#00ff00" }))
            {
                var img = TestImage.FromApi(r);
                check(r.Height == 50 + 3 + 100 && img[0, 50] == green && img[99, 52] == green && Near(img[0, 49], Red) && Near(img[0, 53], Blue),
                    $"連結: 縦・間隔 0 でも線の幅ぶん空けて引く（{r.Width}x{r.Height}）");
            }
            using (var r = Combiner.Combine(new SKBitmap[] { a, b, a }, new CombineOptions { Layout = CombineLayout.Grid, Columns = 2, LineWidth = 2, LineColor = "#00ff00" }))
            {
                var img = TestImage.FromApi(r);
                check(r.Width == 202 && r.Height == 202 && img[100, 0] == green && img[101, 201] == green && img[0, 100] == green && img[201, 101] == green,
                    $"連結: グリッド・列と行の境目に線（{r.Width}x{r.Height}）");
            }
            using (var r = Combiner.CombineBounded(imgs, new CombineOptions { LineWidth = 1, LineColor = "#00ff00" }.Scaled(0.1), 20))
            {
                var img = TestImage.FromApi(r);
                bool found = false;
                for (int x = 0; x < r.Width; x++) found |= img[x, 0] == green;
                check(found, "連結: 縮めたプレビューでも線が消えない");
            }
        }
        bool badColor = false;
        try { Combiner.ParseColor("#12345g", false); } catch (ArgumentException) { badColor = true; }
        check(Combiner.ParseColor("#f00", false) == Red && badColor, "連結: 背景色の解釈");

        // プレビュー（縮小して組む）と原寸の結果の大きさがほぼ同じ
        string c1 = P("c1.png"), c2 = P("c2.png");
        new TestImage(3000, 2000, Px.Red).Save(c1);
        new TestImage(1000, 1500, Px.Blue).Save(c2);
        var co = new CombineOptions { Normalize = CombineNormalize.Max, Spacing = 30, Padding = 60 };
        var (pre, scale) = Combiner.LoadForPreview(new[] { c1, c2 }, 1200, long.MaxValue);
        try
        {
            using var preview = Combiner.Combine(pre, co.Scaled(scale));
            var size = Combiner.CombineFiles(new[] { c1, c2 }, co, P("combined.png"));
            check(scale == 0.4 && size == (3000 + 1333 + 30 + 120, 2000 + 120)
                  && Math.Abs(preview.Width / scale - size.Width) < 10 && Math.Abs(preview.Height / scale - size.Height) < 10,
                $"連結: プレビュー（{preview.Width}x{preview.Height}、×{scale}）と原寸（{size.Width}x{size.Height}）が合う");
            using var bounded = Combiner.CombineBounded(pre, co.Scaled(scale), 600);
            check(bounded.Width == 600 && Math.Abs(bounded.Height - preview.Height * 600.0 / preview.Width) <= 1,
                $"連結: プレビューは長辺の上限の大きさで描く（{bounded.Width}x{bounded.Height}）");
        }
        finally
        {
            foreach (var im in pre) im.Dispose();
        }

        // 保存の前に、画像を読まずに仕上がりの大きさを計算できる（プレビューの計算を待たない）
        var measured = Combiner.MeasureFiles(new[] { c1, c2 }, co);
        check(measured == new SKSizeI(3000 + 1333 + 30 + 120, 2000 + 120), $"連結: ヘッダーだけから仕上がりの大きさを計算（{measured}）");
        check(Combiner.MeasureFiles(new[] { c1, P("broken.png") }, co) == null, "連結: 大きさの分からない画像があれば計算しない");

        // 形式の上限を超えるなら、大きなキャンバスを作る前にやめる（WEBP は 16383px まで）
        bool rejected = false;
        try { Combiner.CombineFiles(new[] { c1, c1, c1, c1, c1, c1 }, new CombineOptions(), P("wide_combined.webp")); }
        catch (NotSupportedException) { rejected = true; }
        check(rejected && !File.Exists(P("wide_combined.webp")), "連結: 仕上がり 18000px の WEBP は保存前にエラー");

        // 画素数の合計の上限: 3000x2000 + 1000x1500 = 7.5M 画素を 0.75M 画素までに → 比率 √0.1
        (pre, scale) = Combiner.LoadForPreview(new[] { c1, c2 }, 1200, 750_000);
        try
        {
            check(Math.Abs(scale - Math.Sqrt(0.1)) < 1e-9 && pre.Sum(im => (long)im.Width * im.Height) <= 760_000,
                $"連結: プレビュー用に読む画素数の合計に上限（×{scale:0.###}）");
        }
        finally
        {
            foreach (var im in pre) im.Dispose();
        }

        // 何百枚並べても、プレビューのキャンバスは上限の大きさ（原寸なら 60000 x 200 になる並び）
        var many = Enumerable.Range(0, 300).Select(_ => new ApiImage(200, 200, Red)).ToList();
        try
        {
            var layout = Combiner.Layout(many.Select(im => new SKSizeI(im.Width, im.Height)).ToList(), new CombineOptions());
            using var bounded = Combiner.CombineBounded(many.Select(im => im.Bitmap).ToList(), new CombineOptions(), 2400);
            check(layout.Canvas == new SKSizeI(60000, 200) && bounded.Width == 2400 && bounded.Height == 8,
                $"連結: 300 枚の横並び（原寸 {layout.Canvas.Width}x{layout.Canvas.Height}）もプレビューは {bounded.Width}x{bounded.Height} で描く");
        }
        finally
        {
            foreach (var im in many) im.Dispose();
        }

        // ---- 出力先の外に書かない・メタデータを残せない形式 ----
        plan = Converter.Plan(new[] { P("b.png") }, new ConvertOptions { Suffix = @"\..\..\evil" });
        check(plan[0].Status == ConvertStatus.Error, "計画: 末尾に \\ や .. を含む名前はエラー（出力先の外に書かない）");
        plan = Converter.Plan(new[] { P("b.png") }, new ConvertOptions { ReplaceSearch = "b", ReplaceWith = @"sub\b" });
        check(plan[0].Status == ConvertStatus.Error, "計画: 置換で \\ を含む名前はエラー（勝手にフォルダを作らない）");
        plan = Converter.Plan(new[] { P("b.png") }, new ConvertOptions { SubfolderName = @"..\x" });
        check(plan[0].Status == ConvertStatus.Error, "計画: 中のフォルダの名前に \\ や .. はエラー");
        plan = Converter.Plan(new[] { P("x.heic"), P("clear.png") }, new ConvertOptions { StripMetadata = false });
        check(plan[0].Status == ConvertStatus.Ok && plan[0].Note?.Contains("メタデータ") == true && plan[1].Note == null,
            "計画: メタデータを残す設定でも HEIC などは残せないと示す");

        // ---- 前回の設定の保存 ----
        var store = new SettingsStore(P("settings.json"));
        store.Save(new AppSettings { Resize = new ConvertOptions { LongEdge = 777, Format = OutputFormat.Webp, OutputMode = OutputFolderMode.Custom, CustomFolder = @"D:\x" },
            Combine = new CombineOptions { Layout = CombineLayout.Grid, Columns = 3 } });
        var loaded = store.Load();
        check(loaded.Resize == new ConvertOptions { LongEdge = 777, Format = OutputFormat.Webp, OutputMode = OutputFolderMode.Custom, CustomFolder = @"D:\x" }
              && loaded.Combine?.Columns == 3, "リサイズ・連結の設定を保存して読み戻せる");

        // ---- 別の名前で保存: 保存先を決めた後に同じ名前のファイルができても、そのファイルは置き換えない ----
        new TestImage(40, 20, Px.Red).Save(P("late.png"));
        var region = new[] { MaskRegion.Rect(0, 0, 10, 10) };
        var mark = new[] { new Annotation(AnnotationKind.Frame, 2, 2, 20, 18, Blue, 2, 0, 4, false) };
        using (var whole = TestImage.Load(P("late.png")).ToApi())
        {
            var saves = new (string Name, string Decided, Func<string, string> Save)[]
            {
                ("切り抜き", Cropper.OutputPathFor(P("late.png"), dir), d => Cropper.SaveCrop(whole, new SKRectI(0, 0, 10, 10), P("late.png"), d)),
                ("切り抜き（中央・一括）", P("late_center.png"), d => Cropper.CropCenter(P("late.png"), 1.0, d)),
                ("切り抜き（引き継ぎ・一括）", P("late_carried.png"), d => Cropper.CropCarried(P("late.png"), (0, 0, 20, 10), 40, 20, d)),
                ("モザイク", Masker.OutputPathFor(P("late.png"), dir, MaskEffect.Mosaic), d => Masker.SaveMasked(whole, region, MaskEffect.Mosaic, 5, P("late.png"), d)),
                ("モザイク（一括）", P("late_all.png"), d => Masker.MaskCarried(P("late.png"), region, 40, 20, MaskEffect.Fill, 5, d)),
                ("枠・矢印", Annotator.OutputPathFor(P("late.png"), dir), d => Annotator.SaveAnnotated(whole, mark, P("late.png"), d)),
            };
            foreach (var (name, decided, save) in saves)
            {
                File.WriteAllText(decided, "other"); // 保存先を決めた後に、ほかの処理が同じ名前で作った
                string actual = save(decided);
                check(File.ReadAllText(decided) == "other" && actual != decided && Path.GetDirectoryName(actual) == dir && TestImage.SizeOf(actual).Width > 0,
                    $"{name}: 決めた保存先に後からできたファイルは置き換えず、別の名前（{Path.GetFileName(actual)}）で保存する");
            }
        }
        check(!Directory.GetFiles(dir, "*.tmp").Any(), "別の名前で保存し直したときも一時ファイルが残らない");
        using (var fresh = new ApiImage(8, 8, Blue))
        {
            string savedFirst = ImageSaver.SaveNew(fresh, P("fresh.png")), savedAgain = ImageSaver.SaveNew(fresh, P("fresh.png"));
            check(savedFirst == P("fresh.png") && savedAgain == P("fresh (2).png"), "新しいファイルとして保存: 空いていればその名前、無ければ (2)…");
        }

        // ---- 一括処理の進め方（リサイズ・まとめて補正・回転で共通）: 打ち切り・進み具合・数え方 ----
        Directory.CreateDirectory(P("batch"));
        string B(string name) => Path.Combine(P("batch"), name);
        foreach (var name in new[] { "1.png", "2.png", "3.png" }) new TestImage(40, 20, Px.Red).Save(B(name));
        Directory.CreateDirectory(B("resized"));
        File.WriteAllText(Path.Combine(B("resized"), "1.png"), "old"); // 計画の時点で同名がある → 飛ばす
        File.WriteAllText(B("4.png"), "画像ではない");                    // 読めない → 失敗
        var batchOptions = new ConvertOptions();
        var batchPlan = Converter.Plan(new[] { B("1.png"), B("2.png"), B("3.png"), B("4.png") }, batchOptions);
        using (var stop = new CancellationTokenSource())
        {
            var seen = new List<ConvertProgress>();
            var progress = new SyncProgress(p => { seen.Add(p); if (p.Done == 1) stop.Cancel(); }); // 2 枚目（3.png）を始めた所で打ち切る
            var stopped = Converter.Run(batchPlan, batchOptions, progress, stop.Token);
            check(stopped.Canceled && stopped.Converted == 2 && stopped.Skipped == 1 && stopped.Errors.Count == 0,
                $"一括: 打ち切ると、始めていた 1 枚は済ませて、次の 1 枚の前で止まる（済み {stopped.Converted}・飛ばした {stopped.Skipped}）");
            check(seen.Select(p => (p.Done, p.Total, p.Name)).SequenceEqual(new[] { (0, 3, "2.png"), (1, 3, "3.png") }),
                "一括: 進み具合は 1 枚ごとに始める前に知らせる（飛ばすものは数に入れない。打ち切ったら最後の知らせは出さない）");
        }
        {
            var seen = new List<ConvertProgress>();
            var all = Converter.Run(Converter.Plan(new[] { B("1.png"), B("2.png"), B("3.png"), B("4.png") }, batchOptions), batchOptions, new SyncProgress(seen.Add));
            check(!all.Canceled && all.Converted == 0 && all.Skipped == 3 && all.Errors.Count == 1 && all.Errors[0].StartsWith("4.png: "),
                $"一括: 済み・飛ばした・失敗を数える（済み {all.Converted}・飛ばした {all.Skipped}・失敗 {all.Errors.Count}）");
            check(seen.SequenceEqual(new ConvertProgress[] { new(0, 1, "4.png"), new(1, 1, "") }), "一括: 終わったら「全部済み」を知らせる");
        }

        // ---- 画像ごとに覚える編集（モザイクの範囲・枠や矢印）: 上書きした分は戻ってきても残さない ----
        var edits = new PendingEdits<string>();
        edits.Recall(0);
        edits.Current.Add("A の範囲");
        edits.Remember(0); // 保存せずに次の画像へ
        edits.Recall(1);
        check(edits.Current.Count == 0, "編集: 別の画像へ移ると、その画像の分（無ければ空）になる");
        edits.Remember(1);
        edits.Recall(0);
        check(edits.Current.SequenceEqual(new[] { "A の範囲" }), "編集: 保存していない（保存に失敗した）範囲は、戻ってきても残っている");
        edits.Discard(0);  // 上書きして次へ: ダイアログは上書きできたら捨ててから、今の編集を覚えて次の画像へ移る
        edits.Remember(0);
        edits.Recall(1);
        edits.Remember(1);
        edits.Recall(0);
        check(edits.Current.Count == 0, "編集: 上書きした画像に戻っても、かけ終えた範囲は残っていない（二重にかけない）");
        edits.Current.Add("A のやり直し");
        edits.Remember(0);
        edits.Set(new() { "引き継いだ範囲" });
        edits.Recall(0);
        check(edits.Current.SequenceEqual(new[] { "A のやり直し" }), "編集: 引き継いだ範囲に置き換えても、覚えている分は変わらない");
        edits.DiscardAll();
        edits.Recall(0);
        check(edits.Current.Count == 0, "編集: 全部に上書きしたら、覚えていた分をすべて捨てる");
    }

    /// <summary>知らせをその場で受ける（Progress&lt;T&gt; は後から別スレッドで届くので、順番を確かめられない）</summary>
    sealed class SyncProgress(Action<ConvertProgress> report) : IProgress<ConvertProgress>
    {
        public void Report(ConvertProgress value) => report(value);
    }

    /// <summary>左半分が赤、右半分が青の画像</summary>
    static TestImage SplitImage(int w, int h) => new TestImage(w, h, Px.Blue).Fill(Px.Red, 0, 0, w / 2, h);

    static bool Near(Px a, Px b) => Math.Abs(a.R - b.R) < 40 && Math.Abs(a.G - b.G) < 40 && Math.Abs(a.B - b.B) < 40;
}
