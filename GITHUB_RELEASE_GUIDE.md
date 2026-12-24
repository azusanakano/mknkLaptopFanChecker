# GitHub登録・公開手順

このフォルダーは、ネコシステム社 CPUファンチェッカー v1.4.7 のGitHub登録用パッケージです。

## 新しいリポジトリへ登録

1. GitHubで空のリポジトリを作成します。READMEやライセンスは既に同梱しているため、作成画面では追加しません。
2. ソース一式をリポジトリ直下へ配置します。利用者向けのZIPにはEXEだけが入っています。
3. 次のコマンドを実行します。

```powershell
git init
git branch -M main
git add .
git commit -m "Initial release: NekoSystem PC Fan Checker v1.4.7"
git remote add origin https://github.com/OWNER/REPOSITORY.git
git push -u origin main
```

4. GitHubの「Actions」タブで `Windows build` が成功することを確認します。

## リリース作成

1. `v1.4.7` タグを作成してpushします。
2. Actionsの成果物 `NekoSystem-PCFanChecker-*` を取得します。
3. `mknkLaptopFanChecker.exe`、同じEXEだけを収めた `NekoSystem-PCFanChecker-1.4.7-win64.zip`、ZIPのSHA-256をGitHub Releaseへ添付します。EXEの名前は固定です。ZIPもポータブル版専用です。
4. `azusanakano/mknkLaptopFanChecker` で正式版として公開し、最新リリースに設定します。下書き、プレリリース、Actionsの成果物だけの状態では配信されません。
5. [最新リリースのAPI](https://api.github.com/repos/azusanakano/mknkLaptopFanChecker/releases/latest) で `tag_name` がEXEと同じ `vX.Y.Z`、対象EXEが1件、`state` が `uploaded` であることを確認します。EXEの `digest` と `size` は配布元のEXEのSHA-256とバイト数に合わせます。照合には `Get-FileHash -Algorithm SHA256` を使用します。既に公開した版の差し替え時も、版番号を上げます。

```powershell
git tag v1.4.7
git push origin v1.4.7
```

## ビルド構成

- `Build-Windows.ps1` から内部GUIとx64ランチャーを一括ビルドし、配布先には単体EXEだけを出力
- `tests/Run-PortableTests.ps1` で単体起動、内蔵ファイルの一致、終了時の削除を検証
- `tests/Run-PackagingTests.ps1` で差し替え漏れ、設定ファイルの混入、模擬リリースの取得、実際のEXEの更新と再起動を検証
- `tests/EvaluatorTests.csproj`: 判定・発熱監視・自動起動・レポートのテスト
- `Package-Release.ps1`: 利用者向けZIPとSHA-256一覧を生成
- `.github/workflows/build.yml`: 上記をWindows Server 2022で自動実行

公開前に、リポジトリの説明、連絡先、GitHubのSecurity policyを運用方針に合わせて更新してください。
