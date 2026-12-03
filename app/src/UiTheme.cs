// UiTheme.cs - colours (light/dark + Windows accent), control styles and window chrome. C# 5.
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace OpenPeriph
{
    static class UiTheme
    {
        public static bool IsDark { get; private set; }
        public static Color AccentColor { get; private set; }
        public static string Forced;   // "light", "dark" or null = follow Windows
        public static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI");
        public static readonly FontFamily DisplayFont = new FontFamily("Segoe UI Variable Text, Segoe UI");
        public static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        static ResourceDictionary res;

        public static void Init(ResourceDictionary appResources)
        {
            res = appResources;
            res.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(StylesXaml));
            Apply();
        }

        /// <summary>(Re)reads the Windows theme + accent and updates every themed brush.</summary>
        public static void Apply()
        {
            bool dark = Forced == "dark" || (Forced != "light" && SystemPrefersDark());
            IsDark = dark;
            Color accent = ReadAccent(dark);
            AccentColor = accent;
            double lum = (0.2126 * accent.R + 0.7152 * accent.G + 0.0722 * accent.B) / 255.0;
            Color onAccent = lum > 0.55 ? C(0x10, 0x10, 0x14) : Colors.White;

            if (dark)
            {
                Set("Bg", C(0x1A, 0x1A, 0x1E));
                Set("Card", C(0x23, 0x23, 0x28));
                Set("Control", C(0x2C, 0x2C, 0x32));
                Set("Hover", Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                Set("Press", Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF));
                Set("NavSel", C(0x2A, 0x2A, 0x30));
                Set("Stroke", C(0x33, 0x33, 0x3A));
                Set("StrokeStrong", C(0x48, 0x48, 0x52));
                Set("Text", C(0xF1, 0xF1, 0xF4));
                Set("TextDim", C(0xA6, 0xA6, 0xB0));
                Set("TextFaint", C(0x8E, 0x8E, 0x98));   // >= 4.5:1 on Card (WCAG AA): used for hints/notes
                Set("TextDecor", C(0x70, 0x70, 0x7A));   // purely decorative text only (version footer)
                Set("Track", C(0x3A, 0x3A, 0x42));
                Set("ThumbFill", C(0x2C, 0x2C, 0x32));
                Set("ScrollThumb", Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
                Set("Good", C(0x4A, 0xC2, 0x6B)); Set("GoodSoft", Color.FromArgb(0x24, 0x4A, 0xC2, 0x6B));
                Set("Warn", C(0xE3, 0xA8, 0x37)); Set("WarnSoft", Color.FromArgb(0x24, 0xE3, 0xA8, 0x37));
                Set("Bad", C(0xF2, 0x6D, 0x63)); Set("BadSoft", Color.FromArgb(0x24, 0xF2, 0x6D, 0x63));
                Set("Neutral", C(0x8A, 0x8A, 0x94)); Set("NeutralSoft", Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
                Set("Backdrop", Color.FromArgb(0x99, 0x00, 0x00, 0x00));
                Set("AccentSoft", Color.FromArgb(0x2E, accent.R, accent.G, accent.B));
            }
            else
            {
                Set("Bg", C(0xF4, 0xF4, 0xF6));
                Set("Card", C(0xFF, 0xFF, 0xFF));
                Set("Control", C(0xFA, 0xFA, 0xFB));
                Set("Hover", Color.FromArgb(0x0C, 0x00, 0x00, 0x00));
                Set("Press", Color.FromArgb(0x14, 0x00, 0x00, 0x00));
                Set("NavSel", C(0xE6, 0xE6, 0xEB));
                Set("Stroke", C(0xE2, 0xE2, 0xE7));
                Set("StrokeStrong", C(0xC8, 0xC8, 0xD0));
                Set("Text", C(0x1A, 0x1A, 0x1F));
                Set("TextDim", C(0x5C, 0x5C, 0x66));
                Set("TextFaint", C(0x6E, 0x6E, 0x78));   // >= 4.5:1 on white (WCAG AA)
                Set("TextDecor", C(0x96, 0x96, 0xA0));
                Set("Track", C(0xDC, 0xDC, 0xE3));
                Set("ThumbFill", C(0xFF, 0xFF, 0xFF));
                Set("ScrollThumb", Color.FromArgb(0x50, 0x00, 0x00, 0x00));
                Set("Good", C(0x1A, 0x7F, 0x37)); Set("GoodSoft", Color.FromArgb(0x1F, 0x1A, 0x9F, 0x47));
                Set("Warn", C(0x9A, 0x67, 0x00)); Set("WarnSoft", Color.FromArgb(0x24, 0xD4, 0x9A, 0x10));
                Set("Bad", C(0xC4, 0x2B, 0x1C)); Set("BadSoft", Color.FromArgb(0x1C, 0xC4, 0x2B, 0x1C));
                Set("Neutral", C(0x6E, 0x6E, 0x78)); Set("NeutralSoft", Color.FromArgb(0x12, 0x00, 0x00, 0x00));
                Set("Backdrop", Color.FromArgb(0x55, 0x00, 0x00, 0x00));
                Set("AccentSoft", Color.FromArgb(0x22, accent.R, accent.G, accent.B));
            }
            Set("Accent", accent);
            Set("AccentText", onAccent);
            var h = Changed; if (h != null) h();
        }

        /// <summary>Raised (UI thread) after the colours were re-read: custom-drawn controls repaint.</summary>
        public static event Action Changed;

        public static Color Get(string key)
        {
            var b = res[key] as SolidColorBrush;
            return b == null ? Colors.Magenta : b.Color;
        }

        static void Set(string key, Color c)
        {
            var b = new SolidColorBrush(c); b.Freeze();
            res[key] = b;
        }

        static Color C(byte r, byte g, byte b) { return Color.FromRgb(r, g, b); }

        public static bool SystemPrefersDark()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("AppsUseLightTheme");
                        if (v is int) return (int)v == 0;
                    }
                }
            }
            catch { }
            return false;
        }

        // AccentPalette: 8 RGBA entries, light3, light2, light1, accent, dark1, dark2, dark3, (unused).
        // Windows 11 itself uses light2 on dark backgrounds and dark1 on light backgrounds.
        static Color ReadAccent(bool dark)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
                {
                    var p = k == null ? null : k.GetValue("AccentPalette") as byte[];
                    if (p != null && p.Length >= 32)
                    {
                        int i = (dark ? 1 : 4) * 4;
                        return Color.FromRgb(p[i], p[i + 1], p[i + 2]);
                    }
                }
            }
            catch { }
            try
            {
                var g = SystemParameters.WindowGlassColor;
                if (g.A > 0) return Color.FromRgb(g.R, g.G, g.B);
            }
            catch { }
            return dark ? C(0x60, 0xCD, 0xFF) : C(0x00, 0x5F, 0xB8);
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>Dark/light title bar and (Windows 11) caption colour matching the app background.</summary>
        public static void ApplyChrome(Window w)
        {
            try
            {
                IntPtr h = new WindowInteropHelper(w).Handle;
                if (h == IntPtr.Zero) return;
                int dark = IsDark ? 1 : 0;
                DwmSetWindowAttribute(h, 20, ref dark, 4);            // DWMWA_USE_IMMERSIVE_DARK_MODE
                Color bg = Get("Bg"), tx = Get("Text"), st = Get("Stroke");
                int cap = bg.R | (bg.G << 8) | (bg.B << 16);
                int txt = tx.R | (tx.G << 8) | (tx.B << 16);
                int brd = st.R | (st.G << 8) | (st.B << 16);
                DwmSetWindowAttribute(h, 35, ref cap, 4);             // DWMWA_CAPTION_COLOR (Win11)
                DwmSetWindowAttribute(h, 36, ref txt, 4);             // DWMWA_TEXT_COLOR
                DwmSetWindowAttribute(h, 34, ref brd, 4);             // DWMWA_BORDER_COLOR
            }
            catch { }
        }

        // ------------------------------------------------------------------ control templates
        const string StylesXaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>

  <!-- keyboard focus ring: shown only for keyboard navigation (FocusVisualStyle), never on mouse clicks -->
  <Style x:Key='FocusRing'>
    <Setter Property='Control.Template'><Setter.Value><ControlTemplate>
      <Border Margin='-3' CornerRadius='8' BorderThickness='2' BorderBrush='{DynamicResource Accent}' SnapsToDevicePixels='True'/>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='FocusRingRound'>
    <Setter Property='Control.Template'><Setter.Value><ControlTemplate>
      <Ellipse Margin='-2' StrokeThickness='2' Stroke='{DynamicResource Accent}'/>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='FocusRingInset'>
    <Setter Property='Control.Template'><Setter.Value><ControlTemplate>
      <Border Margin='1' CornerRadius='6' BorderThickness='2' BorderBrush='{DynamicResource Accent}' SnapsToDevicePixels='True'/>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style x:Key='Btn' TargetType='Button'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='Background' Value='{DynamicResource Control}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource Stroke}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='14,6'/>
    <Setter Property='MinHeight' Value='32'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Grid>
            <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='6'/>
            <Border x:Name='ov' Background='Transparent' CornerRadius='6'/>
            <ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='False'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='ov' Property='Background' Value='{DynamicResource Hover}'/></Trigger>
            <Trigger Property='IsPressed' Value='True'><Setter TargetName='ov' Property='Background' Value='{DynamicResource Press}'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='Button' BasedOn='{StaticResource Btn}'/>
  <Style x:Key='AccentBtn' TargetType='Button' BasedOn='{StaticResource Btn}'>
    <Setter Property='Background' Value='{DynamicResource Accent}'/>
    <Setter Property='Foreground' Value='{DynamicResource AccentText}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource Accent}'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
  </Style>
  <Style x:Key='GhostBtn' TargetType='Button' BasedOn='{StaticResource Btn}'>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='BorderBrush' Value='Transparent'/>
    <Setter Property='Foreground' Value='{DynamicResource Accent}'/>
    <Setter Property='Padding' Value='10,6'/>
    <Style.Triggers>
      <!-- a disabled icon must not keep the accent tint (it read as active) -->
      <Trigger Property='IsEnabled' Value='False'><Setter Property='Foreground' Value='{DynamicResource TextFaint}'/></Trigger>
    </Style.Triggers>
  </Style>

  <!-- small overflow menus ('...'): card surface, theme text, no system chrome -->
  <Style TargetType='ContextMenu'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ContextMenu'>
          <Border Background='{DynamicResource Card}' BorderBrush='{DynamicResource StrokeStrong}' BorderThickness='1' CornerRadius='8' Padding='4' MinWidth='180'>
            <StackPanel IsItemsHost='True' KeyboardNavigation.DirectionalNavigation='Cycle'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='MenuItem'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='MenuItem'>
          <Border x:Name='bd' Background='Transparent' CornerRadius='6' Padding='10,7'>
            <Grid>
              <Grid.ColumnDefinitions><ColumnDefinition Width='24'/><ColumnDefinition/></Grid.ColumnDefinitions>
              <ContentPresenter ContentSource='Icon' VerticalAlignment='Center'/>
              <ContentPresenter Grid.Column='1' ContentSource='Header' VerticalAlignment='Center' RecognizesAccessKey='False'/>
            </Grid>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='bd' Property='Background' Value='{DynamicResource Hover}'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Foreground' Value='{DynamicResource TextFaint}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='Chip' TargetType='RadioButton'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='Background' Value='{DynamicResource Control}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource Stroke}'/>
    <Setter Property='Padding' Value='12,4'/>
    <Setter Property='MinHeight' Value='32'/>
    <Setter Property='MinWidth' Value='40'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RadioButton'>
          <Grid>
            <Border x:Name='bg' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='6'/>
            <Border x:Name='ov' Background='Transparent' CornerRadius='6'/>
            <ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='False'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='ov' Property='Background' Value='{DynamicResource Hover}'/></Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='bg' Property='Background' Value='{DynamicResource Accent}'/>
              <Setter TargetName='bg' Property='BorderBrush' Value='{DynamicResource Accent}'/>
              <Setter Property='Foreground' Value='{DynamicResource AccentText}'/>
            </Trigger>
            <MultiTrigger>
              <MultiTrigger.Conditions><Condition Property='IsEnabled' Value='False'/><Condition Property='IsChecked' Value='False'/></MultiTrigger.Conditions>
              <Setter Property='Opacity' Value='0.6'/>
            </MultiTrigger>
            <MultiTrigger>
              <MultiTrigger.Conditions><Condition Property='IsEnabled' Value='False'/><Condition Property='IsChecked' Value='True'/></MultiTrigger.Conditions>
              <!-- selected but locked: keep the fill (the selection stays readable), just quieter -->
              <Setter TargetName='bg' Property='Background' Value='{DynamicResource Accent}'/>
              <Setter TargetName='bg' Property='BorderBrush' Value='{DynamicResource Accent}'/>
              <Setter Property='Foreground' Value='{DynamicResource AccentText}'/>
              <Setter Property='Opacity' Value='0.5'/>
            </MultiTrigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='Swatch' TargetType='RadioButton'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Width' Value='28'/>
    <Setter Property='Height' Value='28'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRingRound}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RadioButton'>
          <Grid Background='Transparent'>
            <Ellipse x:Name='ring' Stroke='{DynamicResource Text}' StrokeThickness='2' Opacity='0'/>
            <Ellipse x:Name='dot' Margin='4.5' Fill='{TemplateBinding Background}' Stroke='{DynamicResource StrokeStrong}' StrokeThickness='1'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='ring' Property='Opacity' Value='0.35'/></Trigger>
            <Trigger Property='IsChecked' Value='True'><Setter TargetName='ring' Property='Opacity' Value='1'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='Nav' TargetType='RadioButton'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='Height' Value='36'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRingInset}'/>
    <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RadioButton'>
          <Grid>
            <Border x:Name='bg' Background='Transparent' CornerRadius='6'/>
            <Border x:Name='bar' Width='3' Height='16' CornerRadius='1.5' Background='{DynamicResource Accent}' HorizontalAlignment='Left' Opacity='0'/>
            <ContentPresenter Margin='12,0,12,0' VerticalAlignment='Center' HorizontalAlignment='Stretch' RecognizesAccessKey='False'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bg' Property='Background' Value='{DynamicResource Hover}'/></Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='bg' Property='Background' Value='{DynamicResource NavSel}'/>
              <Setter TargetName='bar' Property='Opacity' Value='1'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='Switch' TargetType='CheckBox'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='CheckBox'>
          <Grid Width='40' Height='20' Background='Transparent'>
            <Border x:Name='pill' CornerRadius='10' Background='{DynamicResource Control}' BorderBrush='{DynamicResource StrokeStrong}' BorderThickness='1'/>
            <Ellipse x:Name='knob' Width='12' Height='12' Margin='4,0' HorizontalAlignment='Left' Fill='{DynamicResource TextDim}'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='pill' Property='Background' Value='{DynamicResource Accent}'/>
              <Setter TargetName='pill' Property='BorderBrush' Value='{DynamicResource Accent}'/>
              <Setter TargetName='knob' Property='HorizontalAlignment' Value='Right'/>
              <Setter TargetName='knob' Property='Fill' Value='{DynamicResource AccentText}'/>
            </Trigger>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='knob' Property='Width' Value='14'/><Setter TargetName='knob' Property='Height' Value='14'/><Setter TargetName='knob' Property='Margin' Value='3,0'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='SliderFill' TargetType='RepeatButton'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'>
      <Grid Background='Transparent'><Border x:Name='f' Height='4' CornerRadius='2' Background='{DynamicResource Accent}' VerticalAlignment='Center'/></Grid>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='VSliderFill' TargetType='RepeatButton'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'>
      <Grid Background='Transparent'><Border Width='4' CornerRadius='2' Background='{DynamicResource Accent}' HorizontalAlignment='Center'/></Grid>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='SliderBlank' TargetType='RepeatButton'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'><Grid Background='Transparent'/></ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='SliderThumb' TargetType='Thumb'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Thumb'>
      <Grid Width='20' Height='20' Background='Transparent'>
        <Ellipse Fill='{DynamicResource ThumbFill}' Stroke='{DynamicResource StrokeStrong}' StrokeThickness='1'/>
        <Ellipse x:Name='in' Width='10' Height='10' Fill='{DynamicResource Accent}'/>
      </Grid>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='in' Property='Width' Value='12'/><Setter TargetName='in' Property='Height' Value='12'/></Trigger>
        <Trigger Property='IsDragging' Value='True'><Setter TargetName='in' Property='Width' Value='8'/><Setter TargetName='in' Property='Height' Value='8'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style TargetType='Slider'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='IsMoveToPointEnabled' Value='True'/>
    <Setter Property='Focusable' Value='True'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Slider'>
          <Grid Background='Transparent' MinHeight='24'>
            <Border Height='4' CornerRadius='2' Background='{DynamicResource Track}' VerticalAlignment='Center' Margin='2,0'/>
            <Track x:Name='PART_Track'>
              <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource SliderFill}' Command='Slider.DecreaseLarge'/></Track.DecreaseRepeatButton>
              <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource SliderBlank}' Command='Slider.IncreaseLarge'/></Track.IncreaseRepeatButton>
              <Track.Thumb><Thumb Style='{StaticResource SliderThumb}'/></Track.Thumb>
            </Track>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='VSlider' TargetType='Slider'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='IsMoveToPointEnabled' Value='True'/>
    <Setter Property='Orientation' Value='Vertical'/>
    <Setter Property='Focusable' Value='True'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Slider'>
          <Grid Background='Transparent' MinWidth='24'>
            <Border Width='4' CornerRadius='2' Background='{DynamicResource Track}' HorizontalAlignment='Center' Margin='0,2'/>
            <Border Width='10' Height='2' CornerRadius='1' Background='{DynamicResource StrokeStrong}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            <Track x:Name='PART_Track' Orientation='Vertical'>
              <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource SliderBlank}' Command='Slider.DecreaseLarge'/></Track.DecreaseRepeatButton>
              <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource SliderBlank}' Command='Slider.IncreaseLarge'/></Track.IncreaseRepeatButton>
              <Track.Thumb><Thumb Style='{StaticResource SliderThumb}'/></Track.Thumb>
            </Track>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='ScrollThumbStyle' TargetType='Thumb'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='Thumb'>
        <Border x:Name='t' Width='4' CornerRadius='2' Background='{DynamicResource ScrollThumb}' HorizontalAlignment='Center'/>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='t' Property='Width' Value='6'/></Trigger>
          <Trigger Property='IsDragging' Value='True'><Setter TargetName='t' Property='Width' Value='6'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>

  <Style TargetType='ScrollBar'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Width' Value='12'/>
    <Setter Property='MinWidth' Value='12'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ScrollBar'>
          <Grid Background='Transparent'>
            <Track x:Name='PART_Track' IsDirectionReversed='True'>
              <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource SliderBlank}' Command='ScrollBar.PageUpCommand'/></Track.DecreaseRepeatButton>
              <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource SliderBlank}' Command='ScrollBar.PageDownCommand'/></Track.IncreaseRepeatButton>
              <Track.Thumb>
                <Thumb Style='{StaticResource ScrollThumbStyle}'/>
              </Track.Thumb>
            </Track>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='TextBox'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='Background' Value='{DynamicResource Control}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource Stroke}'/>
    <Setter Property='CaretBrush' Value='{DynamicResource Text}'/>
    <Setter Property='SelectionBrush' Value='{DynamicResource Accent}'/>
    <Setter Property='Padding' Value='8,5'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border x:Name='b' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='6'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}' VerticalAlignment='Center' Focusable='False' HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource Accent}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ProgressBar'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Height' Value='4'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ProgressBar'>
          <Grid>
            <Border x:Name='PART_Track' CornerRadius='2' Background='{DynamicResource Track}'/>
            <Border x:Name='PART_Indicator' CornerRadius='2' Background='{DynamicResource Accent}' HorizontalAlignment='Left'/>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='ComboItem' TargetType='ComboBoxItem'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='Padding' Value='12,8'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBoxItem'>
          <Grid>
            <Border x:Name='b' Background='Transparent' CornerRadius='4'/>
            <Border x:Name='bar' Width='3' Height='14' CornerRadius='1.5' Background='{DynamicResource Accent}' HorizontalAlignment='Left' Opacity='0'/>
            <ContentPresenter Margin='{TemplateBinding Padding}' VerticalAlignment='Center' RecognizesAccessKey='False'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource Hover}'/></Trigger>
            <Trigger Property='IsSelected' Value='True'><Setter TargetName='bar' Property='Opacity' Value='1'/><Setter TargetName='b' Property='Background' Value='{DynamicResource NavSel}'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='ComboBox'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='MinHeight' Value='32'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='MaxDropDownHeight' Value='360'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
    <Setter Property='ItemContainerStyle' Value='{StaticResource ComboItem}'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBox'>
          <Grid>
            <ToggleButton Focusable='False' ClickMode='Press' IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
              <ToggleButton.Template>
                <ControlTemplate TargetType='ToggleButton'>
                  <Grid>
                    <Border Background='{DynamicResource Control}' BorderBrush='{DynamicResource Stroke}' BorderThickness='1' CornerRadius='6'/>
                    <Border x:Name='ov' Background='Transparent' CornerRadius='6'/>
                    <TextBlock Text='&#xE70D;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='10' HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,12,0' Foreground='{DynamicResource TextDim}'/>
                  </Grid>
                  <ControlTemplate.Triggers>
                    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='ov' Property='Background' Value='{DynamicResource Hover}'/></Trigger>
                    <Trigger Property='IsChecked' Value='True'><Setter TargetName='ov' Property='Background' Value='{DynamicResource Press}'/></Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </ToggleButton.Template>
            </ToggleButton>
            <ContentPresenter IsHitTestVisible='False' Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}' Margin='12,0,32,0' VerticalAlignment='Center' HorizontalAlignment='Left' TextBlock.Foreground='{DynamicResource Text}'/>
            <Popup x:Name='PART_Popup' IsOpen='{TemplateBinding IsDropDownOpen}' Placement='Bottom' AllowsTransparency='True' Focusable='False' PopupAnimation='None'>
              <Border MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}' MaxHeight='{TemplateBinding MaxDropDownHeight}' Margin='0,4,8,8' Padding='4' CornerRadius='8' BorderThickness='1' Background='{DynamicResource Card}' BorderBrush='{DynamicResource StrokeStrong}'>
                <ScrollViewer CanContentScroll='False'><ItemsPresenter KeyboardNavigation.DirectionalNavigation='Contained'/></ScrollViewer>
              </Border>
            </Popup>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ToolTip'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ToolTip'>
          <Border Background='{DynamicResource Card}' BorderBrush='{DynamicResource StrokeStrong}' BorderThickness='1' CornerRadius='6' Padding='10,6' MaxWidth='320'>
            <ContentPresenter TextBlock.FontSize='12'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='ScrollViewer'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='ScrollViewer'>
        <Grid Background='{TemplateBinding Background}'>
          <Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
          <ScrollContentPresenter x:Name='PART_ScrollContentPresenter' Grid.ColumnSpan='2' Margin='{TemplateBinding Padding}' CanContentScroll='{TemplateBinding CanContentScroll}' CanHorizontallyScroll='False' CanVerticallyScroll='False'/>
          <ScrollBar x:Name='PART_VerticalScrollBar' Grid.Column='1' Margin='0,4,2,4' Minimum='0' Maximum='{TemplateBinding ScrollableHeight}' ViewportSize='{TemplateBinding ViewportHeight}' Value='{Binding VerticalOffset, RelativeSource={RelativeSource TemplatedParent}, Mode=OneWay}' Visibility='{TemplateBinding ComputedVerticalScrollBarVisibility}' Cursor='Arrow'/>
        </Grid>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>

  <Style x:Key='WinStyle' TargetType='Window'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='Window'>
        <Border Background='{TemplateBinding Background}'><AdornerDecorator><ContentPresenter/></AdornerDecorator></Border>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
</ResourceDictionary>";
    }
}
