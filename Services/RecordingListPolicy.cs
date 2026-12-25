using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Keeps recording-list actions aligned with the statuses the recorder can actually service.
    /// </summary>
    public static class RecordingListPolicy
    {
        public static bool CanStop(ScheduledRecordingInfo info)
            => info.Status == ScheduledRecordingStatus.Recording;

        public static bool CanCancel(ScheduledRecordingInfo info)
            => info.Status == ScheduledRecordingStatus.Waiting;

        public static bool CanDelete(ScheduledRecordingInfo info)
            => info.Status is ScheduledRecordingStatus.Completed
                or ScheduledRecordingStatus.Failed
                or ScheduledRecordingStatus.Cancelled
                or ScheduledRecordingStatus.Stopped;

        public static bool CanOpenFile(ScheduledRecordingInfo info)
            => info.Status is ScheduledRecordingStatus.Completed
                or ScheduledRecordingStatus.Stopped;

        public static bool MatchesStatusFilter(ScheduledRecordingInfo info, string? filter)
        {
            if (string.IsNullOrWhiteSpace(filter)) return true;
            return string.Equals(info.Status.ToString(), filter, System.StringComparison.OrdinalIgnoreCase);
        }
    }
}
