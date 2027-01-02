using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    public enum LocalRecordingDeleteOutcome
    {
        Deleted,
        NotFound,
        Failed
    }

    public static class RecordingFileOperations
    {
        /// <summary>
        /// Pure folder-resolution logic for "open folder": an existing local recording opens its
        /// containing folder; anything else (remote URL, missing file) falls back to the local
        /// recording scan root so the user still lands somewhere useful.
        /// </summary>
        public static string? ResolveFolderToOpen(string? path, string? scanRoot)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                try { Logger.Debug($"[Recording] 打开文件夹解析：路径为空 scanRoot={scanRoot}"); } catch { }
                return null;
            }
            try
            {
                if (File.Exists(path))
                {
                    var dir = Path.GetDirectoryName(Path.GetFullPath(path));
                    return string.IsNullOrWhiteSpace(dir) ? scanRoot : dir;
                }
                if (Directory.Exists(path))
                    return Path.GetFullPath(path);
            }
            catch { }
            try { Logger.Debug($"[Recording] 打开文件夹解析：目标不是本地文件或目录，回退扫描根 path={path} scanRoot={scanRoot}"); } catch { }
            return string.IsNullOrWhiteSpace(scanRoot) ? null : scanRoot;
        }

        /// <summary>
        /// Opens the folder that holds the recording, selecting the file when possible.
        /// Returns false when no folder could be resolved or explorer failed to start; the
        /// caller should surface a toast instead of failing silently.
        /// </summary>
        public static bool OpenContainingFolder(string? path, string? scanRoot, out string? openedFolder, out string? error)
        {
            openedFolder = null;
            error = null;
            var folder = ResolveFolderToOpen(path, scanRoot);
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                error = "Recording folder was not found";
                try { Logger.Warn($"[Recording] 打开录制文件夹失败：目录不存在 path={path} scanRoot={scanRoot} folder={folder}"); } catch { }
                return false;
            }

            var localFile = false;
            var fullPath = "";
            try
            {
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                {
                    fullPath = Path.GetFullPath(path);
                    localFile = true;
                }
            }
            catch { }

            var failures = new List<string>();

            // Ask the running desktop shell to select the file. This normally reuses the
            // desktop without spawning another shell process.
            if (localFile)
            {
                if (TrySelectInShell(fullPath, out var selectResult))
                {
                    openedFolder = folder;
                    try { Logger.Info($"[Recording] 已在资源管理器中选中录制文件 folder={folder} file={fullPath}"); } catch { }
                    return true;
                }
                var selectFailure = $"Shell selection failed (0x{unchecked((uint)selectResult):X8})";
                failures.Add(selectFailure);
                try { Logger.Warn($"[Recording] 资源管理器选中录制文件失败，回退为打开文件夹 folder={folder} file={fullPath} hresult=0x{unchecked((uint)selectResult):X8}"); } catch { }
            }

            // Never spawn a second explorer.exe process directly: it can fail DLL
            // initialisation (0xc0000142) in a restricted/elevated session, and Process.Start
            // cannot detect that failure. Let the desktop shell open the directory instead.
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = folder,
                    UseShellExecute = true
                });
                openedFolder = folder;
                try { Logger.Info($"[Recording] 已打开录制文件夹 folder={folder} file={(localFile ? fullPath : path ?? "")} mode=shell_execute"); } catch { }
                return true;
            }
            catch (Exception ex)
            {
                failures.Add(ex.Message);
                error = string.Join("; ", failures);
                try { Logger.Error($"[Recording] 打开录制文件夹失败 folder={folder} file={path ?? ""} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                return false;
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHParseDisplayName(
            string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

        [DllImport("shell32.dll")]
        private static extern int SHOpenFolderAndSelectItems(
            IntPtr pidlFolder, uint cidl, IntPtr apidl, uint dwFlags);

        [DllImport("shell32.dll")]
        private static extern void ILFree(IntPtr pidl);

        private static bool TrySelectInShell(string fullPath, out int hresult)
        {
            hresult = -1;
            var pidl = IntPtr.Zero;
            try
            {
                hresult = SHParseDisplayName(fullPath, IntPtr.Zero, out pidl, 0, out _);
                if (hresult < 0 || pidl == IntPtr.Zero) return false;
                hresult = SHOpenFolderAndSelectItems(pidl, 0, IntPtr.Zero, 0);
                return hresult >= 0;
            }
            catch (Exception ex)
            {
                hresult = unchecked((int)0x80004005);
                try { Logger.Warn($"[Recording] 资源管理器选中录制文件异常 file={fullPath} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                return false;
            }
            finally
            {
                if (pidl != IntPtr.Zero)
                {
                    try { ILFree(pidl); } catch { }
                }
            }
        }

        /// <summary>
        /// Writes or refreshes the .json sidecar next to a recording so the index scan can show
        /// the real programme title and times even while the capture is still running.
        /// </summary>
        public static bool WriteMetadataSidecar(
            string? mediaPath,
            string? channel,
            string? title,
            DateTime? startUtc,
            DateTime? endUtc)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(mediaPath))
                {
                    try { Logger.Debug($"[Recording] 录制元数据 sidecar 未写入：媒体路径为空"); } catch { }
                    return false;
                }
                var sidecar = Path.ChangeExtension(mediaPath, ".json");
                var meta = new
                {
                    channel = channel ?? "",
                    title = title ?? "",
                    start_utc = startUtc?.ToString("o"),
                    end_utc = endUtc?.ToString("o")
                };
                // Keep non-ASCII programme titles readable instead of \uXXXX escapes.
                File.WriteAllText(sidecar, JsonSerializer.Serialize(meta, new JsonSerializerOptions
                {
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                }));
                var written = File.Exists(sidecar);
                if (written)
                    try { Logger.Debug($"[Recording] 录制元数据 sidecar 已写入 sidecar={sidecar} media={mediaPath} channel={channel ?? ""} title={title ?? ""} startUtc={startUtc:o} endUtc={endUtc:o}"); } catch { }
                return written;
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[Recording] 写入录制元数据 sidecar 失败 media={mediaPath ?? ""} channel={channel ?? ""} title={title ?? ""} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                return false;
            }
        }

        public static LocalRecordingDeleteOutcome DeleteLocal(string? path, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(path))
            {
                error = "Recording path is empty";
                try { Logger.Warn($"[Recording] 删除本地录制失败：路径为空"); } catch { }
                return LocalRecordingDeleteOutcome.NotFound;
            }

            try
            {
                if (!File.Exists(path))
                {
                    error = "Recording file was not found";
                    try { Logger.Warn($"[Recording] 删除本地录制失败：文件不存在 path={path}"); } catch { }
                    return LocalRecordingDeleteOutcome.NotFound;
                }

                File.Delete(path);
                if (File.Exists(path))
                {
                    error = "Recording file still exists after deletion";
                    try { Logger.Error($"[Recording] 删除本地录制失败：删除后文件仍存在 path={path}"); } catch { }
                    return LocalRecordingDeleteOutcome.Failed;
                }

                DeleteSidecar(path);
                try { Logger.Info($"[Recording] 已删除本地录制 path={path}"); } catch { }
                return LocalRecordingDeleteOutcome.Deleted;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                try { Logger.Error($"[Recording] 删除本地录制异常 path={path} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                return LocalRecordingDeleteOutcome.Failed;
            }
        }

        private static void DeleteSidecar(string mediaPath)
        {
            try
            {
                var sidecar = Path.ChangeExtension(mediaPath, ".json");
                if (File.Exists(sidecar))
                {
                    File.Delete(sidecar);
                    try { Logger.Debug($"[Recording] 已删除录制元数据 sidecar sidecar={sidecar} media={mediaPath}"); } catch { }
                }
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[Recording] 删除录制元数据 sidecar 失败 media={mediaPath} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }
    }
}
