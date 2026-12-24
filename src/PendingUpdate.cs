using System;
using System.IO;

namespace Mknk.LaptopFanChecker
{
    internal sealed class PendingUpdate
    {
        private readonly string _host;
        private readonly string _originalHash;
        private readonly PortableRelease _release;
        private readonly byte[] _bytes;
        public Version Version { get { return _release.Version; } }

        private PendingUpdate(string host, string originalHash, PortableRelease release, byte[] bytes)
        {
            _host = host;
            _originalHash = originalHash;
            _release = release;
            _bytes = bytes;
        }

        public static PendingUpdate Create(string host, string originalHash, PortableRelease release, byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes, false))
                if (bytes.Length != release.Size || PortableHost.Hash(stream) != release.Sha256)
                    throw new InvalidDataException("ダウンロードしたEXEのSHA-256またはサイズが一致しません。");

            // Inspect in the private runtime directory before offering the update.
            string probe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Path.GetRandomFileName());
            var file = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (file) file.Write(bytes, 0, bytes.Length);
                if (PortableHost.Inspect(probe) != release.Version)
                    throw new InvalidDataException("公開タグとEXEの版番号が一致しません。");
            }
            finally { File.Delete(probe); }
            return new PendingUpdate(host, originalHash, release, bytes);
        }

        private static string BackupPath(string host, string newHash)
        {
            // The parent can keep the old image mapped until this GUI has exited.
            return host + ".previous-" + newHash.Substring(0, 16) + ".bak";
        }

        public static void CleanupPrevious(string host, string currentHash)
        {
            string path = BackupPath(host, currentHash);
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
            if (PortableHost.Inspect(path) < PortableHost.Inspect(host) && PortableHost.FileHash(host) == currentHash)
                File.Delete(path);
        }

        // Run only after the user exits, with the application mutex still held.
        public void Install()
        {
            string backup = BackupPath(_host, _release.Sha256);
            string temp = Path.Combine(Path.GetDirectoryName(_host), Path.GetRandomFileName());
            bool created = false;
            try
            {
                if (File.Exists(backup) || Directory.Exists(backup) ||
                    (File.GetAttributes(_host) & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly)) != 0)
                    throw new IOException("更新先またはバックアップ先に書き込めません。");
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    output.Write(_bytes, 0, _bytes.Length);
                    output.Flush(true);
                }
                if (PortableHost.FileHash(temp) != _release.Sha256 || PortableHost.Inspect(temp) != Version ||
                    PortableHost.Inspect(_host) >= Version || PortableHost.FileHash(_host) != _originalHash)
                    throw new IOException("更新対象または新しいEXEが変更されました。");

                // Same-volume replacement keeps the original until the new file is complete.
                File.Replace(temp, _host, backup);
                created = false;
                try
                {
                    if (PortableHost.FileHash(_host) != _release.Sha256)
                        throw new IOException("更新後の照合に失敗しました。");
                }
                catch
                {
                    if (PortableHost.FileHash(backup) == _originalHash) File.Replace(backup, _host, null);
                    throw;
                }
            }
            catch
            {
                if (!File.Exists(_host) && File.Exists(backup) && PortableHost.FileHash(backup) == _originalHash)
                    File.Move(backup, _host);
                throw;
            }
            finally
            {
                if (created && File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
