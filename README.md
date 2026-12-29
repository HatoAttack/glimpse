<img src="docs/images/glimpse-icon.png" width="96" alt="">

# Glimpse

サムネイル一覧で画像を眺めながら、選んだ画像（複数可）をそのままリサイズ・形式変換・切り抜き・連結できる Windows 用の画像ビューアです。

[image-sizechange](https://github.com/HatoAttack/image-sizechange) の後継として開発しています。

## 特長

- **軽い**: 見えている分のサムネイルだけを作り、エクスプローラーのサムネイルキャッシュも使います。1500 枚のフォルダを端までスクロールしてもメモリは約 150MB
- **いろいろな形式を読める**: JPG / PNG / GIF / WEBP など定番の形式に加え、Windows の拡張機能があれば HEIC / AVIF / JPEG XL / 各社 RAW も
- **一覧からそのまま編集**: 選んだ画像にリサイズ・形式変換・切り抜き・モザイク / ぼかし・連結・名前の一括変更。元の画像を壊さない保存と、実行前の確認つき
- **ファイラとしても使える**: アドレスバー・フォルダツリー・フォルダ名の一部で飛べるフォルダジャンプ（[Everything](https://www.voidtools.com/) と連携も可）、お気に入りのフォルダ、コピー / 移動 / 削除、ドラッグ＆ドロップ、今のフォルダで PowerShell を開く
- **キーボードで完結**: ほとんどの操作にショートカットがあり、アドレスバーに「>」でコマンドを検索して実行できます
- **ライト / ダーク**: システムの配色に合わせるか、ライト / ダークを選べます

## 動作環境

- Windows 10 / 11（64 ビット）
- インストールは不要です（.NET も同梱しているので別に入れる必要はありません）
- HEIC / AVIF / RAW などを見るには、Microsoft Store の拡張機能が必要です（HEIC は「HEIF 画像拡張機能」＋「HEVC ビデオ拡張機能」、AVIF は「AV1 Video Extension」、RAW は「Raw Image Extension」）

## インストール・始め方

1. [Releases](https://github.com/HatoAttack/glimpse/releases/latest) から `Glimpse.exe` をダウンロードします
2. 好きな場所に置いて起動します
3. 初めはピクチャフォルダが開きます。フォルダは Ctrl+O・フォルダのドロップ・アドレスバーで開けます

新しいバージョンが出ると、起動時にフッターと ☰ メニューのヘルプでお知らせします。クリックすると変更内容を確認して、そのまま更新できます。

設定は `%LOCALAPPDATA%\ima-ge-viewer\` に保存されます。アンインストールするときは exe とこのフォルダを削除してください。

## 使い方

| やりたいこと | 操作 |
|---|---|
| 大きく表示する | Space（押し続けると離したときに閉じる）・ダブルクリック |
| 2 枚並べて比べる | 画像を 2 枚だけ選んで Space。← → で片方を替えていく、Z で 2 枚とも 100% |
| 100% で見る（ピント・ノイズの確認） | 大きく表示中に Z を押している間（Space を押し続けて見ているときは使えない） |
| GIF / WEBP アニメ | 大きく表示すると再生。P で一時停止、, . でコマ送り、Ctrl+S で今のコマを PNG で保存 |
| 色調補正 | 大きく表示中に E。明るさ・コントラスト・彩度・色温度・レベル補正・自動補正。Ctrl+S で上書き保存、Ctrl+Shift+S で別名で保存。Ctrl+Shift+E は、1 枚なら同じパネルを開き、2 枚以上なら「まとめて補正」 |
| 選ぶ | クリック / Ctrl・Shift＋クリック / ドラッグで範囲選択 |
| チェックを付ける | ¥（付けて次へは ^）。チェックした画像を選ぶのは Ctrl+¥ |
| リサイズ・形式変換 | Ctrl+R（前回の設定のまま実行は Ctrl+Shift+R） |
| 切り抜き | Ctrl+K |
| モザイク・ぼかし | Ctrl+B（ドラッグで範囲を選ぶ。いくつでも） |
| 枠・矢印・文字 | Ctrl+D（指し示したい所に四角の枠・矢印・文字（吹き出し）・番号を描く） |
| 回転 | フッターの「回転 ▾」・右クリックメニュー（右に 90°・左に 90°・180°。上書き保存） |
| 連結（2 枚以上） | Ctrl+M |
| 外部アプリで開く | Alt+1〜9（☰ → 画像 → 外部アプリで開く →「外部アプリの登録」で好きなアプリを登録） |
| 名前の変更 | F2・選んでいる画像の名前をもう一度クリック |
| フォルダーへ移動 / コピー | Ctrl+Shift+M / Ctrl+Shift+D |
| ごみ箱へ削除 | Del |
| フォルダジャンプ | Ctrl+J でフォルダ名の一部を入力（例: `2024 旅行`） |
| お気に入りのフォルダ | フォルダツリーで右クリック →「お気に入りに追加」。Ctrl+1〜9 で開く（ツリー・☰ → 移動・アドレスバーからも） |
| タブ | Ctrl+Shift+T で新しいタブ、フォルダを Alt+ダブルクリック（または中クリック）で新しいタブに開く。Ctrl+Tab で切り替え、Ctrl+W で閉じる |
| PowerShell を開く | Ctrl+T で今のフォルダを開いた PowerShell を起動（PowerShell 7 / Windows PowerShell / Windows Terminal から選べる） |
| コマンドを探す | Ctrl+L で「>」に続けて入力 |
| 詳細情報 | Ctrl+I（撮影日時・カメラ・レンズなど） |
| 左のサイドバー | Ctrl+Shift+B で表示 / 非表示 |
| サムネイルの大きさ | Ctrl+ホイール・フッターのスライダー |
| メニュー | ☰（Alt / F10） |

画像を選ぶと、フッターが編集の操作ボタンに変わります。右クリックメニューからもおもな操作ができます（「前回の設定でリサイズ」「フォルダーへコピー」はフッター・☰・ショートカットから）。

機能と設定項目の詳しい説明は [docs/features.md](docs/features.md) にあります。

## 今後の予定

- 今のところ、決まっている大きな機能はありません

UI の設計は [docs/ui-concept.md](docs/ui-concept.md) にまとめています。

## 開発に貢献する方法

不具合の報告・要望・プルリクエストを歓迎します。

- **不具合の報告・要望**: [Issues](https://github.com/HatoAttack/glimpse/issues) に書いてください。不具合は、再現する手順・画像の形式・Windows のバージョンがあると助かります
- **プルリクエスト**: 大きな変更は先に Issue で相談してもらえると行き違いがありません

開発に必要なもの: Windows・[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

```
git clone https://github.com/HatoAttack/glimpse.git
cd glimpse
dotnet run --project src/ImageViewer.App
dotnet run --project tests/ImageViewer.Tests
```

プロジェクトの構成・コマンドの追加方法・保存データ・リリースの手順は [docs/development.md](docs/development.md) を見てください。
クラスの役割と関係・守るべき約束事（スレッド・Bitmap の Dispose・読み込みの打ち切り）・変更の種類ごとに読む場所は [docs/architecture.md](docs/architecture.md) にあります。

## ライセンス

[MIT License](LICENSE)

Glimpse.exe に含まれているソフトウェア（SkiaSharp・MetadataExtractor・.NET）のライセンス文と著作権表示は [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) にあります。アプリの ☰ → ヘルプ →「ライセンス」では、これに加えて exe に含めた版の SkiaSharp と .NET Runtime の Third-party notices も見られます。
