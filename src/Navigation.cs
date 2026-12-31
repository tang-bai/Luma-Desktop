using Avalonia.Automation;
using Avalonia.Controls.Templates;
using Avalonia.VisualTree;

namespace Luma;

partial class MainWindow
{
    bool Phone => Bounds.Width < 760;
    bool phoneLayout;
    bool isFullPage;
    string sectionName = "首页";
    readonly Grid shellRoot = new();
    Button? sidebarToggleButton;
    Border? sidebarToggleChrome;
    static readonly Dictionary<string, Geometry> shapes = new();
    static Bitmap? brandLogo;
    static bool brandLogoTried;

    bool SidebarCollapsed => vm.Db.Get("sidebar-collapsed") == "1";
    double SidebarWidth => SidebarCollapsed ? 68 : 220;

    static Bitmap? GetBrandLogo()
    {
        if (brandLogoTried) return brandLogo;
        brandLogoTried = true;
        try
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "logo.png");
            if (File.Exists(path)) brandLogo = new Bitmap(path);
        }
        catch
        {
            brandLogo = null;
        }
        return brandLogo;
    }

    static bool IsInteractive(object? source)
    {
        if (source is not Visual v) return false;
        for (Visual? cur = v; cur != null; cur = cur.GetVisualParent())
        {
            if (cur is Button or TextBox or ComboBox or Slider or CheckBox or ToggleSwitch or NumericUpDown or MenuItem or ScrollBar or Thumb)
                return true;
        }
        return false;
    }

    bool TryDragWindow(PointerPressedEventArgs e)
    {
        if (e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || IsInteractive(e.Source))
            return false;
        var pt = e.GetPosition(this);
        if (pt.Y <= 38 && pt.X >= Bounds.Width - 140)
            return false;
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            e.Handled = true;
            return true;
        }
        BeginMoveDrag(e);
        e.Handled = true;
        return true;
    }

    void WireDrag(Control control)
    {
        control.PointerPressed += (_, e) => TryDragWindow(e);
    }

    Control Glyph(string name, double size = 21, IBrush? tint = null)
    {
        if (!shapes.TryGetValue(name, out var data))
        {
            data = Geometry.Parse(SymbolPath(name));
            shapes.Add(name, data);
        }
        return new PathIcon
        {
            Data = data,
            Foreground = tint ?? Ink,
            Width = size,
            Height = size,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
    }

    enum FlatMotion { None, Text, Icon }

    Button Flat(Control content, Action action, string? tip = null, bool hoverFill = true, FlatMotion motion = FlatMotion.None)
    {
        var b = Btn("", action);
        b.Content = null;
        b.Background = Brushes.Transparent;
        b.BorderThickness = new(0);
        b.Padding = new(0);
        b.Classes.Clear();
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.VerticalContentAlignment = VerticalAlignment.Stretch;
        b.Template = new FuncControlTemplate<Button>((button, _) =>
        {
            var border = new Border { Child = content, Background = Brushes.Transparent, CornerRadius = button.CornerRadius };
            button.PropertyChanged += (_, e) =>
            {
                if (e.Property == Button.CornerRadiusProperty) border.CornerRadius = button.CornerRadius;
            };
            if (motion != FlatMotion.None) AnimateButton(button, border, icon: motion == FlatMotion.Icon);
            if (hoverFill)
            {
                button.PointerEntered += (_, _) => border.Background = light ? B("#0E000000") : B("#12FFFFFF");
                button.PointerExited += (_, _) => border.Background = Brushes.Transparent;
            }
            button.GotFocus += (_, e) =>
            {
                if (e.NavigationMethod == NavigationMethod.Tab)
                    border.Background = light ? B("#18000000") : B("#1FFFFFFF");
            };
            button.LostFocus += (_, _) => border.Background = Brushes.Transparent;
            return border;
        });
        if (tip != null)
        {
            ToolTip.SetTip(b, tip);
            b.SetValue(AutomationProperties.NameProperty, tip);
        }
        return b;
    }

    Button IconBtn(string name, string tip, Action click, double size = 20, IBrush? color = null, bool animate = true)
    {
        var button = Flat(Glyph(name, size, color), click, tip, motion: animate ? FlatMotion.Icon : FlatMotion.None);
        button.Width = button.Height = 36;
        button.CornerRadius = new(18);
        button.VerticalAlignment = VerticalAlignment.Center;
        return button;
    }

    void Shell()
    {
        Reset();
        history.Clear();
        current = null;
        isFullPage = false;
        shellRoot.Children.Clear();
        body.Child = scroll;
        frame.Children.Add(shellRoot);
        frame.Children.Add(notice);
        LayoutShell();
        SizeChanged -= Adapt;
        SizeChanged += Adapt;
    }

    void Adapt(object? sender, SizeChangedEventArgs e)
    {
        if (shellRoot.Parent == null || phoneLayout == Phone) return;
        LayoutShell();
        if (current != null) Go(current, false,scroll.Offset);
    }

    void ToggleSidebar()
    {
        vm.Db.Put("sidebar-collapsed", SidebarCollapsed ? "0" : "1");
        if (!Phone && !isFullPage)
            shellRoot.ColumnDefinitions = new($"{SidebarWidth},*");
        Sidebar(sectionName);
    }

    void LayoutShell()
    {
        phoneLayout = Phone;
        shellRoot.Children.Clear();
        nav.ClearValue(WidthProperty);
        nav.ClearValue(HeightProperty);
        nav.Margin=default;
        nav.CornerRadius=default;
        nav.BoxShadow=default;
        nav.HorizontalAlignment=HorizontalAlignment.Stretch;
        nav.VerticalAlignment=VerticalAlignment.Stretch;
        nav.ZIndex=AndroidLayout?5:0;
        if (AndroidLayout)
        {
            shellRoot.ColumnDefinitions = new("*");
            shellRoot.RowDefinitions = new("*");
            Grid.SetRow(nav,0); Grid.SetColumn(nav,0);
            Grid.SetRow(body,0); Grid.SetColumn(body,0);
        }
        else if (Phone)
        {
            shellRoot.ColumnDefinitions = new("*");
            shellRoot.RowDefinitions = new(isFullPage ? "*,0" : "*,64");
            Grid.SetRow(nav, 1);
            Grid.SetColumn(nav, 0);
            Grid.SetRow(body, 0);
            Grid.SetColumn(body, 0);
        }
        else
        {
            shellRoot.ColumnDefinitions = new(isFullPage ? "0,*" : $"{SidebarWidth},*");
            shellRoot.RowDefinitions = new("*");
            Grid.SetRow(nav, 0);
            Grid.SetColumn(nav, 0);
            Grid.SetRow(body, 0);
            Grid.SetColumn(body, 1);
        }
        shellRoot.Children.Add(nav);
        shellRoot.Children.Add(body);
        Sidebar(sectionName);
    }

    void FullPage(bool full)
    {
        isFullPage = full;
        nav.IsVisible = !full;
        if(AndroidLayout)return;
        if (Phone)
        {
            shellRoot.ColumnDefinitions = new("*");
            shellRoot.RowDefinitions = new(full ? "*,0" : "*,64");
        }
        else
        {
            shellRoot.ColumnDefinitions = new(full ? "0,*" : $"{SidebarWidth},*");
            shellRoot.RowDefinitions = new("*");
        }
    }

    void MobileDock()
    {
        nav.HorizontalAlignment=HorizontalAlignment.Center;
        nav.VerticalAlignment=VerticalAlignment.Bottom;
        nav.Margin=new(0,0,0,18);
        nav.Background=Brushes.Transparent;
        nav.BorderThickness=new(0);
        nav.CornerRadius=default;
        nav.Padding=default;
        nav.BoxShadow=default;
        var dock=Row(4);
        void Icon(string label,string icon,Func<Task> view,bool active){
            var button=IconBtn(icon,label,()=>{if(current==view)scroll.Offset=default;
                else if(view==Home){history.Clear();Go(Home,false);}
                else Go(view);},22,active?Accent:Ink,animate:false);
            button.Name=label switch{"首页"=>"DockHome","收藏"=>"DockFavorites",_=>"DockSearch"};
            button.Width=52;button.Height=46;button.CornerRadius=new(23);
            dock.Children.Add(new Border{CornerRadius=new(23),ClipToBounds=true,Background=active?PrefTint(.23):Brushes.Transparent,Child=button});
        }
        Icon("首页","emby_home",Home,sectionName is not ("搜索" or "收藏"));
        Icon("搜索","emby_search",SearchPage,sectionName=="搜索");
        Icon("收藏","emby_favorite",FavoritesPage,sectionName=="收藏");
        var shadowLayer=new Border{
            CornerRadius=new(36),
            Background=light?B("#F0FFFFFF"):B("#EB14171F"),
            BorderBrush=HairlineStrong,
            BorderThickness=new(1),
            BoxShadow=ElevatedShadow,
            IsHitTestVisible=false
        };
        var contentLayer=new Border{
            CornerRadius=new(36),
            Padding=new(8),
            Child=dock
        };
        nav.Child=new Grid{Children={shadowLayer,contentLayer}};
    }

    void Sidebar(string? section = null)
    {
        if (section != null)
        {
            sectionName = section;
        }
        else
        {
            if (current == Home) sectionName = "首页";
            else if (current == Settings) sectionName = "设置";
            else if (current == SearchPage) sectionName = "搜索";
            else if (current == DownloadPage) sectionName = "离线下载";
            else if (current == LibrariesPage) sectionName = "媒体库";
        }

        if(AndroidLayout){
            MobileDock();
            return;
        }
        nav.Padding=default;
        nav.Background = SidebarBg;
        nav.BorderBrush = Hairline;

        if (Phone)
        {
            nav.Width = double.NaN;
            nav.BorderThickness = new(0, 1, 0, 0);
            var tabs = new (string name, string key, string glyph, Func<Task> open)[]
            {
                ("首页", "首页", "emby_home", Home),
                ("搜索", "搜索", "emby_search", SearchPage),
                ("收藏", "收藏", "emby_favorite", FavoritesPage),
                ("下载", "离线下载", "download", DownloadPage),
                ("设置", "设置", "settings", Settings),
            };
            var bar = new UniformGrid { Rows = 1, Columns = tabs.Length, VerticalAlignment = VerticalAlignment.Stretch };
            foreach (var tab in tabs)
            {
                bool active = sectionName == tab.key || (tab.key == "首页" && sectionName.StartsWith("lib:"));
                var indicator = new Border
                {
                    Width = 22,
                    Height = 2.5,
                    CornerRadius = new(2),
                    Background = active ? Accent : Brushes.Transparent,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new(0, 0, 0, 5)
                };
                var icon = Glyph(tab.glyph, 18, active ? Accent : Dim);
                var label = T(tab.name, 12, active ? Ink : Dim, active);
                label.HorizontalAlignment = HorizontalAlignment.Center;
                var stack = Stack(2, indicator, icon, label);
                stack.VerticalAlignment = VerticalAlignment.Center;
                var btn = Flat(stack, () => Go(tab.open), tab.name);
                btn.HorizontalAlignment = HorizontalAlignment.Stretch;
                btn.VerticalAlignment = VerticalAlignment.Stretch;
                bar.Children.Add(btn);
            }
            nav.Child = bar;
            return;
        }

        bool collapsed = SidebarCollapsed;
        nav.Width = double.NaN;
        nav.BorderThickness = new(0, 0, 1, 0);

        var activeBg = Luma.Theme.WithAlpha(AccentColor, light ? (byte)34 : (byte)42);
        var activeInk = new SolidColorBrush(Luma.Theme.Mix(AccentColor,
            light ? Colors.Black : Colors.White, light ? .42 : .32));
        var outline = Luma.Theme.WithAlpha(AccentColor, 110);
        var searchBg = light ? Surface : B("#0FFFFFFF");
        var hoverBg = light ? B("#09000000") : B("#0CFFFFFF");

        Control NavItem(string label, string glyph, bool active, Action click, bool search = false)
        {
            var ink = active ? activeInk : search ? Ink : Dim;
            var outlinePath = glyph switch
            {
                "emby_search" => "M17 9A8 8 0 1 1 1 9A8 8 0 1 1 17 9ZM15 15L20 20",
                "emby_home" => "M2 8L10 1Q11 0 12 1L20 8Q21 9 21 11L20 19Q20 21 18 21H4Q2 21 2 19L1 11Q1 9 2 8ZM10 14V19H12V14Z",
                "video_library" => "M5 1H18Q20 1 20 3V21H5Q1 21 1 17V5Q1 1 5 1ZM1 17Q1 13 5 13H20M6 6H16M6 9H13",
                "emby_favorite" => "M11 20C8 18 1 13 1 7C1 1 8 0 11 4C14 0 21 1 21 7C21 13 14 18 11 20Z",
                "series" or "movie" => "M5 1H17Q21 1 21 5V17Q21 21 17 21H5Q1 21 1 17V5Q1 1 5 1ZM6 1V21M16 1V21M1 6H6M16 6H21M1 11H21M1 16H6M16 16H21",
                _ => null
            };
            Control icon = outlinePath == null ? Glyph(glyph, 20, ink) : new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(outlinePath), Stretch = Stretch.Uniform,
                Stroke = ink, StrokeThickness = 1.4,
                Fill = active && glyph == "emby_home" ? ink : null,
                Width = search ? 18 : 21, Height = search ? 18 : 21,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
            };
            Control content = icon;
            if (!collapsed)
            {
                icon.Margin = search ? new(14, 0, 14, 0) : new(20, 0, 15, 0);
                var text = T(label, 16, ink, false, 1, active ? FontWeight.SemiBold : FontWeight.Normal);
                text.Margin = new(0, 0, 10, 0);
                content = Pair(icon, text, "Auto,*");
            }
            var inset = search && !collapsed ? 12 : 8;
            var face = new Border
            {
                Child = content,
                Background = active ? activeBg : search ? searchBg : Brushes.Transparent,
                CornerRadius = new(search ? 12 : 16),
                BorderThickness = new(1.5),
                BorderBrush = search && !active ? Hairline : Brushes.Transparent
            };
            var btn = new Button
            {
                Height = collapsed ? 48 : search ? 60 : 52,
                Margin = new(inset, 0, inset, search ? 10 : 0),
                Padding = default,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                Cursor = new Cursor(StandardCursorType.Hand),
                Template = new FuncControlTemplate<Button>((_, _) => face)
            };
            bool keyboardFocus = false;
            void Highlight()
            {
                bool hover = btn.IsPointerOver || keyboardFocus;
                face.BorderBrush = hover ? outline : search && !active ? Hairline : Brushes.Transparent;
                if (!active && !search)
                    face.Background = hover ? hoverBg : Brushes.Transparent;
            }
            btn.PointerEntered += (_, _) => Highlight();
            btn.PointerExited += (_, _) => Highlight();
            btn.GotFocus += (_, e) => { keyboardFocus = e.NavigationMethod == NavigationMethod.Tab; Highlight(); };
            btn.LostFocus += (_, _) => { keyboardFocus = false; Highlight(); };
            btn.Click += (_, _) => click();
            if (active) btn.Loaded += (_, _) => btn.BringIntoView();
            AutomationProperties.SetName(btn, label);
            if (collapsed || search) ToolTip.SetTip(btn, search ? "搜索  Ctrl+F" : label);
            return btn;
        }

        Control SectionHeader(string title)
        {
            var line = new Border { Height = 1, Background = HairlineStrong, VerticalAlignment = VerticalAlignment.Center };
            if (collapsed)
            {
                line.Margin = new(16, 10, 16, 8);
                return line;
            }
            line.Margin = new(14, 0, 0, 0);
            var row = Pair(T(title, 14, InkMuted), line, "Auto,*");
            row.Margin = new(14, 12, 18, 4);
            return row;
        }

        // Top Brand Header (spacious under extended titlebar)
        Control BuildBrandHeader()
        {
            var logoBmp = GetBrandLogo();
            Control logoBox = logoBmp != null
                ? new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new(6),
                    ClipToBounds = true,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new Image { Source = logoBmp, Stretch = Stretch.UniformToFill }
                }
                : new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new(6),
                    Background = Accent,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = "L",
                        FontSize = 14,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = AccentInk,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };

            var toggleBtn = IconBtn(collapsed ? "expand" : "collapse", collapsed ? "展开侧边栏" : "收起侧边栏", ToggleSidebar, 15, InkMuted);
            // Keep a generous hit target so the toggle remains easy to click
            // beneath the custom, borderless caption area.
            toggleBtn.Width = 44;
            toggleBtn.Height = 40;
            sidebarToggleButton = toggleBtn;
            toggleBtn.Loaded += (_, _) =>
                sidebarToggleChrome = toggleBtn.GetVisualDescendants().OfType<Border>().FirstOrDefault();

            Control headerContent;
            if (collapsed)
            {
                toggleBtn.HorizontalAlignment = HorizontalAlignment.Center;
                // In collapsed mode keep the header compact and show only the
                // sidebar toggle. The software brand icon belongs to the
                // expanded header and should not consume a navigation slot.
                headerContent = toggleBtn;
                headerContent.Margin = new(0, 16, 0, 12);
            }
            else
            {
                var brand = Row(10, logoBox, T("Luma", 19, Ink, true));
                brand.VerticalAlignment = VerticalAlignment.Center;
                var homeLink = Flat(brand, () => Go(Home), "Luma 首页");
                homeLink.Width = 116;
                homeLink.Height = 44;
                homeLink.HorizontalContentAlignment = HorizontalAlignment.Left;
                homeLink.HorizontalAlignment = HorizontalAlignment.Left;
                homeLink.VerticalAlignment = VerticalAlignment.Center;
                var topRow = Pair(homeLink, toggleBtn);
                topRow.Margin = new(18, 16, 10, 14);
                headerContent = topRow;
            }

            var wrap = new Border { Background = Brushes.Transparent, Child = headerContent };
            toggleBtn.Name="ToggleSidebar";
            WireDrag(wrap);
            return wrap;
        }

        // Middle scrollable navigation list
        var mid = new StackPanel { Spacing = 2, Margin = new(0, 2, 0, 12) };

        if (!collapsed)
        {
            var heading = T("导航", 14, InkMuted);
            heading.Margin = new(16, 0, 0, 10);
            mid.Children.Add(heading);
        }
        mid.Children.Add(NavItem("搜索", "emby_search", sectionName == "搜索", () => Go(SearchPage), search: true));
        mid.Children.Add(NavItem("控制台", "emby_home", sectionName == "首页", () => Go(Home)));
        mid.Children.Add(NavItem("媒体库", "video_library", sectionName == "媒体库", () => Go(LibrariesPage)));
        mid.Children.Add(NavItem("收藏夹", "emby_favorite", sectionName == "收藏", () => Go(FavoritesPage)));
        mid.Children.Add(NavItem("离线下载", "download", sectionName == "离线下载", () => Go(DownloadPage)));
        mid.Children.Add(NavItem("观看历史", "time", sectionName == "观看历史", HistoryPage));

        if (vm.Libraries.Length > 0)
        {
            mid.Children.Add(SectionHeader("媒体库"));
            foreach (var lib in vm.Libraries)
            {
                var glyph = lib.CollectionType switch
                {
                    "movies" => "movie",
                    "tvshows" => "series",
                    _ => "video_library"
                };
                mid.Children.Add(NavItem(lib.Name, glyph, sectionName == "lib:" + lib.Id, () => BrowseLibrary(lib)));
            }
        }

        var midScroll = new ScrollViewer
        {
            Content = mid,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        // Pinned bottom footer
        var serverName = "未连接";
        var userName = "切换服务器";
        if (vm.Api != null)
        {
            serverName = string.IsNullOrEmpty(Api.Name) ? new Uri(Api.Account.Root).Host : Api.Name;
            userName = string.IsNullOrEmpty(Api.Account.Name) ? serverName : Api.Account.Name;
        }
        var initial = string.IsNullOrWhiteSpace(userName) ? "L" : userName.Trim()[..1].ToUpperInvariant();
        var avatar = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new(15),
            Background = Luma.Theme.WithAlpha(AccentColor, light ? (byte)36 : (byte)46),
            BorderBrush = Luma.Theme.WithAlpha(AccentColor, 85),
            BorderThickness = new(1),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = T(initial, 13, Accent, true)
        };
        ((TextBlock)avatar.Child).HorizontalAlignment = HorizontalAlignment.Center;

        Control accountCard;
        if (collapsed)
        {
            var btn = Flat(avatar, Accounts, $"{serverName} · {userName}");
            btn.Height = 40;
            btn.Margin = new(10, 0, 10, 4);
            btn.HorizontalAlignment = HorizontalAlignment.Stretch;
            accountCard = btn;
        }
        else
        {
            var info = Stack(1, T(serverName, 15, Ink, true), T(userName, 13, InkMuted));
            info.VerticalAlignment = VerticalAlignment.Center;
            info.Margin = new(10, 0, 6, 0);
            var row = new Grid { ColumnDefinitions = new("Auto,*,Auto") };
            row.Children.Add(avatar);
            Grid.SetColumn(info, 1);
            row.Children.Add(info);
            var chev = Glyph("chevron_right", 13, InkMuted);
            Grid.SetColumn(chev, 2);
            row.Children.Add(chev);
            var inner = new Border { Padding = new(10, 8), Child = row };
            var btn = Flat(inner, Accounts, $"切换服务器 ({serverName})");
            btn.Margin = new(10, 0, 10, 4);
            btn.HorizontalAlignment = HorizontalAlignment.Stretch;
            accountCard = btn;
        }

        var footerStack = Stack(2, accountCard, NavItem("设置", "settings", sectionName == "设置", () => Go(Settings)));
        var footer = new Border
        {
            BorderBrush = Hairline,
            BorderThickness = new(0, 1, 0, 0),
            Padding = new(0, 10, 0, 12),
            Child = footerStack
        };

        var root = new Grid
        {
            RowDefinitions = new("Auto,*,Auto"),
            Background = Brushes.Transparent
        };
        var top = BuildBrandHeader();
        root.Children.Add(top);
        Grid.SetRow(midScroll, 1);
        root.Children.Add(midScroll);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        WireDrag(root);
        nav.Child = root;
    }

    Control Header(string title, params Control[] actions)
    {
        var name = T(title, 22, Ink, true);
        name.Margin = new(8, 0, 0, 0);
        var actionRow = Row(4, actions);
        actionRow.VerticalAlignment = VerticalAlignment.Center;
        if (!Phone && !isFullPage && actions.Length > 0) actionRow.Margin = new(0, 0, 146, 0);
        var header = Pair(Pair(IconBtn("arrow_back", "返回", Back, 18), name, "Auto,*"), actionRow);
        header.Height = 48;
        header.Margin = Phone ? new(0, 26, 0, 0) : new(0, 24, 0, 4);
        header.Background = Brushes.Transparent;
        WireDrag(header);
        return header;
    }

    Task FavoritesPage() => Browse("收藏", "Filters=IsFavorite&IncludeItemTypes=Movie,Series,Episode", true);

    async Task SearchPage()
    {
        var ct = page.Token;
        Sidebar("搜索");

        var searchBtn = IconBtn("search_black_24", "搜索", Find, 17, Dim);
        searchBtn.Width = 38;
        searchBtn.Height = 38;
        var moreBtn = IconBtn("btn_more", "搜索选项", Options, 18, Dim);
        moreBtn.Width = 38;
        moreBtn.Height = 38;

        search = new TextBox
        {
            Watermark = "搜索影片、剧集或演职人员…",
            CornerRadius = new(Luma.Theme.RadiusMd),
            Padding = new(4, 10),
            BorderThickness = new(1),
            BorderBrush = Hairline,
            Background = InputBg,
            Foreground = Ink,
            FontSize = 17,
            Height = 44,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            InnerLeftContent = searchBtn,
            InnerRightContent = moreBtn
        };
        var searchWrap = new Border { HorizontalAlignment = HorizontalAlignment.Stretch, Child = search };
        var input=search;
        searchWrap.SizeChanged += (_, _) => input.Width = Math.Min(680, Math.Max(180, searchWrap.Bounds.Width));
        search.Resources["TextControlBackgroundFocused"] = InputBg;
        search.Resources["TextControlForegroundFocused"] = Ink;
        search.Resources["TextControlBorderBrushFocused"] = Luma.Theme.WithAlpha(AccentColor, 210);
        search.Resources["TextControlPlaceholderForegroundFocused"] = Dim;
        search.Resources["TextControlPlaceholderForeground"] = InkMuted;

        void Find()
        {
            var q = search.Text?.Trim();
            if (!string.IsNullOrEmpty(q))
                Go(() => Browse(q, "SearchTerm=" + Uri.EscapeDataString(q) + "&IncludeItemTypes=Movie,Series,Episode", true));
        }

        void Options()
        {
            var b = (Button)search.InnerRightContent!;
            Menu(b, ("清空输入", () => search.Clear()), ("观看历史", HistoryPage));
        }

        search.KeyDown += (_, e) => { if (e.Key == Key.Enter) Find(); };

        var titleBar = new Grid { Height = 40, Background = Brushes.Transparent, Margin = new(0, Phone ? 26 : 24, 0, 0) };
        var pageTitle = T("搜索", 24, Ink, true);
        titleBar.Children.Add(pageTitle);
        WireDrag(titleBar);

        var stack = Stack(24, titleBar, searchWrap);
        if (vm.Libraries.Length > 0)
        {
            var row = new WrapPanel();
            foreach (var l in vm.Libraries)
                row.Children.Add(LibraryTile(l, null, Phone ? 156 : 190));
            stack.Children.Add(Stack(12, Heading("媒体库", () => Go(LibrariesPage)), row));
        }

        ShowPage(stack);
        Dispatcher.UIThread.Post(() => search.Focus());

        try
        {
            var results = await Api.List(Api.Query("IncludeItemTypes=Movie,Series&SortBy=Random&Limit=14"), ct);
            if (ct.IsCancellationRequested || results.Length == 0) return;

            var tags = new WrapPanel();
            foreach (var genre in results.SelectMany(i => i.Genres ?? []).Distinct().Take(18))
            {
                var g = genre;
                var chip = SecondaryBtn(g, () => Go(() => Browse(g, "IncludeItemTypes=Movie,Series&Genres=" + Uri.EscapeDataString(g), true)));
                chip.CornerRadius = new(6);
                chip.Padding = new(12, 6);
                chip.FontSize = 13;
                chip.Margin = new(0, 0, 8, 8);
                tags.Children.Add(chip);
            }
            if (tags.Children.Count > 0)
                stack.Children.Add(Stack(12, Heading("类型"), tags));

            stack.Children.Add(Stack(12, Heading("随机推荐", () => Go(SearchPage, false)), Strip(results)));
        }
        catch (HttpRequestException) { }
    }

    void HistoryPage() => Go(() => Browse("观看历史", Server.HistoryQuery));

    void Menu(Control target, params (string label, Action action)[] items)
    {
        var menu = new ContextMenu
        {
            ItemsSource = items.Select(x =>
            {
                var entry = new MenuItem { Header = x.label };
                entry.Click += (_, _) => x.action();
                return entry;
            }).ToList()
        };
        menu.Open(target);
    }

    void BrowseLibrary(Item l) => Go(() => Browse(l.Name, "ParentId=" + l.Id + "&IncludeItemTypes=Movie,Series" + (AndroidLayout ? "&SortBy=DateCreated&SortOrder=Descending" : ""), true));

    Control LibraryTile(Item library, Item? fallback, double width)
    {
        var height = Math.Round(width * 9.0 / 16.0);
        var text = T(library.Name, 17, Brushes.White, true);
        text.HorizontalAlignment = HorizontalAlignment.Left;
        text.VerticalAlignment = VerticalAlignment.Bottom;
        text.Margin = new(12, 0, 12, 10);

        var image = new Grid { Height = height, Background = Surface };
        if (fallback != null && library.ImageTags?.ContainsKey("Primary") != true)
            image.Children.Add(Art(fallback, true, 600));
        else
            image.Children.Add(Art(library, false, 600));

        if (!AndroidLayout) image.Children.Add(new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new(0.5, 0, RelativeUnit.Relative),
                EndPoint = new(0.5, 1, RelativeUnit.Relative),
                GradientStops = new()
                {
                    new(Color.Parse("#10000000"), 0.0),
                    new(Color.Parse("#30000000"), 0.45),
                    new(Color.Parse("#BD080A10"), 1.0),
                }
            },
            IsHitTestVisible = false
        });
        if(AndroidLayout){
            text.Foreground=Ink;
            text.TextAlignment=TextAlignment.Center;
            text.HorizontalAlignment=HorizontalAlignment.Stretch;
            text.VerticalAlignment=VerticalAlignment.Center;
            text.Margin=default;
            if(library.ImageTags?.ContainsKey("Primary")!=true&&fallback==null)
                image.Children.Add(Glyph("movie",26,Dim));
        }else image.Children.Add(text);

        var rim = new Border
        {
            CornerRadius = new(Luma.Theme.RadiusMd),
            BorderBrush = Hairline,
            BorderThickness = new(1),
            IsHitTestVisible = false
        };
        image.Children.Add(rim);

        var card = new Border
        {
            Child = image,
            CornerRadius = new(Luma.Theme.RadiusMd),
            ClipToBounds = true
        };
        var b = Flat(AndroidLayout?Stack(7,card,text):card, () => BrowseLibrary(library), library.Name, hoverFill: false);
        b.PointerEntered += (_, _) => rim.BorderBrush = HairlineStrong;
        b.PointerExited += (_, _) => rim.BorderBrush = Hairline;
        b.Width = width;
        b.Margin = new(0, 0, 12, 10);
        return b;
    }

    Task LibrariesPage()
    {
        Sidebar("媒体库");
        var p = Stack(20, Header("媒体库", IconBtn("time", "观看历史", HistoryPage, 18), IconBtn("user", "切换服务器", Accounts, 18)));
        if (vm.Libraries.Length > 0)
        {
            var wrap = new WrapPanel();
            foreach (var l in vm.Libraries)
                wrap.Children.Add(LibraryTile(l, null, Phone ? 156 : 224));
            p.Children.Add(wrap);
        }

        var quick = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var x in new[] { ("电影", "movie", "Movie"), ("电视剧", "series", "Series") })
        {
            var row = Pair(Row(14, Glyph(x.Item2, 20, Accent), T(x.Item1, 16, Ink, true)), Glyph("chevron_right", 15, InkMuted));
            var card = SurfaceCard(row, 10, new(16, 14));
            var btn = Flat(card, () => Go(() => Browse(x.Item1, "IncludeItemTypes=" + x.Item3, true)), x.Item1, hoverFill: false);
            btn.PointerEntered += (_, _) => { card.Background = SurfaceHover; card.BorderBrush = HairlineStrong; };
            btn.PointerExited += (_, _) => { card.Background = Surface; card.BorderBrush = Hairline; };
            btn.Width = Phone ? 156 : 224;
            btn.Margin = new(0, 0, 12, 10);
            quick.Children.Add(btn);
        }
        p.Children.Add(Stack(12, Heading("按类型浏览"), quick));

        ShowPage(p);
        return Task.CompletedTask;
    }
}
