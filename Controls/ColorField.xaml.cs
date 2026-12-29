using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UserControl = System.Windows.Controls.UserControl;
using Button = System.Windows.Controls.Button;
using Brushes = System.Windows.Media.Brushes;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace LibmpvIptvClient.Controls
{
    /// <summary>
    /// Compact color editor: preset palette popup plus validated #RRGGBB text input.
    /// Palette cells use an explicit template and size so the host window's implicit Button
    /// style cannot collapse the color swatches.
    /// </summary>
    public partial class ColorField : UserControl
    {
        public static readonly DependencyProperty HexProperty = DependencyProperty.Register(
            nameof(Hex), typeof(string), typeof(ColorField),
            new FrameworkPropertyMetadata("#FFFFFF", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnHexChanged));

        private static readonly string[] PaletteColors =
        {
            "#FFFFFF", "#F8F9FA", "#CED4DA", "#868E96", "#495057", "#000000",
            "#FFD666", "#FFA94D", "#FF6B6B", "#E64980", "#CC5DE8", "#9775FA",
            "#4DABF7", "#339AF0", "#22B8CF", "#00FFFF", "#20C997", "#69DB7C",
            "#2F9E44", "#FFFF00", "#FFE066", "#F76707", "#A52A2A", "#FFB6C1"
        };

        private readonly List<(Border Swatch, string Hex)> _paletteSwatches = new();
        private bool _syncing;

        public ColorField()
        {
            InitializeComponent();
            BuildPalette();
            UpdateVisual(HexProperty.DefaultMetadata.DefaultValue as string ?? "#FFFFFF");
        }

        public string Hex
        {
            get => (string?)GetValue(HexProperty) ?? "#FFFFFF";
            set => SetValue(HexProperty, value);
        }

        private static void OnHexChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is ColorField field)
                field.UpdateVisual(e.NewValue as string);
        }

        private void BuildPalette()
        {
            foreach (var hex in PaletteColors)
            {
                var color = SubtitleColorUtil.ToMediaColor(hex);
                var swatch = new Border
                {
                    Width = 18,
                    Height = 18,
                    CornerRadius = new CornerRadius(3),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(color),
                    BorderBrush = Brushes.Transparent,
                    BorderThickness = new Thickness(1),
                    SnapsToDevicePixels = true
                };
                var button = new Button
                {
                    Width = 26,
                    Height = 26,
                    Margin = new Thickness(1),
                    Padding = new Thickness(0),
                    ToolTip = hex,
                    Focusable = false,
                    Style = (Style)FindResource("ColorFieldSwatchButton"),
                    BorderThickness = new Thickness(0),
                    Content = swatch
                };
                button.Click += (_, _) =>
                {
                    SetCurrentValue(HexProperty, hex);
                    PalettePopup.IsOpen = false;
                };
                PaletteGrid.Children.Add(button);
                _paletteSwatches.Add((swatch, hex));
            }
        }

        private void UpdateVisual(string? raw)
        {
            var normalized = SubtitleColorUtil.NormalizeHex(raw, "");
            var valid = normalized.Length == 7;
            _syncing = true;
            try
            {
                if (valid && TbHex.Text != normalized) TbHex.Text = normalized;
                if (valid)
                {
                    var media = SubtitleColorUtil.ToMediaColor(normalized);
                    var brush = new SolidColorBrush(media);
                    brush.Freeze();
                    Swatch.Background = brush;
                }
                UpdatePaletteSelection(valid ? normalized : "");
            }
            finally
            {
                _syncing = false;
            }
        }

        private void UpdatePaletteSelection(string selectedHex)
        {
            foreach (var (swatch, hex) in _paletteSwatches)
            {
                var selected = string.Equals(hex, selectedHex, StringComparison.OrdinalIgnoreCase);
                swatch.BorderBrush = selected ? new SolidColorBrush(SubtitleColorUtil.ToMediaColor("#4DABF7")) : Brushes.Transparent;
                swatch.BorderThickness = new Thickness(selected ? 2 : 1);
            }
        }

        private void TbHex_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_syncing) return;
            var raw = TbHex.Text?.Trim() ?? "";
            if (raw.Length > 0 && !raw.StartsWith("#"))
            {
                var withHash = "#" + raw;
                if (SubtitleColorUtil.NormalizeHex(withHash, "").Length == 7)
                    SetCurrentValue(HexProperty, SubtitleColorUtil.NormalizeHex(withHash, Hex));
                return;
            }
            var normalized = SubtitleColorUtil.NormalizeHex(raw, "");
            if (normalized.Length == 7)
                SetCurrentValue(HexProperty, normalized);
        }

        private void TbHex_LostFocus(object sender, RoutedEventArgs e)
        {
            var normalized = SubtitleColorUtil.NormalizeHex(TbHex.Text, Hex);
            SetCurrentValue(HexProperty, normalized);
            _syncing = true;
            TbHex.Text = normalized;
            _syncing = false;
        }

        private void SwatchButton_Click(object sender, RoutedEventArgs e)
        {
            PalettePopup.IsOpen = !PalettePopup.IsOpen;
        }
    }
}
