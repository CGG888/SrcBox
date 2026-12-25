using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;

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
            if (string.IsNullOrWhiteSpace(path)) return null;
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

            // Ask the running desktop shell to select the file. Spawning explorer.exe with
            // /select starts a second shell process, which can fail to initialise
            // (0xc0000142) while mpv is actively recording; the shell API reuses the desktop.
            if (localFile && TrySelectInShell(fullPath, out _))
            {
                openedFolder = folder;
                return true;
            }

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = folder,
                    UseShellExecute = true
                });
                openedFolder = folder;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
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
                try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Recording] Shell folder select failed: {ex.Message}"); } catch { }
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
                if (string.IsNullOrWhiteSpace(mediaPath)) return false;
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
                return File.Exists(sidecar);
            }
            catch (Exception ex)
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Recording] Failed to write metadata sidecar: {ex.Message}"); } catch { }
                return false;
            }
        }

        public static LocalRecordingDeleteOutcome DeleteLocal(string? path, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(path))
            {
                error = "Recording path is empty";
                return LocalRecordingDeleteOutcome.NotFound;
            }

            try
            {
                if (!File.Exists(path))
                {
                    error = "Recording file was not found";
                    return LocalRecordingDeleteOutcome.NotFound;
                }

                File.Delete(path);
                if (File.Exists(path))
                {
                    error = "Recording file still exists after deletion";
                    return LocalRecordingDeleteOutcome.Failed;
                }

                DeleteSidecar(path);
                return LocalRecordingDeleteOutcome.Deleted;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return LocalRecordingDeleteOutcome.Failed;
            }
        }

        private static void DeleteSidecar(string mediaPath)
        {
            try
            {
                var sidecar = Path.ChangeExtension(mediaPath, ".json");
                if (File.Exists(sidecar)) File.Delete(sidecar);
            }
            catch (Exception ex)
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Recording] Failed to delete metadata sidecar: {ex.Message}"); } catch { }
            }
        }
    }
}
