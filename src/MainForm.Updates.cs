using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mknk.LaptopFanChecker
{
    public sealed partial class MainForm
    {
        private ToolStripMenuItem _checkUpdate;
        private ToolStripMenuItem _autoUpdate;
        private CancellationTokenSource _updateRequest;
        private PendingUpdate _pendingUpdate;
        private DateTime _nextUpdateUtc;
        private bool _installOnExit;

        private void AddUpdateMenu(ContextMenuStrip menu)
        {
            if (_demoMode || AppPaths.PortableExecutable == null) return;
            menu.Items.Add(new ToolStripSeparator());
            _checkUpdate = new ToolStripMenuItem("更新を確認");
            _checkUpdate.Click += delegate { CheckForUpdate(true); };
            menu.Items.Add(_checkUpdate);
            _autoUpdate = new ToolStripMenuItem("自動更新") { Checked = _settings.AutoUpdateEnabled, CheckOnClick = true };
            _autoUpdate.Click += delegate
            {
                _settings.AutoUpdateEnabled = _autoUpdate.Checked;
                if (!SaveSettingsSafely())
                    NotifyUpdate("設定を保存できません。今回の起動中だけ変更を適用します。", ToolTipIcon.Warning);
                if (!_settings.AutoUpdateEnabled)
                {
                    _pendingUpdate = null;
                    if (_updateRequest != null) _updateRequest.Cancel();
                    _checkUpdate.Text = "更新を確認";
                }
                else _nextUpdateUtc = DateTime.UtcNow;
            };
            menu.Items.Add(_autoUpdate);
            _nextUpdateUtc = DateTime.UtcNow.AddSeconds(10);
        }

        private void UpdateTick()
        {
            if (_checkUpdate == null || _closing) return;
            bool busy = _startingTest || IsTestActive() || BoostIsRunning || _updateRequest != null;
            _checkUpdate.Enabled = !busy && _pendingUpdate == null;
            if (_checkUpdate.Enabled && _settings.AutoUpdateEnabled && DateTime.UtcNow >= _nextUpdateUtc)
                CheckForUpdate(false);
        }

        private void NotifyUpdate(string message, ToolTipIcon icon)
        {
            if (!_closing) _trayIcon.ShowBalloonTip(8000, "CPUファンチェッカーの更新", message, icon);
        }

        private async void CheckForUpdate(bool manual)
        {
            if (_demoMode || _closing || _startingTest || IsTestActive() || BoostIsRunning ||
                _updateRequest != null || _pendingUpdate != null || !_timer.Enabled) return;
            _checkUpdate.Enabled = false;
            _checkUpdate.Text = "更新を確認中…";
            _nextUpdateUtc = DateTime.UtcNow.AddHours(1);
            var request = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            _updateRequest = request;
            try
            {
                var update = await Task.Run(async delegate
                {
                    using (var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }))
                        return await PortableRelease.CheckAsync(http, AppPaths.PortableExecutable,
                            PortableHost.InitialHash, request.Token).ConfigureAwait(false);
                });
                if (_closing || request.IsCancellationRequested || (!manual && !_settings.AutoUpdateEnabled)) return;
                _nextUpdateUtc = DateTime.UtcNow.AddHours(24);
                if (manual && update != null && !_settings.AutoUpdateEnabled)
                {
                    if (MessageBox.Show("v" + update.Version + " が見つかりました。今回の終了時に更新しますか？",
                        "ポータブル版の更新", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes ||
                        _closing || request.IsCancellationRequested) return;
                }
                _pendingUpdate = update;
                if (update != null)
                {
                    _checkUpdate.Text = "終了時に v" + update.Version + " へ更新";
                    NotifyUpdate("v" + update.Version + " を取得しました。最前面表示かトレイの［終了］で更新し、次回起動時から使えます。", ToolTipIcon.Info);
                }
                else if (manual) NotifyUpdate("新しい正式版はありません。", ToolTipIcon.Info);
            }
            catch (Exception)
            {
                if (!_closing && (manual || _settings.AutoUpdateEnabled))
                {
                    _checkUpdate.Text = "更新を再確認";
                    if (manual) NotifyUpdate("更新の取得または検証に失敗しました。現在の版を継続します。", ToolTipIcon.Warning);
                }
            }
            finally
            {
                _updateRequest = null;
                request.Dispose();
                if (!_closing)
                {
                    if (_checkUpdate.Text == "更新を確認中…") _checkUpdate.Text = "更新を確認";
                    _checkUpdate.Enabled = _pendingUpdate == null && !IsTestActive() && !_startingTest && !BoostIsRunning;
                }
            }
        }

        private void StopUpdateCheck(CloseReason reason)
        {
            if (_updateRequest != null) _updateRequest.Cancel();
            _installOnExit = _allowExit && reason == CloseReason.UserClosing && !_demoMode &&
                !_startingTest && !IsTestActive() && _pendingUpdate != null;
        }

        internal void ApplyPendingUpdate()
        {
            if (!_installOnExit) return;
            try { _pendingUpdate.Install(); }
            catch (Exception ex)
            {
                MessageBox.Show("更新を完了できませんでした。EXEの保存先と書き込み権限を確認してください。\r\n\r\n" + ex.Message,
                    "CPUファンチェッカーの更新", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
