using System;

namespace LibmpvIptvClient.Models
{
    /// <summary>Stable programme-slot states used by visuals and actions, independent of the display language.</summary>
    public enum EpgProgramTimeState
    {
        Live,
        Replayable,
        Expired,
        Scheduled
    }

    public class EpgProgram
    {
        public string Title { get; set; } = "";
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public string Description { get; set; } = "";
        
        public bool IsPlaying { get; set; } // New property
        public bool IsBooked { get; set; } // Already scheduled reminder

        public EpgProgramTimeState TimeState
        {
            get
            {
                var now = DateTime.Now;
                if (now >= Start && now < End) return EpgProgramTimeState.Live;
                if (now >= End)
                {
                    // Only what the configured replay span still covers is replayable: the operator
                    // does not serve anything older, so such a programme is reported as expired
                    // instead of offering a replay that would end a few seconds after it starts.
                    return LibmpvIptvClient.Services.ArchiveWindow.IsReplayable(End)
                        ? EpgProgramTimeState.Replayable
                        : EpgProgramTimeState.Expired;
                }
                return EpgProgramTimeState.Scheduled;
            }
        }

        public bool IsLiveSlot => TimeState == EpgProgramTimeState.Live;
        public bool IsReplayableSlot => TimeState == EpgProgramTimeState.Replayable;
        public bool IsScheduledSlot => TimeState == EpgProgramTimeState.Scheduled;

        public string Status
        {
            get
            {
                return TimeState switch
                {
                    EpgProgramTimeState.Live => LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Live", "直播"),
                    EpgProgramTimeState.Replayable => LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Playback", "回放"),
                    EpgProgramTimeState.Expired => LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Expired", "已过期"),
                    _ => LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Scheduled", "预约")
                };
            }
        }
    }
}
