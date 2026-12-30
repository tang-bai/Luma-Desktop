using System.Runtime.CompilerServices;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;

namespace Luma;

static class Theme
{
    public const double RadiusXs = 4;
    public const double RadiusSm = 8;
    public const double RadiusMd = 10;
    public const double RadiusLg = 14;

    public const string DefaultAccentDarkHex = "#A0CAFD";
    public const string DefaultAccentLightHex = "#3B72E6";

    public static readonly (string Hex, string Name)[] CinemaAccents =
    [
        (DefaultAccentDarkHex, "冰川蓝"),
        ("#3B72E6", "晴空蓝"),
        ("#78A8C8", "雾海蓝"),
        ("#64B8AE", "海沫青"),
        ("#69B896", "苔原绿"),
        ("#8FB88A", "鼠尾草"),
        ("#B4C27C", "橄榄灰"),
        ("#D8B878", "香槟金"),
        ("#D8A66E", "暖琥珀"),
        ("#D6886E", "赤陶橘"),
        ("#D17D7D", "干枯玫瑰"),
        ("#CE8FA3", "烟粉"),
        ("#C48EB8", "莫兰迪紫"),
        ("#A69CE6", "薄雾薰衣草"),
        ("#8E9CE0", "暮光靛"),
        ("#7CA8B8", "青瓷灰"),
        ("#B89F8D", "暖砂棕"),
        ("#B4BCC8", "石板银"),
        ("#9DA5B4", "钛合金灰"),
        ("#D4C5A9", "米绸"),
    ];

    // Dark neutral tokens
    static readonly SolidColorBrush DarkCanvas = new(Color.Parse("#111418"));
    static readonly SolidColorBrush DarkSidebar = new(Color.Parse("#1D2024"));
    static readonly SolidColorBrush DarkSurface = new(Color.Parse("#1C2025"));
    static readonly SolidColorBrush DarkSurfaceHover = new(Color.Parse("#1E212B"));
    static readonly SolidColorBrush DarkSurfaceElevated = new(Color.Parse("#1C1F28"));
    static readonly SolidColorBrush DarkInput = new(Color.Parse("#111319"));
    static readonly SolidColorBrush DarkHairline = new(Color.Parse("#15FFFFFF"));
    static readonly SolidColorBrush DarkHairlineStrong = new(Color.Parse("#2BFFFFFF"));
    static readonly SolidColorBrush DarkInkPrimary = new(Color.Parse("#F3F4F6"));
    static readonly SolidColorBrush DarkInkSecondary = new(Color.Parse("#C0C6CF"));
    static readonly SolidColorBrush DarkInkMuted = new(Color.Parse("#9DA6B2"));
    static readonly SolidColorBrush DarkRatingGold = new(Color.Parse("#F5C451"));
    static readonly SolidColorBrush DarkSuccess = new(Color.Parse("#34D399"));
    static readonly SolidColorBrush DarkWarning = new(Color.Parse("#FBBF24"));
    static readonly SolidColorBrush DarkDanger = new(Color.Parse("#F87171"));

    // Light neutral tokens
    static readonly SolidColorBrush LightCanvas = new(Color.Parse("#F5F6F8"));
    static readonly SolidColorBrush LightSidebar = new(Color.Parse("#ECEEF2"));
    static readonly SolidColorBrush LightSurface = new(Color.Parse("#FFFFFF"));
    static readonly SolidColorBrush LightSurfaceHover = new(Color.Parse("#F0F2F6"));
    static readonly SolidColorBrush LightSurfaceElevated = new(Color.Parse("#FFFFFF"));
    static readonly SolidColorBrush LightInput = new(Color.Parse("#F1F3F7"));
    static readonly SolidColorBrush LightHairline = new(Color.Parse("#14000000"));
    static readonly SolidColorBrush LightHairlineStrong = new(Color.Parse("#28000000"));
    static readonly SolidColorBrush LightInkPrimary = new(Color.Parse("#111318"));
    static readonly SolidColorBrush LightInkSecondary = new(Color.Parse("#5B6270"));
    static readonly SolidColorBrush LightInkMuted = new(Color.Parse("#626C7A"));
    static readonly SolidColorBrush LightRatingGold = new(Color.Parse("#C78A00"));
    static readonly SolidColorBrush LightSuccess = new(Color.Parse("#059669"));
    static readonly SolidColorBrush LightWarning = new(Color.Parse("#D97706"));
    static readonly SolidColorBrush LightDanger = new(Color.Parse("#DC2626"));

