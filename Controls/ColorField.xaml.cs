using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UserControl = System.Windows.Controls.UserControl;
using Button = System.Windows.Controls.Button;

namespace LibmpvIptvClient.Controls
{
    /// <summary>Compact color editor: preset palette popup plus validated #RRGGBB text input.</summary>
    public partial class ColorField : UserControl
    {
        public static readonly DependencyProperty HexProperty = DependencyProperty.Register(
            nameof(Hex), typeof(string), typeof(ColorField),
            new FrameworkPropertyMetadata("#FFFFFF", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnHexChanged));

        private static readonly string[] PaletteColors =
        {
            "#FFFFFF", "#000000", "#FFD666", "#FF6B6B",
            "#69DB7C", "#4DABF7", "#FFA94D", "#E599F7",
            "#E0E0E0", "#FFFF00", "#00FFFF", "#FF3B30"
        };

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
                var button = new Button
                {
                    Width = 24,
                    Height = 24,
                    Margin = new Thickness(2),
                    Padding = new Thickness(0),
                    ToolTip = hex,
                    Content = new Border
                    {
                        CornerRadius = new CornerRadius(3),
                        Background = new SolidColorBrush(color)
                    }
                };
                button.Click += (_, _) =>
                {
                    SetCurrentValue(HexProperty, hex);
                    PalettePopup.IsOpen = false;
                };
                PaletteGrid.Children.Add(button);
            }
        }

        private void UpdateVisual(string? raw)
        {
            var normalized = SubtitleColorUtil.NormalizeHex(raw, "");
            var valid = normalized.Length == 7;
            _syncing = true;
            try
            {
                if (normalized.Length == 7 && TbHex.Text != normalized) TbHex.Text = normalized;
                if (valid)
                    Swatch.Background = new SolidColorBrush(SubtitleColorUtil.ToMediaColor(normalized));
            }
            finally
            {
                _syncing = false;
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
