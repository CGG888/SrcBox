using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;

using UserControl = System.Windows.Controls.UserControl;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace LibmpvIptvClient.Controls
{
    public partial class VolumeSlider : UserControl
    {
        public static readonly DependencyProperty VolumeProperty =
            DependencyProperty.Register("Volume", typeof(double), typeof(VolumeSlider),
                new FrameworkPropertyMetadata(50.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnVolumeChanged));

        public double Volume
        {
            get { return (double)GetValue(VolumeProperty); }
            set { SetValue(VolumeProperty, value); }
        }

        public static readonly DependencyProperty IsMutedProperty =
            DependencyProperty.Register("IsMuted", typeof(bool), typeof(VolumeSlider),
                new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsMutedChanged));

        /// <summary>
        /// 静音状态。true 时滑块移动到 0 并变为 MutedBrush（灰色），false 时恢复静音前的音量位置。
        /// </summary>
        public bool IsMuted
        {
            get { return (bool)GetValue(IsMutedProperty); }
            set { SetValue(IsMutedProperty, value); }
        }

        public static readonly RoutedEvent VolumeChangedEvent =
            EventManager.RegisterRoutedEvent("VolumeChanged", RoutingStrategy.Bubble, 
                typeof(RoutedPropertyChangedEventHandler<double>), typeof(VolumeSlider));

        public event RoutedPropertyChangedEventHandler<double> VolumeChanged
        {
            add { AddHandler(VolumeChangedEvent, value); }
            remove { RemoveHandler(VolumeChangedEvent, value); }
        }

        public static readonly RoutedEvent MuteChangedEvent =
            EventManager.RegisterRoutedEvent("MuteChanged", RoutingStrategy.Bubble,
                typeof(RoutedPropertyChangedEventHandler<bool>), typeof(VolumeSlider));

        /// <summary>Raised when the user drags/scrolls the slider while muted and it auto-unmutes.</summary>
        public event RoutedPropertyChangedEventHandler<bool> MuteChanged
        {
            add { AddHandler(MuteChangedEvent, value); }
            remove { RemoveHandler(MuteChangedEvent, value); }
        }

        private bool _settingVolumeFromSlider;
        private bool _suppressVolumeEvent;
        private bool _userDragging;
        private bool _animatingSlider;
        private bool _unmutingByDrag;

        private static void OnVolumeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var control = (VolumeSlider)d;
            if (!control._suppressVolumeEvent)
                control.RaiseEvent(new RoutedPropertyChangedEventArgs<double>((double)e.OldValue, (double)e.NewValue, VolumeChangedEvent));
            if (!control._settingVolumeFromSlider)
                // External volume changes (wheel, keyboard, remote, shell sync) must track the input
                // immediately. Easing toward the target made rapid wheel notches restart a 150 ms
                // animation each time, so the thumb kept lagging behind the actual volume.
                control.UpdateSliderForState(animate: false);
        }

        private static void OnIsMutedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var control = (VolumeSlider)d;
            if (control._unmutingByDrag) return;
            // Mute -> slide to 0; unmute -> slide back to the stored Volume position.
            control.UpdateSliderForState(animate: true);
        }

        public VolumeSlider()
        {
            InitializeComponent();
            PART_Slider.ValueChanged += PART_Slider_ValueChanged;
            PART_Slider.PreviewMouseLeftButtonDown += (_, __) => _userDragging = true;
            PART_Slider.PreviewMouseLeftButtonUp += (_, __) => _userDragging = false;
            PART_Slider.LostMouseCapture += (_, __) => _userDragging = false;
            ApplySliderValue(Clamp(Volume), animate: false);
        }

        /// <summary>Current value painted by the internal slider (0 while muted).</summary>
        internal double DisplayedValue => PART_Slider != null ? PART_Slider.Value : 0;

        /// <summary>Updates the volume from an external source (keyboard, remote, shell) without echoing VolumeChanged.</summary>
        public void SetVolumeSilently(double value)
        {
            var clamped = Clamp(value);
            if (Math.Abs(clamped - Volume) < 0.001)
            {
                UpdateSliderForState(animate: false);
                return;
            }
            _settingVolumeFromSlider = true;
            _suppressVolumeEvent = true;
            try { Volume = clamped; }
            finally
            {
                _settingVolumeFromSlider = false;
                _suppressVolumeEvent = false;
            }
            // Immediate feedback: this method mirrors volume changes driven from outside the slider
            // (video-host wheel, keyboard shortcuts, remote). Only mute/unmute uses the short slide.
            UpdateSliderForState(animate: false);
        }

        static double Clamp(double value)
            => double.IsNaN(value) ? 0 : Math.Max(0, Math.Min(100, value));

        void UpdateSliderForState(bool animate)
        {
            var target = IsMuted ? 0 : Clamp(Volume);
            ApplySliderValue(target, animate);
        }

        void ApplySliderValue(double target, bool animate)
        {
            if (PART_Slider == null) return;
            try { PART_Slider.BeginAnimation(RangeBase.ValueProperty, null); } catch { }
            _animatingSlider = false;
            if (!animate || !IsLoaded || Math.Abs(PART_Slider.Value - target) < 0.01)
            {
                PART_Slider.Value = target;
                return;
            }
            var animation = new DoubleAnimation(target, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.HoldEnd
            };
            animation.Completed += (_, __) =>
            {
                _animatingSlider = false;
                try
                {
                    PART_Slider.BeginAnimation(RangeBase.ValueProperty, null);
                    PART_Slider.Value = target;
                }
                catch { }
            };
            _animatingSlider = true;
            PART_Slider.BeginAnimation(RangeBase.ValueProperty, animation);
        }

        void PART_Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_animatingSlider || !_userDragging) return;
            var next = Clamp(e.NewValue);
            if (IsMuted)
            {
                // Dragging the slider while muted unmutes and follows the drag immediately.
                _unmutingByDrag = true;
                try
                {
                    IsMuted = false;
                    RaiseEvent(new RoutedPropertyChangedEventArgs<bool>(true, false, MuteChangedEvent));
                }
                finally { _unmutingByDrag = false; }
            }
            _settingVolumeFromSlider = true;
            try { Volume = next; }
            finally { _settingVolumeFromSlider = false; }
        }

        void Grid_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            var step = Helpers.VolumeWheelMath.StepForDelta(e.Delta);
            if (Math.Abs(step) < 0.0001)
            {
                e.Handled = true;
                return;
            }
            if (IsMuted)
            {
                IsMuted = false;
                RaiseEvent(new RoutedPropertyChangedEventArgs<bool>(true, false, MuteChangedEvent));
            }
            // Follow every notch immediately (no easing animation) and scale with the wheel delta so
            // precision wheels/touchpads move smoothly; a standard notch still moves 5 points.
            double newValue = Helpers.VolumeWheelMath.Next(Volume, e.Delta);
            Volume = newValue;
            
            ShowTooltip(newValue);
            UpdateTooltipPosition(newValue);
            e.Handled = true;
        }

        private void PART_Slider_MouseMove(object sender, MouseEventArgs e)
        {
            var slider = sender as Slider;
            if (slider == null) return;

            if (e.LeftButton == MouseButtonState.Pressed)
            {
                // Dragging: Show actual volume (0 while muted)
                var shown = IsMuted ? 0 : Volume;
                ShowTooltip(shown);
                UpdateTooltipPosition(shown);
            }
            else
            {
                // Hovering: Show preview value
                var point = e.GetPosition(slider);
                var percent = slider.ActualWidth > 0 ? point.X / slider.ActualWidth : 0;
                var val = slider.Minimum + (slider.Maximum - slider.Minimum) * percent;
                val = Math.Max(0, Math.Min(100, val));
                
                ShowTooltip(val);
                
                // Position at cursor
                if (VolumeTooltip.Child is FrameworkElement child)
                {
                     VolumeTooltip.HorizontalOffset = point.X - child.ActualWidth / 2;
                }
            }
        }

        private void PART_Slider_MouseLeave(object sender, MouseEventArgs e)
        {
            VolumeTooltip.IsOpen = false;
        }

        private void ShowTooltip(double value)
        {
            if (TooltipText != null)
            {
                TooltipText.Text = $"{(int)Math.Round(value)}%";
            }
            if (VolumeTooltip != null)
            {
                VolumeTooltip.IsOpen = true;
            }
        }

        private void UpdateTooltipPosition(double value)
        {
            if (PART_Slider == null || VolumeTooltip == null || !(VolumeTooltip.Child is FrameworkElement child)) return;
            
            double percent = (value - PART_Slider.Minimum) / (PART_Slider.Maximum - PART_Slider.Minimum);
            double x = percent * PART_Slider.ActualWidth;
            VolumeTooltip.HorizontalOffset = x - child.ActualWidth / 2;
        }
    }
}