    public static readonly BoxShadows CardShadow = new(new BoxShadow
    {
        OffsetX = 0, OffsetY = 4, Blur = 14, Spread = 0, Color = Color.FromArgb(72, 0, 0, 0)
    });

    public static readonly BoxShadows ElevatedShadow = new(new BoxShadow
    {
        OffsetX = 0, OffsetY = 12, Blur = 32, Spread = -2, Color = Color.FromArgb(140, 0, 0, 0)
    });

    static readonly BoxShadows LightCardShadow = new(new BoxShadow
    {
        OffsetX = 0, OffsetY = 2, Blur = 10, Spread = 0, Color = Color.FromArgb(16, 17, 19, 24)
    });

    static readonly BoxShadows LightElevatedShadow = new(new BoxShadow
    {
        OffsetX = 0, OffsetY = 10, Blur = 28, Spread = -2, Color = Color.FromArgb(36, 17, 19, 24)
    });

    public static BoxShadows CardShadowFor(bool light) => light ? LightCardShadow : CardShadow;
    public static BoxShadows ElevatedShadowFor(bool light) => light ? LightElevatedShadow : ElevatedShadow;

    public static string DefaultAccentHex(bool light) => light ? DefaultAccentLightHex : DefaultAccentDarkHex;

    public static IBrush Canvas(bool light) => light ? LightCanvas : DarkCanvas;
    public static IBrush Sidebar(bool light) => light ? LightSidebar : DarkSidebar;
    public static IBrush Surface(bool light) => light ? LightSurface : DarkSurface;
    public static IBrush SurfaceHover(bool light) => light ? LightSurfaceHover : DarkSurfaceHover;
    public static IBrush SurfaceElevated(bool light) => light ? LightSurfaceElevated : DarkSurfaceElevated;
    public static IBrush Input(bool light) => light ? LightInput : DarkInput;
    public static IBrush Hairline(bool light) => light ? LightHairline : DarkHairline;
    public static IBrush HairlineStrong(bool light) => light ? LightHairlineStrong : DarkHairlineStrong;
    public static IBrush InkPrimary(bool light) => light ? LightInkPrimary : DarkInkPrimary;
    public static IBrush InkSecondary(bool light) => light ? LightInkSecondary : DarkInkSecondary;
    public static IBrush InkMuted(bool light) => light ? LightInkMuted : DarkInkMuted;
    public static IBrush RatingGold(bool light) => light ? LightRatingGold : DarkRatingGold;
    public static IBrush Success(bool light) => light ? LightSuccess : DarkSuccess;
    public static IBrush Warning(bool light) => light ? LightWarning : DarkWarning;
    public static IBrush Danger(bool light) => light ? LightDanger : DarkDanger;

