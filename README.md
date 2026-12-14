# SimpleBrowser

Windows向けの日本語ブラウザです。WebView2でのタブ閲覧、履歴、お気に入り、メモ、PDF保存に加え、テキスト編集と簡易Excel編集に対応しています。

## ビルド

64ビット版Windows 10・11、.NET Framework 4.8以降、Windows PowerShell 5.1を想定しています。ブラウザの実行にはWebView2 Runtimeが必要です。

1. リポジトリをダウンロードして、書き込み可能なフォルダに展開します。
2. 起動中のSimpleBrowserとExcelエディターを閉じます。
3. `ビルド開始.bat` をダブルクリックします。PowerShellからは `.\Build.ps1` でも実行できます。
4. `Build complete` が表示されたら、`bin\SimpleBrowser.exe` を起動します。

Windowsの設定でスクリプト実行が制限されている場合は、入手元と内容を確認してください。ダウンロードしたZIPにブロックが付いている場合は、信頼できるファイルに限り、ZIPのプロパティで許可してから再展開してください。組織の端末では管理者の方針に従ってください。

.NET FrameworkのC#コンパイラと同梱DLLを使用します。ビルド中のダウンロードはありません。Visual Studio、.NET SDK、NuGet、Microsoft Excelのインストールは不要です。

## 操作

- PDFボタンの右にあるペンで、表示中のローカルHTMLやMarkdownを編集できます。
- 三点メニューからテキストファイルとExcelブックの新規作成・編集ができます。
- Excelエディターは `.xlsx` 用の試作版です。複雑な書式・グラフ・関数を完全には再現できないため、重要なブックはコピーで作業してください。
- テキスト・Excelともに Ctrl+S で保存、Ctrl+Shift+S で名前を付けて保存できます。

## 構成

| パス | 用途 |
| --- | --- |
| `src/Browser/` | ブラウザ・テキストエディター |
| `src/ExcelEditor/` | Excelエディター |
| `tests/` | Excelブックの保存、再読み込み、数式、セル編集などのテスト |
| `assets/` | アプリのアイコンとマニフェスト |
| `lib/` | WebView2、ClosedXMLなどのDLL、設定、第三者ライセンス |
| `build/` | ビルド時の作業ファイルとテスト用プログラム |
| `bin/` | テスト成功後の実行ファイルと依存ファイル |

ブラウザとExcelエディターは別々にコンパイルされます。実行環境を移す場合は、新規ビルドした `bin` の中身をサブフォルダごとコピーしてください。

## 環境固有の設定

`src/Browser/Browser.cs` の `PageInteractions` と `ManualShareUri` には、特定の共有フォルダへのリンクを許可する設定があります。別環境で運用する場合は、両方の設定を確認してください。
