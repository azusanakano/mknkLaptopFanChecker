# CPUファンチェッカー v1.4.0 コードレビュー

2026年12月18日。基準は `47ee6a7` に最前面表示の右クリック変更を加えた作業ツリー。変更前の自作ソース、テスト、ビルドと起動設定の44ファイル、空行を含む6,448行を対象とした。行番号は変更前のものを示す。外部ライブラリ、ドライバー、第三者のソースアーカイブ、画像、生成物の内部実装は対象外。実行ファイルはビルド、依存先、バージョンと配布内容を別途確認した。

## 再現した問題と修正

| 変更前の箇所 | 確認した現象 | v1.4.0 の対応 |
|---|---|---|
| MainForm.cs 559–609、897–908 | ログオン直後の最初の測定で高温警告を表示しても、後からトレイ収納が実行される | 起動画面を先に確定。警告が出た場合は起動通知で上書きしない |
| MainForm.cs 612–645、947–981 | センサーが例外または null を返すと、通常画面だけ前回の温度や「監視中」が残る | 共通の表示更新で、通常・最前面の値を消して監視不可を表示 |
| MainForm.cs 759–874 | 92℃で終了後、次の設定を80℃に下げて排気確認を変更すると、記録済みの84℃を高温停止として再判定する | 検査ごとに条件とサンプルを保持。再判定で読み直すのは人による観察項目 |
| MainForm.cs 781–851、HardwareReader.cs 453–549 | デモの温度は模擬値なのに実CPUの負荷ワーカーを起動する経路がある | デモは工程と表示の再現に限定。実機の負荷処理には独立した時間上限を維持 |
| Evaluator.cs 90–114 | 待機中の回転数が不明でも0 RPMからの増速として正常となり得る | 未取得と実測0 RPMを区別。増速を立証できない場合も、温度応答の証拠は独立して評価 |
| HeatMonitoring.cs 68–169、192–320 | 非有限の設定値で温度入力や警告条件が壊れる。欠測の中の1点だけで低負荷高温が成立する | 不正な値だけを無視し、温度と負荷が揃うサンプルで観測期間を確認 |
| HeatMonitoring.cs 369–411、582–605 | 標準出力の読み取りが先に待機し、10秒の終了待ちに到達しない | 2つの出力を同時に読み、終了と読み取りを同じ制限時間内に収める。登録前にコマンド長を確認 |
| ReportWriter.cs 14–49 | 同一秒の再保存で上書きする。固定名の書き込み確認ファイルを使う | 名前が重なる場合だけ連番を付け、新規作成で出力。書き込み確認は専用の一時ファイルを使う |
| Package-Release.ps1 20–34 | 検査機で生成したレポートやログまでZIPに入る | runtime直下の実行ファイルと依存ファイルを選択。想定外の出力先や版の不一致も検出 |

## ファイル単位の確認と全体の見直し

最初に各行の入力、例外処理、状態更新と解放処理を読み、次に「取得から表示」「検査開始から再判定・保存」「ログオンからトレイ復帰」「ビルドから配布」の順でファイルをまたいで確認した。処理をまとめる前に、同じ見た目でも条件が異なる箇所を確認した。特に、利用者が最前面表示を解除する操作では通常画面を記憶し、警告が一時的に通常画面を開いた場合は元の表示設定を保持する。

| 対象ファイル（変更前） | 確認内容と判断 |
|---|---|
| src/Program.cs、AppInfo.cs、MainForm.cs、MainForm.MetricOverlay.cs | 多重起動、設定復元、トレイ、右クリック、終了とバージョン。画面配置を MainForm.Layout.cs、検査操作を MainForm.FanTest.cs に分離 |
| src/Models.cs、Evaluator.cs、StressRunner.cs、PowerMetrics.cs | 工程境界、制限値、負荷の中止と判定優先順。FanTestSession.cs に測定条件を集約。時刻の変更で工程が飛ばないよう経過時間を計測 |
| src/HardwareReader.cs、CoolingSensorSelection.cs、CpuClockMetrics.cs、CpuTopologyReader.cs | 複数CPU、同一ファンの追跡、WMI結果の解放。センサーの識別方法を共通化し、DemoSensorReader.cs を分離 |
| src/IntelPl1Reader.cs、WindowsPowerModeMonitor.cs、SensorDriverManager.cs、SensorDiagnostics.cs | 対象CPU、読み取り範囲、ハッシュ照合、通知登録解除、導入確認と取得不能時の案内。対応機種やドライバー操作は維持 |
| src/HeatMonitoring.cs、ReportWriter.cs、TelemetryChart.cs | AppSettings.cs と StartupTaskManager.cs を分離。警告の優先順と抑制、CSVの引用符処理、欠測時のグラフを確認。描画時のリスト再コピーを削減 |
| src/MainForm.SmartBoost.cs、SmartBoostPolicy.cs、MemoryBoost.cs、MemoryPressureMonitor.cs | 完了処理と次回の開始を分離。テスト中の待機、ユーザー・セッションの除外条件、キャンセル、通知ハンドルを確認 |
| native-launcher-source/launcher.cpp、launcher.manifest、launcher.rc、Build-NativeLauncher.ps1 | 起動引数、エラー時の戻り値、非昇格ランチャー、アイコン、x64ビルドとDLL依存を確認 |
| App.config、runtime/mknkLaptopFanChecker.exe.config、app.manifest、mknkLaptopFanChecker.csproj | ランタイム、バインド設定、権限、DPI対応。プロジェクトとビルドスクリプトのコンパイル対象を src 直下に統一 |
| Build-Windows.ps1、Package-Release.ps1、.github/workflows/build.yml | ビルド・配布順、版の整合、同梱対象。Update-Version.ps1 と tests/Run-VersionTests.ps1 を追加 |
| tests/Program.cs、CoolingCompatibilityTests.cs、SmartBoostTests.cs、EvaluatorTests.csproj、Run-Tests.ps1 | 既存の判定、電力、監視、互換性、設定の境界値を確認。FanTestSessionTests.cs で各工程境界・センサー喪失・中断を検査 |
| tests/MemoryBoostWindowsTests.cs、MemoryPressureWindowsTests.cs、Run-MemoryBoostWindowsTests.ps1、Run-MemoryPressureWindowsTests.ps1、Run-MetricOverlayWindowsTests.ps1 | 対象プロセスの限定、通知の解放、全カードの右クリックを確認。右クリックのテストもCIへ追加 |

## 検証結果

- .NET Framework と .NET 8 で同じ323項目に合格。ローカルに .NET SDK がないため、.NET 8 側はインストール済みのRoslynと .NET 8.0.23 ランタイムを用いた。
- 正常な入力を対象に、変更前後の判定処理を合成データ1,000通りで比較。判定、数値、理由、推奨文が一致した。欠測など修正対象は別のテストで確認した。
- デモの画面テストで通常起動、模擬ログオン、高温時の表示、取得失敗、再判定、4枚の背景と12個のラベル、左ドラッグ、位置復元、Esc、トレイ復帰を確認した。
- Windowsのメモリ不足通知は531項目に合格。メモリ整理の動作確認はテスト専用子プロセスのみを対象とした。
- タイトルバー、右上、トレイは v1.4.0。HTML、GUIとランチャーの製品バージョンは 1.4.0。ZIP内の45ファイルをSHA-256で照合した。

実際のCPU加熱・冷却、実機のファンや動的PL1の読み取り、ドライバー導入、タスクスケジューラへの登録、実ログオンは行っていない。模擬センサーの結果は機種固有の動作を保証しない。
