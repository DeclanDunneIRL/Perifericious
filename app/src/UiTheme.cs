// UiTheme.cs - the "Neon arcade" look: colours (dark + light), the pink -> cyan signature gradients, the glow effects, control
// templates and window chrome. Every token is listed in docs\Design.md. C# 5.
//   Solid brushes (SolidColorBrush, readable with UiTheme.Get): Bg Rail Card Raised Control Hover Press NavSel Stroke StrokeStrong
//     Text TextDim TextFaint TextDecor Track ThumbFill ScrollThumb Focus Good/GoodSoft Warn/WarnSoft Bad/BadSoft Neutral/NeutralSoft
//     Backdrop Accent AccentText AccentSoft Accent2 Violet OnGradient GradHover GradPress MarkBg
//   Gradients (LinearGradientBrush): AccentGradient (horizontal) AccentGradientV (vertical) AccentGradientD (diagonal)
//     AccentLine (thin strokes) AccentArea (soft fill under a curve) WordmarkGradient PageWash (window shell only)
//   Effects (frozen DropShadowEffect): GlowFx (hovered primary button) GlowSoftFx (small active marks)
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Microsoft.Win32;

namespace Perifericious
{
    static class UiTheme
    {
        public static bool IsDark { get; private set; }
        /// <summary>The solid accent of the current theme (text-safe: hot pink in dark, deep pink in light).</summary>
        public static Color AccentColor { get; private set; }
        public static string Forced;   // "light", "dark" or null = follow Windows
        public static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI");
        public static readonly FontFamily DisplayFont = new FontFamily("Segoe UI Variable Display, Segoe UI");
        public static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        /// <summary>Signature colours: hot pink, cyan and electric violet (the gradient runs Pink -> Cyan).</summary>
        public static readonly Color Pink = Color.FromRgb(0xFF, 0x3C, 0xAC), Cyan = Color.FromRgb(0x2B, 0xD2, 0xFF), VioletPop = Color.FromRgb(0x7B, 0x5C, 0xFF);
        /// <summary>Middle stop of the signature gradient (light violet: dark ink text stays >= 5.9:1 across the whole gradient).</summary>
        public static readonly Color GradMid = Color.FromRgb(0xA0, 0x7C, 0xFF);

        static ResourceDictionary res;

        public static void Init(ResourceDictionary appResources)
        {
            res = appResources;
            res.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(StylesXaml));
            // sizes that follow the window width (K.SetCompact swaps them below K.CompactWidth)
            res["ChipPad"] = new Thickness(14, 4, 14, 4);
            res["ChipMinW"] = 44.0;
            res["ChipGap"] = new Thickness(0, 0, 8, 8);
            Apply();
        }

