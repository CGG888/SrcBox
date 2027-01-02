using System;
using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LibmpvIptvClient.Controls.Vod
{
    /// <summary>
    /// Short, interruptible ease-out animation for horizontal rail paging. Only explicit arrow
    /// clicks animate; wheel input and programmatic scroll resets stay immediate.
    /// </summary>
    internal sealed class VodScrollAnimator
    {
        sealed class Animation
        {
            public double From;
            public double To;
            public DateTime StartedUtc;
            public int DurationMs;
            public DispatcherTimer? Timer;
        }

        readonly Dictionary<ScrollViewer, Animation> _animations = new();

        public void ScrollTo(ScrollViewer? viewport, double target, int durationMs = 160)
        {
            if (viewport == null) return;
            try
            {
                Stop(viewport);
                var from = viewport.HorizontalOffset;
                var max = Math.Max(0, viewport.ScrollableWidth);
                target = Math.Clamp(target, 0, max);
                if (Math.Abs(target - from) < 0.5) return;
                if (durationMs <= 0)
                {
                    viewport.ScrollToHorizontalOffset(target);
                    return;
                }

                var animation = new Animation
                {
                    From = from,
                    To = target,
                    DurationMs = durationMs,
                    StartedUtc = DateTime.UtcNow
                };
                animation.Timer = new DispatcherTimer(DispatcherPriority.Render, viewport.Dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(15)
                };
                animation.Timer.Tick += (_, _) =>
                {
                    if (!_animations.TryGetValue(viewport, out var current) || !ReferenceEquals(current, animation))
                    {
                        animation.Timer.Stop();
                        return;
                    }
                    var elapsed = (DateTime.UtcNow - animation.StartedUtc).TotalMilliseconds;
                    var t = Math.Clamp(elapsed / animation.DurationMs, 0, 1);
                    var eased = 1 - Math.Pow(1 - t, 3);
                    viewport.ScrollToHorizontalOffset(animation.From + (animation.To - animation.From) * eased);
                    if (t >= 1)
                    {
                        animation.Timer.Stop();
                        _animations.Remove(viewport);
                    }
                };
                _animations[viewport] = animation;
                animation.Timer.Start();
            }
            catch
            {
                Stop(viewport);
            }
        }

        public void Stop(ScrollViewer? viewport)
        {
            if (viewport == null) return;
            if (_animations.TryGetValue(viewport, out var animation))
            {
                animation.Timer?.Stop();
                _animations.Remove(viewport);
            }
        }

        public void StopAll()
        {
            foreach (var animation in _animations.Values) animation.Timer?.Stop();
            _animations.Clear();
        }
    }
}
