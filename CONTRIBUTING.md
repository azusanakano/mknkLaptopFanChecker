# コントリビューション

全行レビューを実施する際は[コードレビューとリファクタリングの手順](docs/code-review.md)を参照してください。対象の列挙、全体の再評価、動作確認、記録用のひな型をまとめています。

IssueやPull Requestでは、Windows 10/11の版、PC機種、CPU、再現手順、期待結果、実際の結果を記載してください。シリアル番号、ユーザー名、保存先などの個人情報は削除してください。

変更時は次を確認してください。

1. `Build-Windows.ps1` で検査GUIをビルドできること
2. `native-launcher-source/Build-NativeLauncher.ps1` でx64ランチャーをビルドできること
3. `dotnet run --project tests/EvaluatorTests.csproj -c Release` が成功すること
4. ランチャーが `libc++.dll` と `libunwind.dll` に依存しないこと
5. 92℃の保護停止、監視専用起動、ゆりちゃんアイコンを損なわないこと
6. `./tests/Run-PortableTests.ps1` で単体EXEのデモ起動、実行用ファイルと資料の一致、一時展開先の削除を確認すること。`./tests/Run-PackagingTests.ps1` で同じ版の古い内蔵ファイルを拒否し、個人設定を別のビルド先にコピーしないことを確認すること

ランチャーは `native-launcher-source/portable-files.inc` のファイルを取り込みます。依存物を追加・削除した場合はこの一覧も更新してください。説明書だけの変更でも、配布前にランチャーを再ビルドします。

## バージョン更新

アプリの変更を届けるたびに、PowerShell 7 で `./Update-Version.ps1` を1回実行します。指定がなければパッチ番号が1つ上がります。明示する場合は `-Version` で新しい番号を指定します。同じ変更の再ビルドでは番号を維持します。

リリースノートの先頭に変更内容を記載し、GUIとランチャーを再ビルドして `./Package-Release.ps1` を実行します。`./tests/Run-VersionTests.ps1 -BaseCommit (git rev-parse HEAD)` で、コミット前に現在のHEADに対する更新と番号の一致を確認できます。