        /// <summary>(Re)reads the Windows light/dark setting and updates every themed brush.</summary>
        public static void Apply()
        {
            bool dark = Forced == "dark" || (Forced != "light" && SystemPrefersDark());
            IsDark = dark;

            if (dark)
            {
                Set("Bg", C(0x0E, 0x0B, 0x1A));
                Set("Rail", C(0x0A, 0x08, 0x14));
                Set("Card", C(0x17, 0x12, 0x30));
                Set("Raised", C(0x21, 0x1A, 0x42));          // popups, menus, tooltips
                Set("Control", C(0x1F, 0x19, 0x3E));
                Set("Hover", Color.FromArgb(0x1A, 0xC8, 0xB4, 0xFF));
                Set("Press", Color.FromArgb(0x10, 0xC8, 0xB4, 0xFF));
                Set("NavSel", C(0x2A, 0x1F, 0x55));
                Set("Stroke", C(0x2A, 0x21, 0x50));
                Set("StrokeStrong", C(0x3D, 0x32, 0x73));
                Set("Text", C(0xF4, 0xF0, 0xFF));
                Set("TextDim", C(0xB9, 0xB0, 0xD9));
                Set("TextFaint", C(0x90, 0x88, 0xB5));   // 5.4:1 on Card (WCAG AA): hints/notes
                Set("TextDecor", C(0x6A, 0x61, 0x92));   // purely decorative text only (version footer)
                Set("Track", C(0x2B, 0x23, 0x50));
                Set("ThumbFill", C(0xFF, 0xFF, 0xFF));
                Set("ScrollThumb", Color.FromArgb(0x50, 0xC8, 0xB4, 0xFF));
                Set("Focus", C(0x2B, 0xD2, 0xFF));
                Set("Good", C(0x3E, 0xE0, 0xA0)); Set("GoodSoft", Color.FromArgb(0x26, 0x3E, 0xE0, 0xA0));
                Set("Warn", C(0xFF, 0xC2, 0x4B)); Set("WarnSoft", Color.FromArgb(0x26, 0xFF, 0xC2, 0x4B));
                Set("Bad", C(0xFF, 0x6B, 0x5E)); Set("BadSoft", Color.FromArgb(0x2A, 0xFF, 0x6B, 0x5E));
                Set("Neutral", C(0x95, 0x8D, 0xBA)); Set("NeutralSoft", Color.FromArgb(0x1F, 0xC8, 0xB4, 0xFF));
                Set("Backdrop", Color.FromArgb(0xB0, 0x05, 0x03, 0x0E));
                Set("Accent", Pink);
                Set("AccentText", C(0x1A, 0x05, 0x26));
                Set("AccentSoft", Color.FromArgb(0x2E, 0xFF, 0x3C, 0xAC));
                Set("Accent2", Cyan);
                Set("Violet", C(0x9C, 0x85, 0xFF));
                Set("MarkBg", C(0x1E, 0x15, 0x42));
                SetGrad("AccentLine", Pink, Cyan, 0, 0, 1, 0);
                SetGrad("AccentArea", Color.FromArgb(0x48, 0xFF, 0x3C, 0xAC), Color.FromArgb(0x48, 0x2B, 0xD2, 0xFF), 0, 0, 1, 0);
                SetGrad3("WordmarkGradient", Pink, C(0xA8, 0x6C, 0xFF), Cyan, 0, 0, 1, 0);
                SetGlow("GlowFx", Pink, 16, 0.6);
                SetGlow("GlowSoftFx", Pink, 8, 0.7);
                AccentColor = Pink;
            }
            else
            {
                Set("Bg", C(0xF6, 0xF3, 0xFF));
                Set("Rail", C(0xEF, 0xEA, 0xFE));
                Set("Card", C(0xFF, 0xFF, 0xFF));
                Set("Raised", C(0xFF, 0xFF, 0xFF));
                Set("Control", C(0xFA, 0xF8, 0xFF));
                Set("Hover", Color.FromArgb(0x10, 0x5B, 0x3D, 0xD6));
                Set("Press", Color.FromArgb(0x1C, 0x5B, 0x3D, 0xD6));
                Set("NavSel", C(0xE4, 0xDB, 0xFF));
                Set("Stroke", C(0xE3, 0xDC, 0xFA));
                Set("StrokeStrong", C(0xCB, 0xC0, 0xF0));
                Set("Text", C(0x1B, 0x14, 0x30));
                Set("TextDim", C(0x57, 0x4D, 0x79));
                Set("TextFaint", C(0x6C, 0x63, 0x90));   // 5.5:1 on white, 5.0:1 on Bg (WCAG AA)
                Set("TextDecor", C(0x9F, 0x97, 0xBF));
                Set("Track", C(0xE6, 0xE0, 0xF8));
                Set("ThumbFill", C(0xFF, 0xFF, 0xFF));
                Set("ScrollThumb", Color.FromArgb(0x55, 0x5B, 0x3D, 0xD6));
                Set("Focus", C(0x08, 0x76, 0x9F));
                Set("Good", C(0x0B, 0x7A, 0x53)); Set("GoodSoft", Color.FromArgb(0x1F, 0x12, 0xB0, 0x7A));
                Set("Warn", C(0x98, 0x56, 0x00)); Set("WarnSoft", Color.FromArgb(0x26, 0xF0, 0xA5, 0x00));
                Set("Bad", C(0xCC, 0x2E, 0x3E)); Set("BadSoft", Color.FromArgb(0x1C, 0xE0, 0x30, 0x40));
                Set("Neutral", C(0x6C, 0x63, 0x90)); Set("NeutralSoft", Color.FromArgb(0x14, 0x3B, 0x2A, 0x80));
                Set("Backdrop", Color.FromArgb(0x73, 0x1B, 0x14, 0x30));
                Set("Accent", C(0xC7, 0x13, 0x7D));
                Set("AccentText", Colors.White);
                Set("AccentSoft", Color.FromArgb(0x1F, 0xFF, 0x3C, 0xAC));
                Set("Accent2", C(0x08, 0x76, 0x9F));
                Set("Violet", C(0x5B, 0x3F, 0xD9));
                Set("MarkBg", C(0x1E, 0x15, 0x42));
                SetGrad("AccentLine", C(0xE0, 0x18, 0x7F), C(0x0F, 0x9B, 0xD0), 0, 0, 1, 0);
                SetGrad("AccentArea", Color.FromArgb(0x30, 0xFF, 0x3C, 0xAC), Color.FromArgb(0x30, 0x2B, 0xD2, 0xFF), 0, 0, 1, 0);
                SetGrad3("WordmarkGradient", C(0xE0, 0x18, 0x7F), C(0x7B, 0x4D, 0xFF), C(0x0F, 0x9B, 0xD0), 0, 0, 1, 0);
                SetGlow("GlowFx", Pink, 14, 0.4);
                SetGlow("GlowSoftFx", Pink, 8, 0.45);
                AccentColor = C(0xC7, 0x13, 0x7D);
            }
            // the signature gradient is the same in both themes; text on it is always dark ink (>= 5.9:1 everywhere on it)
            // (3 stops: a light violet middle keeps the blend saturated instead of a muddy lavender)
            SetGrad3("AccentGradient", Pink, GradMid, Cyan, 0, 0, 1, 0);
            SetGrad3("AccentGradientV", Pink, GradMid, Cyan, 0, 0, 0, 1);
            SetGrad3("AccentGradientD", Pink, GradMid, Cyan, 0, 0, 1, 1);
            // a faint pink/violet wash in the top right of the page area (static, linear: cheap in software rendering)
            var wash = new LinearGradientBrush { StartPoint = new Point(1, 0), EndPoint = new Point(0.3, 0.75) };
            wash.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(dark ? 0x26 : 0x1A), 0xFF, 0x3C, 0xAC), 0));
            wash.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(dark ? 0x12 : 0x0E), 0x7B, 0x5C, 0xFF), 0.45));
            wash.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0x7B, 0x5C, 0xFF), 1));
            wash.Freeze();
            res["PageWash"] = wash;
            Set("OnGradient", C(0x14, 0x06, 0x1F));
            Set("GradHover", Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            Set("GradPress", Color.FromArgb(0x1E, 0x00, 0x00, 0x00));
            var h = Changed; if (h != null) h();
        }

        /// <summary>Raised (UI thread) after the colours were re-read: custom-drawn controls repaint.</summary>
        public static event Action Changed;

        /// <summary>Colour of a solid brush key (Magenta if the key is not a solid brush, e.g. a gradient).</summary>
        public static Color Get(string key)
        {
            var b = res[key] as SolidColorBrush;
            return b == null ? Colors.Magenta : b.Color;
        }

        /// <summary>Any themed brush (solid or gradient) by key, or null.</summary>
        public static Brush Brush(string key) { return res == null ? null : res[key] as Brush; }

        /// <summary>A new frozen pink -> cyan gradient along the given direction (0..1 box coordinates).</summary>
        public static LinearGradientBrush Gradient(double x0, double y0, double x1, double y1)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(x0, y0), EndPoint = new Point(x1, y1) };
            g.GradientStops.Add(new GradientStop(Pink, 0)); g.GradientStops.Add(new GradientStop(GradMid, 0.5)); g.GradientStops.Add(new GradientStop(Cyan, 1));
            g.Freeze();
            return g;
        }

        static void Set(string key, Color c)
        {
            var b = new SolidColorBrush(c); b.Freeze();
            res[key] = b;
        }

        static void SetGrad(string key, Color a, Color b, double x0, double y0, double x1, double y1)
        {
            var g = new LinearGradientBrush(a, b, new Point(x0, y0), new Point(x1, y1)); g.Freeze();
            res[key] = g;
        }

        static void SetGrad3(string key, Color a, Color m, Color b, double x0, double y0, double x1, double y1)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(x0, y0), EndPoint = new Point(x1, y1) };
            g.GradientStops.Add(new GradientStop(a, 0)); g.GradientStops.Add(new GradientStop(m, 0.5)); g.GradientStops.Add(new GradientStop(b, 1));
            g.Freeze();
            res[key] = g;
        }

        static void SetGlow(string key, Color c, double blur, double opacity)
        {
            var e = new DropShadowEffect { Color = c, BlurRadius = blur, ShadowDepth = 0, Opacity = opacity, RenderingBias = RenderingBias.Performance };
            e.Freeze();
            res[key] = e;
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
                Color bg = Get("Rail"), tx = Get("Text"), st = Get("Stroke");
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
        // Radii: cards 16, inputs 10, small rows/menus 8, buttons/chips/switches/tags = pills. Glow (GlowFx/GlowSoftFx) is set
        // only by triggers on hovered/active primary elements; nothing animates continuously.
        const string StylesXaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>

  <!-- keyboard focus ring: shown only for keyboard navigation (FocusVisualStyle), never on mouse clicks -->
  <Style x:Key='FocusRing'>
    <Setter Property='Control.Template'><Setter.Value><ControlTemplate>
      <Border Margin='-3' CornerRadius='19' BorderThickness='2' BorderBrush='{DynamicResource Focus}' SnapsToDevicePixels='True'/>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='FocusRingBox'>
    <Setter Property='Control.Template'><Setter.Value><ControlTemplate>
      <Border Margin='-3' CornerRadius='13' BorderThickness='2' BorderBrush='{DynamicResource Focus}' SnapsToDevicePixels='True'/>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='FocusRingRound'>
    <Setter Property='Control.Template'><Setter.Value><ControlTemplate>
      <Ellipse Margin='-2' StrokeThickness='2' Stroke='{DynamicResource Focus}'/>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='FocusRingInset'>
    <Setter Property='Control.Template'><Setter.Value><ControlTemplate>
      <Border Margin='1' CornerRadius='9' BorderThickness='2' BorderBrush='{DynamicResource Focus}' SnapsToDevicePixels='True'/>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <!-- secondary button: quiet pill (Control fill, hairline border) -->
  <Style x:Key='Btn' TargetType='Button'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='Background' Value='{DynamicResource Control}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource StrokeStrong}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='16,6'/>
    <Setter Property='MinHeight' Value='32'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Grid>
            <Border x:Name='bg' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='16'/>
            <Border x:Name='ov' Background='Transparent' CornerRadius='16'/>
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

  <!-- primary button: the pink -> cyan gradient pill with dark ink text; soft pink glow on hover only -->
  <Style x:Key='AccentBtn' TargetType='Button' BasedOn='{StaticResource Btn}'>
    <Setter Property='Background' Value='{DynamicResource AccentGradient}'/>
    <Setter Property='Foreground' Value='{DynamicResource OnGradient}'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Grid>
            <Border x:Name='bg' Background='{TemplateBinding Background}' CornerRadius='16'/>
            <Border x:Name='ov' Background='Transparent' CornerRadius='16'/>
            <ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='False'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='ov' Property='Background' Value='{DynamicResource GradHover}'/>
              <Setter TargetName='bg' Property='Effect' Value='{DynamicResource GlowFx}'/>
            </Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='bg' Property='Effect' Value='{DynamicResource GlowFx}'/></Trigger>
            <Trigger Property='IsPressed' Value='True'><Setter TargetName='ov' Property='Background' Value='{DynamicResource GradPress}'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter Property='Opacity' Value='0.4'/>
              <Setter TargetName='bg' Property='Effect' Value='{x:Null}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <!-- tertiary: text-only pill in the accent colour -->
  <Style x:Key='GhostBtn' TargetType='Button' BasedOn='{StaticResource Btn}'>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='BorderBrush' Value='Transparent'/>
    <Setter Property='Foreground' Value='{DynamicResource Accent}'/>
    <Setter Property='Padding' Value='12,6'/>
    <Style.Triggers>
      <!-- a disabled icon must not keep the accent tint (it read as active) -->
      <Trigger Property='IsEnabled' Value='False'><Setter Property='Foreground' Value='{DynamicResource TextFaint}'/></Trigger>
    </Style.Triggers>
  </Style>
  <!-- destructive action (delete, remove, reset everything) -->
  <Style x:Key='DangerBtn' TargetType='Button' BasedOn='{StaticResource Btn}'>
    <Setter Property='Background' Value='{DynamicResource BadSoft}'/>
    <Setter Property='BorderBrush' Value='Transparent'/>
    <Setter Property='Foreground' Value='{DynamicResource Bad}'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
  </Style>

  <!-- small overflow menus ('...'): raised surface, theme text, no system chrome -->
  <Style TargetType='ContextMenu'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ContextMenu'>
          <Border Background='{DynamicResource Raised}' BorderBrush='{DynamicResource StrokeStrong}' BorderThickness='1' CornerRadius='12' Padding='4' MinWidth='180'>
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
          <Border x:Name='bd' Background='Transparent' CornerRadius='8' Padding='10,8' MinHeight='32'>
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

  <!-- segmented choice: pill, the chosen one filled with the gradient -->
  <Style x:Key='Chip' TargetType='RadioButton'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='Background' Value='{DynamicResource Control}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource Stroke}'/>
    <Setter Property='Padding' Value='{DynamicResource ChipPad}'/>
    <Setter Property='MinHeight' Value='32'/>
    <Setter Property='MinWidth' Value='{DynamicResource ChipMinW}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RadioButton'>
          <Grid>
            <Border x:Name='bg' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='16'/>
            <Border x:Name='ov' Background='Transparent' CornerRadius='16'/>
            <ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='False'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='ov' Property='Background' Value='{DynamicResource Hover}'/>
              <Setter TargetName='bg' Property='BorderBrush' Value='{DynamicResource StrokeStrong}'/>
            </Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='bg' Property='Background' Value='{DynamicResource AccentGradient}'/>
              <Setter TargetName='bg' Property='BorderBrush' Value='Transparent'/>
              <Setter TargetName='ov' Property='Background' Value='Transparent'/>
              <Setter Property='Foreground' Value='{DynamicResource OnGradient}'/>
            </Trigger>
            <MultiTrigger>
              <MultiTrigger.Conditions><Condition Property='IsChecked' Value='True'/><Condition Property='IsMouseOver' Value='True'/></MultiTrigger.Conditions>
              <Setter TargetName='ov' Property='Background' Value='{DynamicResource GradHover}'/>
            </MultiTrigger>
            <MultiTrigger>
              <MultiTrigger.Conditions><Condition Property='IsEnabled' Value='False'/><Condition Property='IsChecked' Value='False'/></MultiTrigger.Conditions>
              <Setter Property='Opacity' Value='0.55'/>
            </MultiTrigger>
            <MultiTrigger>
              <MultiTrigger.Conditions><Condition Property='IsEnabled' Value='False'/><Condition Property='IsChecked' Value='True'/></MultiTrigger.Conditions>
              <!-- selected but locked: keep the fill (the selection stays readable), just quieter -->
              <Setter Property='Opacity' Value='0.6'/>
            </MultiTrigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='Swatch' TargetType='RadioButton'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Width' Value='32'/>
    <Setter Property='Height' Value='32'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRingRound}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RadioButton'>
          <Grid Background='Transparent'>
            <Ellipse x:Name='ring' Stroke='{DynamicResource AccentGradientD}' StrokeThickness='2.5' Opacity='0'/>
            <Ellipse x:Name='dot' Margin='5' Fill='{TemplateBinding Background}' Stroke='{DynamicResource StrokeStrong}' StrokeThickness='1'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='ring' Property='Opacity' Value='0.45'/></Trigger>
            <Trigger Property='IsChecked' Value='True'><Setter TargetName='ring' Property='Opacity' Value='1'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- nav rail entry: tinted pill + glowing gradient bar when selected -->
  <Style x:Key='Nav' TargetType='RadioButton'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='Height' Value='38'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRingInset}'/>
    <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RadioButton'>
          <Grid>
            <Border x:Name='bg' Background='Transparent' CornerRadius='10'/>
            <Border x:Name='bar' Width='4' Height='20' CornerRadius='2' Background='{DynamicResource AccentGradientV}' HorizontalAlignment='Left' Opacity='0'/>
            <ContentPresenter Margin='14,0,10,0' VerticalAlignment='Center' HorizontalAlignment='Stretch' RecognizesAccessKey='False'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bg' Property='Background' Value='{DynamicResource Hover}'/></Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='bg' Property='Background' Value='{DynamicResource NavSel}'/>
              <Setter TargetName='bar' Property='Opacity' Value='1'/>
              <Setter TargetName='bar' Property='Effect' Value='{DynamicResource GlowSoftFx}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- on/off switch: 44x24 pill (32 tall hit area); on = gradient with a white knob -->
  <Style x:Key='Switch' TargetType='CheckBox'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='CheckBox'>
          <Grid Width='44' Height='32' Background='Transparent'>
            <Border x:Name='pill' Height='24' CornerRadius='12' Background='{DynamicResource Control}' BorderBrush='{DynamicResource StrokeStrong}' BorderThickness='1.5'/>
            <Ellipse x:Name='knob' Width='14' Height='14' Margin='5,0' HorizontalAlignment='Left' Fill='{DynamicResource TextDim}'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='knob' Property='Width' Value='16'/><Setter TargetName='knob' Property='Height' Value='16'/><Setter TargetName='knob' Property='Margin' Value='4,0'/></Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='pill' Property='Background' Value='{DynamicResource AccentGradient}'/>
              <Setter TargetName='pill' Property='BorderBrush' Value='Transparent'/>
              <Setter TargetName='knob' Property='HorizontalAlignment' Value='Right'/>
              <Setter TargetName='knob' Property='Fill' Value='White'/>
              <Setter TargetName='knob' Property='Width' Value='16'/><Setter TargetName='knob' Property='Height' Value='16'/><Setter TargetName='knob' Property='Margin' Value='4,0'/>
            </Trigger>
            <MultiTrigger>
              <MultiTrigger.Conditions><Condition Property='IsChecked' Value='True'/><Condition Property='IsMouseOver' Value='True'/></MultiTrigger.Conditions>
              <Setter TargetName='pill' Property='Effect' Value='{DynamicResource GlowSoftFx}'/>
            </MultiTrigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/><Setter TargetName='pill' Property='Effect' Value='{x:Null}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- plain check box (with a label as content) -->
  <Style TargetType='CheckBox'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='MinHeight' Value='32'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRingBox}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='CheckBox'>
          <Grid Background='Transparent'>
            <Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition/></Grid.ColumnDefinitions>
            <Border x:Name='box' Width='20' Height='20' CornerRadius='6' Background='{DynamicResource Control}' BorderBrush='{DynamicResource StrokeStrong}' BorderThickness='1.5' VerticalAlignment='Center'>
              <TextBlock x:Name='tick' Text='&#xE73E;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='12' HorizontalAlignment='Center' VerticalAlignment='Center' Foreground='{DynamicResource OnGradient}' Visibility='Collapsed'/>
            </Border>
            <ContentPresenter Grid.Column='1' Margin='10,0,0,0' VerticalAlignment='Center' RecognizesAccessKey='False'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='box' Property='BorderBrush' Value='{DynamicResource Accent}'/></Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='box' Property='Background' Value='{DynamicResource AccentGradientD}'/>
              <Setter TargetName='box' Property='BorderBrush' Value='Transparent'/>
              <Setter TargetName='tick' Property='Visibility' Value='Visible'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- plain radio button (with a label as content); chips and nav entries have their own styles -->
  <Style TargetType='RadioButton'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='MinHeight' Value='32'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRingBox}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RadioButton'>
          <Grid Background='Transparent'>
            <Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition/></Grid.ColumnDefinitions>
            <Grid Width='20' Height='20' VerticalAlignment='Center'>
              <Ellipse x:Name='ring' Fill='{DynamicResource Control}' Stroke='{DynamicResource StrokeStrong}' StrokeThickness='1.5'/>
              <Ellipse x:Name='dot' Width='10' Height='10' Fill='{DynamicResource AccentGradientD}' Visibility='Collapsed'/>
            </Grid>
            <ContentPresenter Grid.Column='1' Margin='10,0,0,0' VerticalAlignment='Center' RecognizesAccessKey='False'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='ring' Property='Stroke' Value='{DynamicResource Accent}'/></Trigger>
            <Trigger Property='IsChecked' Value='True'><Setter TargetName='dot' Property='Visibility' Value='Visible'/><Setter TargetName='ring' Property='Stroke' Value='{DynamicResource Accent}'/></Trigger>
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
      <Grid Background='Transparent'><Border x:Name='f' Height='6' CornerRadius='3' Background='{DynamicResource AccentGradient}' VerticalAlignment='Center' Margin='2,0,-4,0'/></Grid>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='VSliderFill' TargetType='RepeatButton'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'>
      <Grid Background='Transparent'><Border Width='6' CornerRadius='3' Background='{DynamicResource AccentGradientV}' HorizontalAlignment='Center'/></Grid>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='SliderBlank' TargetType='RepeatButton'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'><Grid Background='Transparent'/></ControlTemplate></Setter.Value></Setter>
  </Style>
  <!-- round thumb: gradient ring, white centre; a small glow while hovered or dragged -->
  <Style x:Key='SliderThumb' TargetType='Thumb'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Thumb'>
      <Grid Width='20' Height='20' Background='Transparent'>
        <Ellipse x:Name='ring' Fill='{DynamicResource AccentGradientD}'/>
        <Ellipse x:Name='in' Width='8' Height='8' Fill='{DynamicResource ThumbFill}'/>
      </Grid>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='in' Property='Width' Value='10'/><Setter TargetName='in' Property='Height' Value='10'/><Setter TargetName='ring' Property='Effect' Value='{DynamicResource GlowSoftFx}'/></Trigger>
        <Trigger Property='IsDragging' Value='True'><Setter TargetName='in' Property='Width' Value='6'/><Setter TargetName='in' Property='Height' Value='6'/><Setter TargetName='ring' Property='Effect' Value='{DynamicResource GlowSoftFx}'/></Trigger>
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
          <Grid Background='Transparent' MinHeight='32'>
            <Border Height='6' CornerRadius='3' Background='{DynamicResource Track}' VerticalAlignment='Center' Margin='2,0'/>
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
          <Grid Background='Transparent' MinWidth='32'>
            <Border Width='6' CornerRadius='3' Background='{DynamicResource Track}' HorizontalAlignment='Center' Margin='0,2'/>
            <Border Width='12' Height='2' CornerRadius='1' Background='{DynamicResource StrokeStrong}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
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

  <!-- thin rounded scroll bar that widens under the mouse -->
  <Style x:Key='ScrollThumbStyle' TargetType='Thumb'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='Thumb'>
        <Border x:Name='t' Width='4' CornerRadius='3' Background='{DynamicResource ScrollThumb}' HorizontalAlignment='Center'/>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='t' Property='Width' Value='6'/></Trigger>
          <Trigger Property='IsDragging' Value='True'><Setter TargetName='t' Property='Width' Value='6'/><Setter TargetName='t' Property='Background' Value='{DynamicResource AccentGradientV}'/></Trigger>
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
    <Setter Property='BorderBrush' Value='{DynamicResource StrokeStrong}'/>
    <Setter Property='CaretBrush' Value='{DynamicResource Accent}'/>
    <Setter Property='SelectionBrush' Value='{DynamicResource Accent}'/>
    <Setter Property='Padding' Value='10,6'/>
    <Setter Property='MinHeight' Value='32'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border x:Name='b' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='8'>
            <ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='Center' Focusable='False' HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource Neutral}'/></Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource Accent}'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ProgressBar'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Height' Value='6'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ProgressBar'>
          <Grid>
            <Border x:Name='PART_Track' CornerRadius='3' Background='{DynamicResource Track}'/>
            <Border x:Name='PART_Indicator' CornerRadius='3' Background='{DynamicResource AccentGradient}' HorizontalAlignment='Left'/>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='ComboItem' TargetType='ComboBoxItem'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource Text}'/>
    <Setter Property='Padding' Value='14,8'/>
    <Setter Property='MinHeight' Value='32'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBoxItem'>
          <Grid>
            <Border x:Name='b' Background='Transparent' CornerRadius='8'/>
            <Border x:Name='bar' Width='3' Height='16' CornerRadius='1.5' Background='{DynamicResource AccentGradientV}' HorizontalAlignment='Left' Margin='2,0,0,0' Opacity='0'/>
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
    <Setter Property='MinHeight' Value='34'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='MaxDropDownHeight' Value='360'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRingBox}'/>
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
                    <Border x:Name='bd' Background='{DynamicResource Control}' BorderBrush='{DynamicResource StrokeStrong}' BorderThickness='1' CornerRadius='10'/>
                    <Border x:Name='ov' Background='Transparent' CornerRadius='10'/>
                    <TextBlock x:Name='chev' Text='&#xE70D;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='10' HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,14,0' Foreground='{DynamicResource TextDim}'/>
                  </Grid>
                  <ControlTemplate.Triggers>
                    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='ov' Property='Background' Value='{DynamicResource Hover}'/><Setter TargetName='bd' Property='BorderBrush' Value='{DynamicResource Neutral}'/></Trigger>
                    <Trigger Property='IsChecked' Value='True'><Setter TargetName='bd' Property='BorderBrush' Value='{DynamicResource Accent}'/><Setter TargetName='chev' Property='Foreground' Value='{DynamicResource Accent}'/></Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </ToggleButton.Template>
            </ToggleButton>
            <ContentPresenter IsHitTestVisible='False' Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}' Margin='14,0,34,0' VerticalAlignment='Center' HorizontalAlignment='Left' TextBlock.Foreground='{DynamicResource Text}'/>
            <Popup x:Name='PART_Popup' IsOpen='{TemplateBinding IsDropDownOpen}' Placement='Bottom' AllowsTransparency='True' Focusable='False' PopupAnimation='None'>
              <Border MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}' MaxHeight='{TemplateBinding MaxDropDownHeight}' Margin='0,6,8,8' Padding='4' CornerRadius='12' BorderThickness='1' Background='{DynamicResource Raised}' BorderBrush='{DynamicResource StrokeStrong}'>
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
          <Border Background='{DynamicResource Raised}' BorderBrush='{DynamicResource StrokeStrong}' BorderThickness='1' CornerRadius='8' Padding='10,6' MaxWidth='320'>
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

  <!-- list row (Border): transparent, hover tint; K.ListRow builds one -->
  <Style x:Key='ListRow' TargetType='Border'>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='CornerRadius' Value='10'/>
    <Setter Property='Padding' Value='12,8'/>
    <Setter Property='MinHeight' Value='40'/>
    <Style.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter Property='Background' Value='{DynamicResource Hover}'/></Trigger>
    </Style.Triggers>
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