    public static Color ParseAccent(string? hex, bool light)
    {
        if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex, out var parsed))
            return parsed;
        return Color.Parse(DefaultAccentHex(light));
    }

    public static Color AccentContrastInk(Color accent)
    {
        static double Linear(byte v)
        {
            double s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        double luminance = 0.2126 * Linear(accent.R) + 0.7152 * Linear(accent.G) + 0.0722 * Linear(accent.B);
        return luminance > 0.45 ? Color.Parse("#0B0C0F") : Color.Parse("#F8FAFC");
    }

    public static Color AdjustBrightness(Color c, double factor)
    {
        static byte Clamp(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
        return Color.FromArgb(c.A, Clamp(c.R * factor), Clamp(c.G * factor), Clamp(c.B * factor));
    }

    public static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        static byte Lerp(byte x, byte y, double w) => (byte)Math.Clamp(Math.Round(x + (y - x) * w), 0, 255);
        return Color.FromArgb(Lerp(a.A, b.A, t), Lerp(a.R, b.R, t), Lerp(a.G, b.G, t), Lerp(a.B, b.B, t));
    }

    public static SolidColorBrush WithAlpha(Color c, byte alpha) => new(Color.FromArgb(alpha, c.R, c.G, c.B));

    sealed record ThemeBundle(ResourceDictionary Resources, Styles Styles);
    static readonly ConditionalWeakTable<TopLevel, ThemeBundle> Applied = new();

    public static void ApplyTheme(TopLevel root, bool light, Color accent)
    {
        if (Applied.TryGetValue(root, out var previous))
        {
            root.Resources.MergedDictionaries.Remove(previous.Resources);
            root.Styles.Remove(previous.Styles);
        }

        var canvas = Canvas(light);
        var sidebar = Sidebar(light);
        var surface = Surface(light);
        var surfaceHover = SurfaceHover(light);
        var surfaceElevated = SurfaceElevated(light);
        var input = Input(light);
        var hairline = Hairline(light);
        var hairlineStrong = HairlineStrong(light);
        var ink = InkPrimary(light);
        var inkSecondary = InkSecondary(light);
        var inkMuted = InkMuted(light);
        var ratingGold = RatingGold(light);
        var success = Success(light);
        var warning = Warning(light);
        var danger = Danger(light);

        var accentInkColor = AccentContrastInk(accent);
        var accentBrush = new SolidColorBrush(accent);
        var accentInkBrush = new SolidColorBrush(accentInkColor);
        var accentHoverColor = Mix(accent, light ? Colors.Black : Colors.White, 0.12);
        var accentPressedColor = Mix(accent, light ? Colors.Black : Colors.White, 0.22);
        var accentHoverBrush = new SolidColorBrush(accentHoverColor);
        var accentPressedBrush = new SolidColorBrush(accentPressedColor);
        var accentTintBrush = WithAlpha(accent, light ? (byte)32 : (byte)42);
        var accentTintStrongBrush = WithAlpha(accent, light ? (byte)48 : (byte)64);
        var accentFocusBorder = WithAlpha(accent, 210);

        var heroPrimaryBg = new SolidColorBrush(light ? Color.Parse("#111318") : Color.Parse("#F4F5F7"));
        var heroPrimaryHoverBg = new SolidColorBrush(light ? Color.Parse("#232730") : Color.Parse("#FFFFFF"));
        var heroPrimaryPressedBg = new SolidColorBrush(light ? Color.Parse("#0B0C0F") : Color.Parse("#DFE2E8"));
        var heroPrimaryFg = new SolidColorBrush(light ? Colors.White : Color.Parse("#0B0C0F"));

        var shadowElevated = ElevatedShadowFor(light);
        var thumbRest = new SolidColorBrush(light ? Color.FromArgb(72, 17, 19, 24) : Color.FromArgb(72, 243, 244, 246));
        var thumbHover = new SolidColorBrush(light ? Color.FromArgb(128, 17, 19, 24) : Color.FromArgb(132, 243, 244, 246));
        var thumbPressed = new SolidColorBrush(light ? Color.FromArgb(170, 17, 19, 24) : Color.FromArgb(180, 243, 244, 246));
        var sliderTrack = new SolidColorBrush(light ? Color.FromArgb(36, 17, 19, 24) : Color.FromArgb(46, 255, 255, 255));
        var sliderTrackHover = new SolidColorBrush(light ? Color.FromArgb(52, 17, 19, 24) : Color.FromArgb(64, 255, 255, 255));
        var sliderThumbBrush = new SolidColorBrush(Colors.White);
        var sliderThumbBorder = new SolidColorBrush(light ? Color.FromArgb(48, 0, 0, 0) : Color.FromArgb(64, 0, 0, 0));
        var disabledBg = WithAlpha(light ? Colors.Black : Colors.White, light ? (byte)8 : (byte)10);

        var res = new ResourceDictionary
        {
            // Luma semantic tokens
            ["LumaCanvas"] = canvas,
            ["LumaSidebar"] = sidebar,
            ["LumaSurface"] = surface,
            ["LumaSurfaceHover"] = surfaceHover,
            ["LumaSurfaceElevated"] = surfaceElevated,
            ["LumaInput"] = input,
            ["LumaHairline"] = hairline,
            ["LumaHairlineStrong"] = hairlineStrong,
            ["LumaInk"] = ink,
            ["LumaInkSecondary"] = inkSecondary,
            ["LumaInkMuted"] = inkMuted,
            ["LumaRatingGold"] = ratingGold,
            ["LumaAccent"] = accentBrush,
            ["LumaAccentInk"] = accentInkBrush,
            ["LumaSuccess"] = success,
            ["LumaWarning"] = warning,
            ["LumaDanger"] = danger,

            // Fluent accent ramp
            ["SystemAccentColor"] = accent,
            ["SystemAccentColorLight1"] = Mix(accent, Colors.White, 0.18),
            ["SystemAccentColorLight2"] = Mix(accent, Colors.White, 0.36),
            ["SystemAccentColorLight3"] = Mix(accent, Colors.White, 0.56),
            ["SystemAccentColorDark1"] = Mix(accent, Colors.Black, 0.18),
            ["SystemAccentColorDark2"] = Mix(accent, Colors.Black, 0.36),
            ["SystemAccentColorDark3"] = Mix(accent, Colors.Black, 0.54),

            // TextBox / TextControl
            ["TextControlBackground"] = input,
            ["TextControlBackgroundPointerOver"] = input,
            ["TextControlBackgroundFocused"] = input,
            ["TextControlBorderBrush"] = hairline,
            ["TextControlBorderBrushPointerOver"] = hairlineStrong,
            ["TextControlBorderBrushFocused"] = accentFocusBorder,
            ["TextControlForeground"] = ink,
            ["TextControlForegroundPointerOver"] = ink,
            ["TextControlForegroundFocused"] = ink,
            ["TextControlPlaceholderForeground"] = inkMuted,
            ["TextControlPlaceholderForegroundPointerOver"] = inkMuted,
            ["TextControlPlaceholderForegroundFocused"] = inkSecondary,
            ["TextControlSelectionHighlightColor"] = accentTintStrongBrush,
            ["TextControlCornerRadius"] = new CornerRadius(RadiusSm),

            // ComboBox
            ["ComboBoxBackground"] = surface,
            ["ComboBoxBackgroundPointerOver"] = surfaceHover,
            ["ComboBoxBackgroundPressed"] = surfaceHover,
            ["ComboBoxBackgroundFocused"] = surface,
            ["ComboBoxBorderBrush"] = hairline,
            ["ComboBoxBorderBrushPointerOver"] = hairlineStrong,
            ["ComboBoxBorderBrushPressed"] = accentFocusBorder,
            ["ComboBoxBorderBrushFocused"] = accentFocusBorder,
            ["ComboBoxForeground"] = ink,
            ["ComboBoxForegroundPointerOver"] = ink,
            ["ComboBoxForegroundPressed"] = ink,
            ["ComboBoxForegroundFocused"] = ink,
            ["ComboBoxPlaceHolderForeground"] = inkMuted,
            ["ComboBoxDropDownBackground"] = surfaceElevated,
            ["ComboBoxDropDownBorderBrush"] = hairline,
            ["ComboBoxDropDownGlyphForeground"] = inkSecondary,
            ["ComboBoxCornerRadius"] = new CornerRadius(RadiusSm),
            ["ComboBoxPopupCornerRadius"] = new CornerRadius(RadiusMd),
            ["ComboBoxItemBackgroundSelected"] = accentTintBrush,
            ["ComboBoxItemBackgroundSelectedPointerOver"] = accentTintStrongBrush,
            ["ComboBoxItemBackgroundPointerOver"] = surfaceHover,
            ["ComboBoxItemForeground"] = ink,
            ["ComboBoxItemForegroundPointerOver"] = ink,
            ["ComboBoxItemForegroundSelected"] = ink,
            ["ComboBoxItemForegroundSelectedPointerOver"] = ink,

            // CheckBox
            ["CheckBoxCheckBackgroundFillChecked"] = accentBrush,
            ["CheckBoxCheckBackgroundFillCheckedPointerOver"] = accentHoverBrush,
            ["CheckBoxCheckBackgroundFillCheckedPressed"] = accentPressedBrush,
            ["CheckBoxCheckBackgroundStrokeChecked"] = accentBrush,
            ["CheckBoxCheckBackgroundStrokeCheckedPointerOver"] = accentHoverBrush,
            ["CheckBoxCheckBackgroundStrokeCheckedPressed"] = accentPressedBrush,
            ["CheckBoxCheckGlyphForegroundChecked"] = accentInkBrush,
            ["CheckBoxCheckGlyphForegroundCheckedPointerOver"] = accentInkBrush,
            ["CheckBoxCheckGlyphForegroundCheckedPressed"] = accentInkBrush,
            ["CheckBoxCheckBackgroundFillUnchecked"] = input,
            ["CheckBoxCheckBackgroundFillUncheckedPointerOver"] = surfaceHover,
            ["CheckBoxCheckBackgroundStrokeUnchecked"] = hairlineStrong,
            ["CheckBoxCheckBackgroundStrokeUncheckedPointerOver"] = accentFocusBorder,
            ["CheckBoxForegroundUnchecked"] = ink,
            ["CheckBoxForegroundUncheckedPointerOver"] = ink,
            ["CheckBoxForegroundChecked"] = ink,
            ["CheckBoxForegroundCheckedPointerOver"] = ink,

            // ToggleSwitch
            ["ToggleSwitchFillOn"] = accentBrush,
            ["ToggleSwitchFillOnPointerOver"] = accentHoverBrush,
            ["ToggleSwitchFillOnPressed"] = accentPressedBrush,
            ["ToggleSwitchStrokeOn"] = accentBrush,
            ["ToggleSwitchStrokeOnPointerOver"] = accentHoverBrush,
            ["ToggleSwitchStrokeOnPressed"] = accentPressedBrush,
            ["ToggleSwitchKnobFillOn"] = accentInkBrush,
            ["ToggleSwitchKnobFillOnPointerOver"] = accentInkBrush,
            ["ToggleSwitchKnobFillOnPressed"] = accentInkBrush,
            ["ToggleSwitchFillOff"] = surfaceHover,
            ["ToggleSwitchFillOffPointerOver"] = surfaceHover,
            ["ToggleSwitchFillOffPressed"] = input,
            ["ToggleSwitchStrokeOff"] = hairlineStrong,
            ["ToggleSwitchStrokeOffPointerOver"] = hairlineStrong,
            ["ToggleSwitchKnobFillOff"] = inkSecondary,
            ["ToggleSwitchKnobFillOffPointerOver"] = ink,
            ["ToggleSwitchContentForeground"] = ink,

            // Slider
            ["SliderTrackValueFill"] = accentBrush,
            ["SliderTrackValueFillPointerOver"] = accentHoverBrush,
            ["SliderTrackValueFillPressed"] = accentPressedBrush,
            ["SliderTrackFill"] = sliderTrack,
            ["SliderTrackFillPointerOver"] = sliderTrackHover,
            ["SliderTrackFillPressed"] = sliderTrackHover,
            ["SliderThumbBackground"] = sliderThumbBrush,
            ["SliderThumbBackgroundPointerOver"] = sliderThumbBrush,
            ["SliderThumbBackgroundPressed"] = sliderThumbBrush,
            ["SliderTrackThemeHeight"] = 3.0,
            ["SliderHorizontalThumbWidth"] = 13.0,
            ["SliderHorizontalThumbHeight"] = 13.0,
            ["SliderVerticalThumbWidth"] = 13.0,
            ["SliderVerticalThumbHeight"] = 13.0,

            // Menus & ToolTips
            ["MenuFlyoutPresenterBackground"] = surfaceElevated,
            ["MenuFlyoutPresenterBorderBrush"] = hairline,
            ["MenuFlyoutItemBackgroundPointerOver"] = surfaceHover,
            ["MenuFlyoutItemBackgroundPressed"] = accentTintBrush,
            ["MenuFlyoutItemForeground"] = ink,
            ["MenuFlyoutItemForegroundPointerOver"] = ink,
            ["ToolTipBackground"] = surfaceElevated,
            ["ToolTipBorderBrush"] = hairline,
            ["ToolTipForeground"] = ink,

            // ScrollBar
            ["ScrollBarThumbFill"] = thumbRest,
            ["ScrollBarThumbFillPointerOver"] = thumbHover,
            ["ScrollBarThumbFillPressed"] = thumbPressed,
            ["ScrollBarTrackFill"] = Brushes.Transparent,
            ["ScrollBarTrackStroke"] = Brushes.Transparent,
            ["ScrollBarSize"] = 8.0,
            ["ScrollBarThumbThickness"] = 5.0,

            // Button / RepeatButton disabled & spinner states
            ["ButtonBackgroundDisabled"] = disabledBg,
            ["ButtonForegroundDisabled"] = inkMuted,
            ["ButtonBorderBrushDisabled"] = hairline,
            ["RepeatButtonBackground"] = Brushes.Transparent,
            ["RepeatButtonBackgroundPointerOver"] = surfaceHover,
            ["RepeatButtonBackgroundPressed"] = input,
            ["RepeatButtonBackgroundDisabled"] = Brushes.Transparent,
            ["RepeatButtonForeground"] = inkSecondary,
            ["RepeatButtonForegroundPointerOver"] = ink,
            ["RepeatButtonForegroundPressed"] = ink,
            ["RepeatButtonForegroundDisabled"] = inkMuted,
            ["RepeatButtonBorderBrush"] = Brushes.Transparent,
            ["RepeatButtonBorderBrushPointerOver"] = hairline,
            ["RepeatButtonBorderBrushDisabled"] = Brushes.Transparent,

            // Separator
            ["SystemControlForegroundBaseLowBrush"] = hairline,
            ["SeparatorBackground"] = hairline,
        };

        var styles = new Styles();

        // ComboBox
        styles.Add(new Style(x => x.OfType<ComboBox>())
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, surface),
                new Setter(TemplatedControl.BorderBrushProperty, hairline),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1)),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(RadiusSm)),
                new Setter(TemplatedControl.ForegroundProperty, ink),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(12, 7)),
                new Setter(InputElement.CursorProperty, new Cursor(StandardCursorType.Hand)),
            }
        });
        styles.Add(new Style(x => x.OfType<ComboBox>().Class(":pointerover"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, surfaceHover),
                new Setter(TemplatedControl.BorderBrushProperty, hairlineStrong),
            }
        });
        styles.Add(new Style(x => x.OfType<ComboBox>().Class(":focus-within"))
        {
            Setters = { new Setter(TemplatedControl.BorderBrushProperty, accentFocusBorder) }
        });
        styles.Add(new Style(x => x.OfType<ComboBox>().Template().OfType<Border>().Name("PopupBorder"))
        {
            Setters =
            {
                new Setter(Border.BackgroundProperty, surfaceElevated),
                new Setter(Border.BorderBrushProperty, hairline),
                new Setter(Border.BorderThicknessProperty, new Thickness(1)),
                new Setter(Border.CornerRadiusProperty, new CornerRadius(RadiusMd)),
                new Setter(Border.PaddingProperty, new Thickness(4)),
                new Setter(Border.BoxShadowProperty, shadowElevated),
            }
        });
        styles.Add(new Style(x => x.OfType<ComboBoxItem>())
        {
            Setters =
            {
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(6)),
                new Setter(Layoutable.MarginProperty, new Thickness(2, 1)),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(10, 7)),
                new Setter(TemplatedControl.ForegroundProperty, ink),
            }
        });

        // TextBox
        styles.Add(new Style(x => x.OfType<TextBox>())
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, input),
                new Setter(TemplatedControl.BorderBrushProperty, hairline),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1)),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(RadiusSm)),
                new Setter(TemplatedControl.ForegroundProperty, ink),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(12, 8)),
            }
        });
        styles.Add(new Style(x => x.OfType<TextBox>().Class(":pointerover"))
        {
            Setters = { new Setter(TemplatedControl.BorderBrushProperty, hairlineStrong) }
        });
        styles.Add(new Style(x => x.OfType<TextBox>().Class(":focus"))
        {
            Setters = { new Setter(TemplatedControl.BorderBrushProperty, accentFocusBorder) }
        });

        // NumericUpDown
        styles.Add(new Style(x => x.OfType<NumericUpDown>())
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, input),
                new Setter(TemplatedControl.BorderBrushProperty, hairline),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1)),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(RadiusSm)),
                new Setter(TemplatedControl.ForegroundProperty, ink),
            }
        });
        styles.Add(new Style(x => x.OfType<NumericUpDown>().Class(":focus-within"))
        {
            Setters = { new Setter(TemplatedControl.BorderBrushProperty, accentFocusBorder) }
        });
        styles.Add(new Style(x => x.OfType<NumericUpDown>().Template().OfType<RepeatButton>())
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                new Setter(TemplatedControl.BorderBrushProperty, Brushes.Transparent),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                new Setter(TemplatedControl.ForegroundProperty, inkSecondary),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(4)),
            }
        });
        styles.Add(new Style(x => x.OfType<NumericUpDown>().Template().OfType<RepeatButton>().Class(":pointerover"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, surfaceHover),
                new Setter(TemplatedControl.ForegroundProperty, ink),
            }
        });
        styles.Add(new Style(x => x.OfType<NumericUpDown>().Template().OfType<TextBox>())
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
            }
        });
        styles.Add(new Style(x => x.OfType<NumericUpDown>().Template().OfType<RepeatButton>().Class(":disabled"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                new Setter(TemplatedControl.ForegroundProperty, inkMuted),
                new Setter(Visual.OpacityProperty, 0.45),
            }
        });

        // CheckBox
        styles.Add(new Style(x => x.OfType<CheckBox>())
        {
            Setters =
            {
                new Setter(TemplatedControl.ForegroundProperty, ink),
                new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center),
            }
        });
        styles.Add(new Style(x => x.OfType<CheckBox>().Template().OfType<Border>().Name("NormalRectangle"))
        {
            Setters =
            {
                new Setter(Layoutable.WidthProperty, 18.0),
                new Setter(Layoutable.HeightProperty, 18.0),
                new Setter(Layoutable.VerticalAlignmentProperty, VerticalAlignment.Center),
                new Setter(Layoutable.HorizontalAlignmentProperty, HorizontalAlignment.Center),
                new Setter(Border.CornerRadiusProperty, new CornerRadius(5)),
            }
        });
        styles.Add(new Style(x => x.OfType<CheckBox>().Template().OfType<Avalonia.Controls.Shapes.Path>().Name("CheckGlyph"))
        {
            Setters =
            {
                new Setter(Layoutable.WidthProperty, 10.0),
                new Setter(Layoutable.HeightProperty, 10.0),
                new Setter(Layoutable.VerticalAlignmentProperty, VerticalAlignment.Center),
                new Setter(Layoutable.HorizontalAlignmentProperty, HorizontalAlignment.Center),
                new Setter(Avalonia.Controls.Shapes.Shape.StretchProperty, Stretch.Uniform),
            }
        });
        styles.Add(new Style(x => x.OfType<CheckBox>().Template().OfType<Grid>().Name("PART_Border"))
        {
            Setters =
            {
                new Setter(Layoutable.VerticalAlignmentProperty, VerticalAlignment.Center),
            }
        });
        styles.Add(new Style(x => x.OfType<CheckBox>().Template().OfType<ContentPresenter>().Name("ContentPresenter"))
        {
            Setters =
            {
                new Setter(Layoutable.VerticalAlignmentProperty, VerticalAlignment.Center),
            }
        });

        // Slider: slim 3px track + crisp 13px white thumb
        styles.Add(new Style(x => x.OfType<Slider>().Template().OfType<Thumb>())
        {
            Setters =
            {
                new Setter(Layoutable.WidthProperty, 13.0),
                new Setter(Layoutable.HeightProperty, 13.0),
                new Setter(TemplatedControl.BackgroundProperty, sliderThumbBrush),
                new Setter(TemplatedControl.BorderBrushProperty, sliderThumbBorder),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1)),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(7)),
                new Setter(InputElement.CursorProperty, new Cursor(StandardCursorType.Hand)),
            }
        });
        styles.Add(new Style(x => x.OfType<Slider>().Class(":horizontal").Template().OfType<Border>().Name("TrackBackground"))
        {
            Setters =
            {
                new Setter(Layoutable.HeightProperty, 3.0),
                new Setter(Border.CornerRadiusProperty, new CornerRadius(2)),
            }
        });

        // ContextMenu & MenuFlyoutPresenter
        foreach (var type in new[] { typeof(ContextMenu), typeof(MenuFlyoutPresenter) })
        {
            styles.Add(new Style(x => x.OfType(type))
            {
                Setters =
                {
                    new Setter(TemplatedControl.BackgroundProperty, surfaceElevated),
                    new Setter(TemplatedControl.BorderBrushProperty, hairline),
                    new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1)),
                    new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(RadiusMd)),
                    new Setter(TemplatedControl.PaddingProperty, new Thickness(4)),
                }
            });
        }
        styles.Add(new Style(x => x.OfType<MenuItem>())
        {
            Setters =
            {
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(6)),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(10, 7)),
                new Setter(TemplatedControl.ForegroundProperty, ink),
                new Setter(Layoutable.MarginProperty, new Thickness(2, 1)),
            }
        });
        styles.Add(new Style(x => x.OfType<MenuItem>().Class(":selected"))
        {
            Setters = { new Setter(TemplatedControl.BackgroundProperty, surfaceHover) }
        });

        // ToolTip
        styles.Add(new Style(x => x.OfType<ToolTip>())
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, surfaceElevated),
                new Setter(TemplatedControl.BorderBrushProperty, hairline),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1)),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(6)),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(10, 6)),
                new Setter(TemplatedControl.ForegroundProperty, ink),
                new Setter(TextBlock.FontSizeProperty, 12.5),
            }
        });

        // ScrollBar
        styles.Add(new Style(x => x.OfType<ScrollBar>().Template().OfType<Thumb>())
        {
            Setters =
            {
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(4)),
                new Setter(TemplatedControl.BackgroundProperty, thumbRest),
            }
        });
        styles.Add(new Style(x => x.OfType<ScrollBar>().Class(":pointerover").Template().OfType<Thumb>())
        {
            Setters = { new Setter(TemplatedControl.BackgroundProperty, thumbHover) }
        });

        // Separator
        styles.Add(new Style(x => x.OfType<Separator>())
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, hairline),
                new Setter(Layoutable.HeightProperty, 1.0),
                new Setter(Layoutable.MarginProperty, new Thickness(0, 6)),
            }
        });

        // Reusable Luma button classes with crisp hover, pressed & disabled feedback
        void AddBtnHover(Styles s, string cls, IBrush bg, IBrush hoverBg, IBrush pressBg, IBrush fg, IBrush? hoverFg = null, IBrush? border = null, IBrush? hoverBorder = null, bool ghost = false)
        {
            var baseStyle = new Style(x => x.OfType<Button>().Class(cls))
            {
                Setters =
                {
                    new Setter(TemplatedControl.BackgroundProperty, bg),
                    new Setter(TemplatedControl.ForegroundProperty, fg),
                    new Setter(TemplatedControl.BorderBrushProperty, border ?? Brushes.Transparent),
                    new Setter(TemplatedControl.BorderThicknessProperty, border != null ? new Thickness(1) : new Thickness(0)),
                }
            };
            s.Add(baseStyle);
            var over = new Style(x => x.OfType<Button>().Class(cls).Class(":pointerover").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
            {
                Setters =
                {
                    new Setter(ContentPresenter.BackgroundProperty, hoverBg),
                    new Setter(ContentPresenter.ForegroundProperty, hoverFg ?? fg),
                }
            };
            if (hoverBorder != null)
                over.Setters.Add(new Setter(ContentPresenter.BorderBrushProperty, hoverBorder));
            s.Add(over);

            var pressed = new Style(x => x.OfType<Button>().Class(cls).Class(":pressed").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
            {
                Setters =
                {
                    new Setter(ContentPresenter.BackgroundProperty, pressBg),
                    new Setter(ContentPresenter.ForegroundProperty, hoverFg ?? fg),
                }
            };
            s.Add(pressed);

            s.Add(new Style(x => x.OfType<Button>().Class(cls).Class(":disabled"))
            {
                Setters = { new Setter(Visual.OpacityProperty, 0.65) }
            });
            s.Add(new Style(x => x.OfType<Button>().Class(cls).Class(":disabled").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
            {
                Setters =
                {
                    new Setter(ContentPresenter.BackgroundProperty, ghost ? Brushes.Transparent : surfaceHover),
                    new Setter(ContentPresenter.ForegroundProperty, inkSecondary),
                    new Setter(ContentPresenter.BorderBrushProperty, ghost ? Brushes.Transparent : hairline),
                }
            });
        }

        AddBtnHover(styles, "luma-btn", surface, surfaceHover, input, ink, ink, hairline, hairlineStrong);
        AddBtnHover(styles, "luma-btn-accent", accentBrush, accentHoverBrush, accentPressedBrush, accentInkBrush, accentInkBrush);
        AddBtnHover(styles, "luma-btn-hero", heroPrimaryBg, heroPrimaryHoverBg, heroPrimaryPressedBg, heroPrimaryFg, heroPrimaryFg);
        AddBtnHover(styles, "luma-btn-ghost", Brushes.Transparent, surfaceHover, input, inkSecondary, ink, ghost: true);

        root.Resources.MergedDictionaries.Add(res);
        root.Styles.Add(styles);
        Applied.AddOrUpdate(root, new ThemeBundle(res, styles));
    }
}
