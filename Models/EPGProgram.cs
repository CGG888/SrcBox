using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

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

    /// <summary>
    /// One guide row. The list scrolls through hundreds of these, so every value the row template binds to
    /// must be cheap: <see cref="TimeState"/> and <see cref="Status"/> used to recompute on every read
    /// (wall clock + settings lookup + a lock inside the localizer), which the guide paid for on every
    /// visible row on every scroll frame. They are cached per wall-clock minute and per language version
    /// instead, and the flags the row actually changes raise <see cref="PropertyChanged"/> so a mark update
    /// repaints one row instead of forcing the whole list to rebuild its containers.
    /// </summary>
    public class EpgProgram : INotifyPropertyChanged
    {
        public string Title { get; set; } = "";
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public string Description { get; set; } = "";

        private bool _isPlaying;
        public bool IsPlaying
        {
            get => _isPlaying;
            set { if (_isPlaying != value) { _isPlaying = value; OnPropertyChanged(); } }
        }

        private bool _isBooked;
        public bool IsBooked
        {
            get => _isBooked;
            set { if (_isBooked != value) { _isBooked = value; OnPropertyChanged(); } }
        }

        // Cached slot state: valid while the wall-clock minute and the language version stay the same.
        private EpgProgramTimeState _cachedState;
        private long _cachedStateMinute = long.MinValue;
        private int _cachedStateLanguage = -1;
        private string? _cachedStatus;
        private int _cachedStatusLanguage = -1;
        private EpgProgramTimeState _cachedStatusState;

        public EpgProgramTimeState TimeState
        {
            get
            {
                long minute = DateTime.Now.Ticks / TimeSpan.TicksPerMinute;
                int language = LibmpvIptvClient.Helpers.ResxLocalizer.Version;
                if (_cachedStateMinute == minute && _cachedStateLanguage == language) return _cachedState;

                var state = ComputeTimeState();
                _cachedState = state;
                _cachedStateMinute = minute;
                _cachedStateLanguage = language;
                return state;
            }
        }

        private EpgProgramTimeState ComputeTimeState()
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

        public bool IsLiveSlot => TimeState == EpgProgramTimeState.Live;
        public bool IsReplayableSlot => TimeState == EpgProgramTimeState.Replayable;
        public bool IsScheduledSlot => TimeState == EpgProgramTimeState.Scheduled;

        public string Status
        {
            get
            {
                var state = TimeState;
                int language = LibmpvIptvClient.Helpers.ResxLocalizer.Version;
                if (_cachedStatus != null && _cachedStatusLanguage == language && _cachedStatusState == state)
                    return _cachedStatus;

                var text = state switch
                {
                    EpgProgramTimeState.Live => LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Live", "直播"),
                    EpgProgramTimeState.Replayable => LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Playback", "回放"),
                    EpgProgramTimeState.Expired => LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Expired", "已过期"),
                    _ => LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Scheduled", "预约")
                };
                _cachedStatus = text;
                _cachedStatusLanguage = language;
                _cachedStatusState = state;
                return text;
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
