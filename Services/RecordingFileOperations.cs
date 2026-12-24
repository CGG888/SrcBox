using System;
using System.IO;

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
