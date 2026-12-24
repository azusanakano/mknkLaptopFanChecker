# Windowsネイティブ構成について

## 構成

配布物は `mknkLaptopFanChecker.exe` 1個です。下表の `runtime` はビルド時の入力元です。

| 部分 | 方式 | 目的 |
|---|---|---|
| `mknkLaptopFanChecker.exe` | C++ / Win32 / x64ネイティブ | ダブルクリック起動、Unicodeパス処理、引数引き継ぎ、エラー表示 |
| `runtime\mknkLaptopFanChecker.exe` | Windows Forms / .NET Framework | 検査画面、テスト制御、常駐監視、通知、レポート |
| `runtime\LibreHardwareMonitorLib.dll` | LibreHardwareMonitor | CPU温度、負荷、ファンRPM等の読み取り |
| `runtime\PawnIO_setup.exe` | 署名付きセンサードライバー導入部 | 対応機種で低レベルセンサーへ安全にアクセス |

## この構成を選んだ理由

ファンRPMやCPU内部温度は、Windows標準APIだけでは取得できないPCがあります。GUIを完全なアンマネージドWin32へ置き換えると、既存のLibreHardwareMonitorセンサー対応を失い、検査精度が下がります。

ランチャーには `native-launcher-source/portable-files.inc` に列挙したファイルをリソースとして埋め込みます。通常起動では最初にランチャー自身の管理者権限を確認し、必要な場合だけ昇格します。管理者での実行時はWindowsのTemp配下に管理者とSYSTEM専用のフォルダーを作り、通常権限のデモでは利用者の一時フォルダーを使います。既存の展開先は再利用しません。起動時にCMD、PowerShell、ブラウザー、Pythonは使いません。

検査GUIはランチャーの権限を引き継ぎ、デモ以外では管理者権限を再確認します。ランチャーは検査GUIが終了するまで待ち、一時展開したファイルを削除します。自動起動の登録先と保存先はランチャーのパスから決めます。`--start-monitor-task` はファイルを展開せず登録済みタスクを呼び、`--export-docs` は説明書とライセンス一式だけを保存します。

最上位EXEと検査GUIには、提供写真を基にした「ゆりちゃん」とCPUファンの専用マルチサイズアイコンを埋め込み、ウィンドウ、タスクバー、通知領域にも同じアイコンを表示します。PawnIOの既定セキュリティに合わせ、検査GUIは管理者権限でセンサーへ接続します。自動起動は最高権限のタスクと非昇格ネイティブ監視起動を組み合わせます。

ネイティブ起動部のC++標準ライブラリと例外処理ランタイムはEXEへ静的リンクしています。配布先に `libc++.dll` または `libunwind.dll` を追加する必要はありません。

## 制約

- 検査GUIには.NET Framework 4.7.2以上が必要です。
- 配布物はコード署名されていません。初回起動時にWindows SmartScreenが警告する場合があります。
- EC/BIOSがRPMを公開しない機種では、完全な直接判定はできません。
- 「正常傾向」は冷却系の寿命や断続故障まで保証するものではありません。
