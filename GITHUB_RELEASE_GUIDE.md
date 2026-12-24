# GitHub登録・公開手順

このフォルダーは、ネコシステム社 CPUファンチェッカー v1.4.6 のGitHub登録用パッケージです。

## 新しいリポジトリへ登録

1. GitHubで空のリポジトリを作成します。READMEやライセンスは既に同梱しているため、作成画面では追加しません。
2. ソース一式をリポジトリ直下へ配置します。利用者向けのZIPにはEXEだけが入っています。
3. 次のコマンドを実行します。

```powershell
git init
git branch -M main
git add .
git commit -m "Initial release: NekoSystem PC Fan Checker v1.4.6"
git remote add origin https://github.com/OWNER/REPOSITORY.git
git push -u origin main
```

4. GitHubの「Actions」タブで `Windows build` が成功することを確認します。

## リリース作成

1. `v1.4.6` タグを作成してpushします。
2. Actionsの成果物 `NekoSystem-PCFanChecker-*` を取得します。
3. `mknkLaptopFanChecker.exe`、同じEXEだけを収めた `NekoSystem-PCFanChecker-1.4.6-win64.zip`、ZIPのSHA-256をGitHub Releaseへ添付します。

```powershell
git tag v1.4.6
git push origin v1.4.6
```

## ビルド構成

- `Build-Windows.ps1`: Windows Forms検査GUIをビルド
- `native-launcher-source/Build-NativeLauncher.ps1` でビルド済みGUI、依存物、説明書を内蔵した64bit Win32起動EXEを `/MT` で静的リンク
- `tests/Run-PortableTests.ps1` で単体起動、内蔵ファイルの一致、終了時の削除を検証
- `tests/Run-PackagingTests.ps1` で同一バージョンの差し替え漏れと設定ファイルの混入を検証
- `tests/EvaluatorTests.csproj`: 判定・発熱監視・自動起動・レポートのテスト
- `Package-Release.ps1`: 利用者向けZIPとSHA-256一覧を生成
- `.github/workflows/build.yml`: 上記をWindows Server 2022で自動実行

公開前に、リポジトリの説明、連絡先、GitHubのSecurity policyを運用方針に合わせて更新してください。
