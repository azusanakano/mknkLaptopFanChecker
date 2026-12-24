using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using Microsoft.Win32;

namespace Mknk.LaptopFanChecker
{
    public static class StartupTaskManager
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "mknkLaptopFanChecker";
        private const string TaskName = "mknk Laptop CPU Fan Monitor";
        private const string TaskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        public static bool IsEnabled()
        {
            return HasRunEntry() || HasScheduledTask();
        }

        public static string Enable(string executablePath)
        {
            if (String.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
                return "実行ファイルが見つかりません。";

            string taskXmlPath = null;
            try
            {
                string startupExecutable = ResolveStartupExecutablePath(executablePath);
                if (!File.Exists(startupExecutable))
                    return "自動起動に使う実行ファイルが見つかりません。起動したEXEの保存場所を確認してください。";

                string command = BuildRunCommand(startupExecutable);
                if (command.Length > 260)
                    return "自動起動へ登録するパスが長すぎます。アプリをデスクトップ直下など、短い保存場所へ移動してください。";

                string userId;
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                    userId = identity.User == null ? null : identity.User.Value;
                if (String.IsNullOrWhiteSpace(userId))
                    return "現在のWindowsユーザーを確認できません。";

                taskXmlPath = Path.Combine(Path.GetTempPath(), "mknk-fan-monitor-" + Guid.NewGuid().ToString("N") + ".xml");
                File.WriteAllText(taskXmlPath, BuildTaskXml(startupExecutable, userId), Encoding.Unicode);
                ProcessResult createResult = RunSchtasks("/Create /TN \"" + TaskName + "\" /XML \"" + taskXmlPath + "\" /F");
                if (createResult.ExitCode != 0)
                    return "管理者センサー用の自動起動タスクを作成できませんでした。" + createResult.Output;

                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true))
                {
                    if (key == null)
                        return "Windowsのユーザー別自動起動設定を開けませんでした。";
                    key.SetValue(RunValueName, command, RegistryValueKind.String);
                }

                string savedCommand = ReadRunCommand();
                if (!String.Equals(savedCommand, command, StringComparison.Ordinal))
                    return "Windowsのユーザー別自動起動設定を確認できませんでした。";

                if (!HasScheduledTask())
                    return "自動起動タスクの登録を確認できませんでした。";
                return null;
            }
            catch (Exception ex)
            {
                return "Windowsログイン時の自動起動を登録できませんでした。" + ex.Message;
            }
            finally
            {
                if (!String.IsNullOrWhiteSpace(taskXmlPath))
                {
                    try { File.Delete(taskXmlPath); }
                    catch { }
                }
            }
        }

        public static string RepairIfEnabled(string executablePath)
        {
            return IsEnabled() ? Enable(executablePath) : null;
        }

        public static string ResolveStartupExecutablePath(string executablePath)
        {
            if (AppPaths.PortableExecutable != null)
                return AppPaths.PortableExecutable;
            if (String.IsNullOrWhiteSpace(executablePath))
                throw new ArgumentException("実行ファイルのパスが必要です。", "executablePath");

            string fullPath = Path.GetFullPath(executablePath);
            string directory = Path.GetDirectoryName(fullPath);
            if (!String.IsNullOrWhiteSpace(directory) &&
                String.Equals(Path.GetFileName(directory), "runtime", StringComparison.OrdinalIgnoreCase))
            {
                DirectoryInfo parent = Directory.GetParent(directory);
                // Only the native launcher understands --start-monitor-task.
                return parent == null ? null : Path.Combine(parent.FullName, "mknkLaptopFanChecker.exe");
            }
            return fullPath;
        }

        public static string BuildRunCommand(string executablePath)
        {
            if (String.IsNullOrWhiteSpace(executablePath))
                throw new ArgumentException("実行ファイルのパスが必要です。", "executablePath");
            return "\"" + Path.GetFullPath(executablePath).Replace("\"", "\\\"") + "\" --start-monitor-task";
        }

        public static string BuildTaskXml(string executablePath, string userId)
        {
            if (String.IsNullOrWhiteSpace(executablePath))
                throw new ArgumentException("実行ファイルのパスが必要です。", "executablePath");
            if (String.IsNullOrWhiteSpace(userId))
                throw new ArgumentException("WindowsユーザーIDが必要です。", "userId");

            string workingDirectory = Path.GetDirectoryName(executablePath);
            StringBuilder builder = new StringBuilder();
            XmlWriterSettings settings = new XmlWriterSettings { Indent = true, OmitXmlDeclaration = false };
            using (StringWriter text = new StringWriter(builder, CultureInfo.InvariantCulture))
            using (XmlWriter writer = XmlWriter.Create(text, settings))
            {
                writer.WriteStartDocument();
                WriteTaskElement(writer, "Task");
                writer.WriteAttributeString("version", "1.3");

                WriteTaskElement(writer, "RegistrationInfo");
                WriteTaskValue(writer, "Description", "ネコシステム社 CPUファンチェッカーの異常発熱監視");
                writer.WriteEndElement();

                WriteTaskElement(writer, "Triggers");
                WriteTaskElement(writer, "LogonTrigger");
                WriteTaskValue(writer, "Enabled", "true");
                WriteTaskValue(writer, "UserId", userId);
                writer.WriteEndElement();
                writer.WriteEndElement();

                WriteTaskElement(writer, "Principals");
                WriteTaskElement(writer, "Principal");
                writer.WriteAttributeString("id", "Author");
                WriteTaskValue(writer, "UserId", userId);
                WriteTaskValue(writer, "LogonType", "InteractiveToken");
                WriteTaskValue(writer, "RunLevel", "HighestAvailable");
                writer.WriteEndElement();
                writer.WriteEndElement();

                WriteTaskElement(writer, "Settings");
                WriteTaskValue(writer, "MultipleInstancesPolicy", "IgnoreNew");
                WriteTaskValue(writer, "DisallowStartIfOnBatteries", "false");
                WriteTaskValue(writer, "StopIfGoingOnBatteries", "false");
                WriteTaskValue(writer, "StartWhenAvailable", "true");
                WriteTaskValue(writer, "AllowStartOnDemand", "true");
                WriteTaskValue(writer, "Enabled", "true");
                WriteTaskValue(writer, "RunOnlyIfIdle", "false");
                WriteTaskValue(writer, "WakeToRun", "false");
                WriteTaskValue(writer, "ExecutionTimeLimit", "PT0S");
                WriteTaskValue(writer, "Priority", "7");
                writer.WriteEndElement();

                WriteTaskElement(writer, "Actions");
                writer.WriteAttributeString("Context", "Author");
                WriteTaskElement(writer, "Exec");
                WriteTaskValue(writer, "Command", Path.GetFullPath(executablePath));
                WriteTaskValue(writer, "Arguments", "--monitor");
                WriteTaskValue(writer, "WorkingDirectory", workingDirectory);
                writer.WriteEndElement();
                writer.WriteEndElement();

                writer.WriteEndElement();
                writer.WriteEndDocument();
            }
            return builder.ToString();
        }

        private static void WriteTaskElement(XmlWriter writer, string name)
        {
            writer.WriteStartElement(name, TaskNamespace);
        }

        private static void WriteTaskValue(XmlWriter writer, string name, string value)
        {
            writer.WriteElementString(name, TaskNamespace, value);
        }

        public static string Disable()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key != null)
                        key.DeleteValue(RunValueName, false);
                }
                if (HasRunEntry())
                    return "Windowsのユーザー別自動起動設定を解除できませんでした。";

                return RemoveScheduledTask(RunSchtasks);
            }
            catch (Exception ex)
            {
                return "Windowsログイン時の自動起動を解除できませんでした。" + ex.Message;
            }
        }

        internal static string RemoveScheduledTask(Func<string, ProcessResult> run)
        {
            ProcessResult query = run("/Query /TN \"" + TaskName + "\"");
            // A failed query can also mean insufficient access. Do not infer successful deletion.
            if (query.ExitCode != 0)
                return "自動起動タスクの有無を確認できませんでした。タスク スケジューラで「" + TaskName +
                    "」を確認してください。登録がなければ追加の操作は不要です。\r\n\r\n" + query.Output;
            ProcessResult result = run("/Delete /TN \"" + TaskName + "\" /F");
            return result.ExitCode == 0 ? null : "自動起動タスクの削除に失敗しました。" + result.Output;
        }

        private static bool HasRunEntry()
        {
            return !String.IsNullOrWhiteSpace(ReadRunCommand());
        }

        private static string ReadRunCommand()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                    return key == null ? null : Convert.ToString(key.GetValue(RunValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames));
            }
            catch
            {
                return null;
            }
        }

        private static bool HasScheduledTask()
        {
            return RunSchtasks("/Query /TN \"" + TaskName + "\"").ExitCode == 0;
        }

        private static ProcessResult RunSchtasks(string arguments)
        {
            try
            {
                ProcessStartInfo info = new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (Process process = Process.Start(info))
                {
                    // Drain both pipes concurrently. The same deadline covers process exit and EOF.
                    const int timeoutMs = 10000;
                    Stopwatch elapsed = Stopwatch.StartNew();
                    Task<string> output = process.StandardOutput.ReadToEndAsync();
                    Task<string> error = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(timeoutMs) ||
                        !Task.WaitAll(new Task[] { output, error }, Math.Max(0, timeoutMs - (int)elapsed.ElapsedMilliseconds)))
                        return new ProcessResult { ExitCode = -1, Output = "自動起動の設定処理がタイムアウトしました。" };
                    return new ProcessResult { ExitCode = process.ExitCode, Output = (output.Result + error.Result).Trim() };
                }
            }
            catch (Exception ex)
            {
                return new ProcessResult { ExitCode = -1, Output = ex.Message };
            }
        }

        internal sealed class ProcessResult
        {
            public int ExitCode;
            public string Output;
        }
    }
}
