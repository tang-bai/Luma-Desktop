using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls.Templates;
using Avalonia.VisualTree;

namespace Luma;

partial class MainWindow
{
    readonly SemaphoreSlim pictures = new(6);

    Image Art(Item item, bool wide, int width, string? kind = null, Action<Color>? onAmbient = null,
        Action<bool>? completed = null)
    {
        var image = new Image
        {
            Name = "LibraryArt",
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Opacity = 0,
            Transitions = MotionEnabled
                ? new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(220) } }
                : null
        };
        var api = Api;
        var ct = page.Token;
        CancellationTokenSource? currentLoad = null;
        bool failed = false;
        (string Hash, byte[] Source, int Target)? reusable = null;
        void Release()
        {
            currentLoad?.Cancel();
            currentLoad = null;
            failed = false;
            if (image.Source is not Bitmap old) return;
            image.Source = null;
            image.Opacity = 0;
            if (reusable is { } key) ArtCacheWorker.Return(key.Hash, key.Source, key.Target, old);
            else old.Dispose();
            reusable = null;
        }
        async Task Load()
        {
            using var load = CancellationTokenSource.CreateLinkedTokenSource(ct);
            currentLoad = load;
            var token = load.Token;
            Bitmap? bitmap = null;
            try
            {
                // Let flick-scrolling settle before scheduling another decode.
                if (width <= 720) await Task.Delay(45, token);
                await pictures.WaitAsync(token);
                try
                {
                    var (hash, request) = api.RequestPicture(item, wide, width, token, kind);
                    var bytes = await request;
                    token.ThrowIfCancellationRequested();
                    var scale = TopLevel.GetTopLevel(image)?.RenderScaling ?? 1;
                    int target = width;
                    if (width <= 720 && image.Bounds.Width > 0 && kind != "Logo")
                        target = Math.Clamp((int)Math.Ceiling(image.Bounds.Width * scale * 1.25), 120, width);
                    if (width <= 720) bitmap = ArtCacheWorker.Rent(bytes, target);
                    bitmap ??= await Task.Run(() =>
                    {
                        using var stream = new MemoryStream(bytes, writable: false);
                        return target < width ? Bitmap.DecodeToWidth(stream, target) : new Bitmap(stream);
                    }, token);
                    if (token.IsCancellationRequested || !image.IsAttachedToVisualTree()) return;
                    if (width <= 720) reusable = (hash, bytes, target);
                    image.Source = bitmap;
                    bitmap = null;
                    image.Opacity = 1;
                    completed?.Invoke(true);
                    if (onAmbient != null)
                    {
                        var key = $"{api.Account.Key}|{item.Id}|{kind}|{wide}|{item.BackdropImageTags?.FirstOrDefault()}";
                        var mood = await AmbientColor.ExtractAsync(key, bytes);
                        if (!token.IsCancellationRequested && image.IsAttachedToVisualTree() && mood.HasValue)
                            onAmbient(mood.Value);
                    }
                }
                finally
                {
                    pictures.Release();
                }
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            catch
            {
                // Do not request the same missing artwork on every scroll tick.
                failed = true;
                completed?.Invoke(false);
            }
            finally
            {
                bitmap?.Dispose();
                if (ReferenceEquals(currentLoad, load)) currentLoad = null;
            }
        }
        image.EffectiveViewportChanged += (_, e) =>
        {
            if (ct.IsCancellationRequested) return;
            // Use a larger eviction margin than the fetch margin to avoid thrashing
            // when the user moves back and forth around the edge of a row.
            var resident = currentLoad != null || image.Source != null || failed;
            var margin = resident ? new Thickness(440, 490) : new Thickness(220, 210);
            var viewport = e.EffectiveViewport;
            if (viewport.Width <= 0 || viewport.Height <= 0 ||
                !viewport.Intersects(new Rect(image.Bounds.Size).Inflate(margin)))
            {
                if (resident) Release();
                return;
            }
            if (!resident) _ = Load();
        };
        image.DetachedFromVisualTree += (_, _) => Release();
        return image;
    }

    void OpenItem(Item item) => Go(() => Details(item));

    async Task StartItem(Item i)
    {
        if (i.Type is "Series" or "Season")
        {
            var episodes = await Episodes(i);
            var candidate = episodes.FirstOrDefault(x => x.Start > 0) ?? episodes.FirstOrDefault(x => x.UserData?.Played != true) ?? episodes.FirstOrDefault();
            if (candidate == null)
            {
                Tell("暂时没有可播放的剧集");
                return;
            }
            i = candidate;
        }
        else if (i.Type is "Movie" or "Episode")
        {
            try { i = await Api.Detail(i.Id); }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }
        }
        await Play(i);
    }

    Button ToggleItem(Item i, bool favorite, bool small = false)
    {
        bool set = favorite ? i.UserData?.IsFavorite == true : i.UserData?.Played == true;
        string Caption() => favorite ? (set ? "♥ 已收藏" : "♡ 收藏") : (set ? "✓ 已观看" : "标为已看");
        var b = Btn(Caption(), () => { });
        if (small)
        {
            b.Padding = new(8, 7);
            b.FontSize = 12;
        }
        b.Click += (_, _) => _ = Safe(async () =>
        {
            b.IsEnabled = false;
            try
            {
                await Api.Send($"Users/{Api.U}/{(favorite ? "FavoriteItems" : "PlayedItems")}/{i.Id}", null, set);
                set = !set;
                b.Content = Caption();
            }
            finally
            {
                b.IsEnabled = true;
            }
        });
        return b;
    }

    Control ScrollShelf(IEnumerable<Control> children, double gap = 14)
    {
        var panel = Row(gap, children.ToArray());
        var viewer = new ScrollViewer
        {
            Name = "ShelfScroller", Content = panel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        viewer.PointerWheelChanged += (_, e) =>
        {
            var max = Math.Max(0, viewer.Extent.Width - viewer.Viewport.Width);
            var delta=Math.Abs(e.Delta.X)>.001?e.Delta.X:e.Delta.Y;
            var x = Math.Clamp(viewer.Offset.X - delta * 180, 0, max);
            if (Math.Abs(x - viewer.Offset.X) > 0.5)
            {
                viewer.Offset = new(x, 0);
                e.Handled = true;
            }
        };

        if (Phone) return viewer;

        Button FrostedCircleBtn(Control icon, Action click, string tip, double size, IBrush idleBg, IBrush hoverBg, IBrush border, IBrush hoverBorder)
        {
            var btn = new MotionButton(this)
            {
                Width = size,
                Height = size,
                CornerRadius = new(size / 2),
                Background = idleBg,
                BorderBrush = border,
                BorderThickness = new(1),
                Padding = new(0),
                Content = icon,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = new Cursor(StandardCursorType.Hand),
                Template = new FuncControlTemplate<Button>((button, _) =>
                {
                    var chrome = new Border
                    {
                        CornerRadius = button.CornerRadius,
                        Background = button.Background,
                        BorderBrush = button.BorderBrush,
                        BorderThickness = button.BorderThickness,
                        Padding = button.Padding,
                        Child = new Avalonia.Controls.Presenters.ContentPresenter
                        {
                            Name = "CircleContent",
                            Content = button.Content,
                            Background = Brushes.Transparent,
                            BorderThickness = new(0),
                            HorizontalAlignment = button.HorizontalContentAlignment,
                            VerticalAlignment = button.VerticalContentAlignment
                        }
                    };
                    button.PropertyChanged += (_, e) =>
                    {
                        var presenter = (Avalonia.Controls.Presenters.ContentPresenter)chrome.Child!;
                        if (e.Property == Button.ContentProperty) presenter.Content = button.Content;
                        else if (e.Property == Button.CornerRadiusProperty) chrome.CornerRadius = button.CornerRadius;
                    };
                    AnimateButton(button, chrome, icon: true);
                    button.PointerEntered += (_, _) => { chrome.Background = hoverBg; chrome.BorderBrush = hoverBorder; };
                    button.PointerExited += (_, _) => { chrome.Background = idleBg; chrome.BorderBrush = border; };
                    return chrome;
                })
            };
            ToolTip.SetTip(btn, tip);
            btn.SetValue(AutomationProperties.NameProperty, tip);
            btn.Click += (_, _) => click();
            return btn;
        }

        Button ArrowBtn(string iconName, string tip, double direction)
        {
            var btn = FrostedCircleBtn(
                Glyph(iconName, 18, Brushes.White),
                () =>
                {
                    var step = Math.Max(220, viewer.Viewport.Width * 0.75);
                    var max = Math.Max(0, viewer.Extent.Width - viewer.Viewport.Width);
                    viewer.Offset = new(Math.Clamp(viewer.Offset.X + direction * step, 0, max), 0);
                },
                tip, 36, B("#CC101218"), B("#E61E222E"), B("#2BFFFFFF"), B("#55FFFFFF"));
            btn.Opacity = 0;
            btn.IsHitTestVisible = false;
            btn.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(150) } };
            return btn;
        }

        var leftBtn = ArrowBtn("chevron_left", "向左滚动", -1);
        leftBtn.HorizontalAlignment = HorizontalAlignment.Left;
        leftBtn.Margin = new(6, 0, 0, 26);

        var rightBtn = ArrowBtn("chevron_right", "向右滚动", 1);
        rightBtn.HorizontalAlignment = HorizontalAlignment.Right;
        rightBtn.Margin = new(0, 0, 6, 26);

        var host = new Grid { Children = { viewer, leftBtn, rightBtn } };
        bool hovered = false;

        void UpdateArrows()
        {
            var max = Math.Max(0, viewer.Extent.Width - viewer.Viewport.Width);
            bool showLeft = hovered && viewer.Offset.X > 1;
            bool showRight = hovered && viewer.Offset.X < max - 1;
            leftBtn.Opacity = showLeft ? 1 : 0;
            leftBtn.IsHitTestVisible = showLeft;
            rightBtn.Opacity = showRight ? 1 : 0;
            rightBtn.IsHitTestVisible = showRight;
        }

        host.PointerEntered += (_, _) => { hovered = true; UpdateArrows(); };
        host.PointerExited += (_, _) => { hovered = false; UpdateArrows(); };
        viewer.ScrollChanged += (_, _) => UpdateArrows();
        return host;
    }

    Control Line(IEnumerable<Control> children, double gap = 14) => ScrollShelf(children, gap);

    Control Strip(Item[] entries, bool wide = false) => ScrollShelf(entries.Select(i =>
    {
        var c = Card(i, wide);
        c.Margin = new(0);
        c.Width = wide ? (Phone ? 200 : AndroidLayout ? 300 : 256) : (Phone ? 116 : AndroidLayout ? 162 : 148);
        return c;
    }), 14);

    Control Heading(string title, Action? click = null)
    {
        var text = T(title, 21, Ink, true);
        if (click == null) return text;
        if(AndroidLayout){
            var inline=Flat(Row(6,text,Glyph("chevron_right",16,Dim)),click,title+" · 查看全部", motion: FlatMotion.Text);
            inline.HorizontalAlignment=HorizontalAlignment.Left;
            inline.Padding=new(0,3);
            return inline;
        }
        var moreRow = Row(4, T("查看全部", 15, Dim), Glyph("chevron_right", 13, Dim));
        moreRow.VerticalAlignment = VerticalAlignment.Center;
        var moreBtn = Flat(moreRow, click, title + " · 查看全部", motion: FlatMotion.Text);
        moreBtn.Padding = new(8, 4);
        moreBtn.VerticalAlignment = VerticalAlignment.Center;
        return Pair(text, moreBtn);
    }

    Button HeroGlassButton(Control content, Action click, double height = 40, double? width = null, string? tip = null)
    {
        var b = new MotionButton(this)
        {
            Height = height,
            Width = width ?? double.NaN,
            Padding = new(0),
            CornerRadius = new(Luma.Theme.RadiusSm),
            Background = Brushes.Transparent,
            BorderThickness = new(0),
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Template = new FuncControlTemplate<Button>((button, _) =>
            {
                var bg = new Border
                {
                    Child = content,
                    Background = B("#9914161D"),
                    BorderBrush = B("#38FFFFFF"),
                    BorderThickness = new(1),
                    CornerRadius = new(Luma.Theme.RadiusSm),
                    Padding = width.HasValue ? new(0) : new(18, 0)
                };
                AnimateButton(button, bg, icon: width.HasValue);
                button.PointerEntered += (_, _) =>
                {
                    bg.Background = B("#CC1E222E");
                    bg.BorderBrush = B("#60FFFFFF");
                };
                button.PointerExited += (_, _) =>
                {
                    bg.Background = B("#9914161D");
                    bg.BorderBrush = B("#38FFFFFF");
                };
                return bg;
            })
        };
        b.Click += (_, _) => click();
        if (tip != null)
        {
            ToolTip.SetTip(b, tip);
            b.SetValue(AutomationProperties.NameProperty, tip);
        }
        return b;
    }

    string ResumePath => $"Users/{Api.U}/Items/Resume?MediaTypes=Video&Fields={Server.Fields}";
    const string Newest = "IncludeItemTypes=Movie,Series&SortBy=DateCreated&SortOrder=Descending";

    Control AndroidHeader(Server api)
    {
        var name=T(string.IsNullOrWhiteSpace(api.Name)?new Uri(api.Account.Root).Host:api.Name,20,Ink,true);
        name.TextAlignment=TextAlignment.Center;
        var root=new Grid{ColumnDefinitions=new("100,*,100"),Height=48,Margin=new(Phone?10:20,38,Phone?10:20,4),Background=Brushes.Transparent};
        var left=Row(4,IconBtn("user","服务器及账户",Accounts,21),IconBtn("time","观看历史",HistoryPage,19));
        var right=Row(4,IconBtn("download","离线下载",()=>Go(DownloadPage),20),IconBtn("settings","设置",()=>Go(Settings),21));
        right.HorizontalAlignment=HorizontalAlignment.Right;
        Grid.SetColumn(name,1);Grid.SetColumn(right,2);
        root.Children.Add(left);root.Children.Add(name);root.Children.Add(right);
        WireDrag(root);
        return root;
    }

    // Session-local preview only. Never reuse account data or playback positions
    // after switching servers, and always rebuild interactive rows from fresh data.
    async Task Home()
    {
        var token = page.Token;
        var api = Api;

        var rootGrid = new Grid();
        var ambientLayer = new Border
        {
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            Height = Phone ? 480 : 680,
            Opacity = 0,
            Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(450) } }
        };
        rootGrid.Children.Add(ambientLayer);

        void ApplyHeroMood(Color mood)
        {
            ambientLayer.Background = AmbientColor.CreateAmbientGlow(mood, light);
            ambientLayer.Opacity = 1;
        }

        var pageContent = new StackPanel { Spacing = 0 };
        var sections = new StackPanel
        {
            Spacing = 28,
            Margin = Phone ? new(16, 14, 16, 28) : new(28, 18, 28, 36)
        };
        var heroSlot = new Grid { Height = Phone ? 310 : 450, Background = Surface, ClipToBounds = true };
        if(AndroidLayout){
            pageContent.Children.Add(AndroidHeader(api));
            sections.Spacing=22;
            sections.Margin=Phone?new(14,6,14,104):new(24,4,24,106);
        }else pageContent.Children.Add(heroSlot);
        pageContent.Children.Add(sections);
        rootGrid.Children.Add(pageContent);
        scroll.Content = rootGrid;

        // Compact floating bar on Phone only (desktop sidebar provides server/settings/downloads/history)
        if (Phone)
        {
            var serverTitle = string.IsNullOrEmpty(api.Name) ? new Uri(api.Account.Root).Host : api.Name;
            var phoneBar = Pair(
                Flat(Row(8, Glyph("server", 17, Brushes.White), T(serverTitle, 15, Brushes.White, true)), Accounts, "切换服务器", motion: FlatMotion.Text),
                Row(4, IconBtn("time", "观看历史", HistoryPage, 18, Brushes.White), IconBtn("settings", "设置", () => Go(Settings), 18, Brushes.White)),
                "*,Auto");
            phoneBar.Margin = new(14, 42, 14, 0);
            phoneBar.VerticalAlignment = VerticalAlignment.Top;
            phoneBar.ZIndex = 12;
            heroSlot.Children.Add(phoneBar);
        }
        else
        {
            // Invisible top drag surface so extended titlebar remains draggable over hero
            var heroDrag = new Border
            {
                Height = 38,
                Background = Brushes.Transparent,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ZIndex = 10
            };
            WireDrag(heroDrag);
            heroSlot.Children.Add(heroDrag);
        }

        void Add(string label, Control list, Action? action = null)
        {
            sections.Children.Add(Stack(12, Heading(label, action), list));
        }

        var resumeTask = api.List(ResumePath + "&Limit=15", token);
        var latestTask = api.List(api.Query(Newest + "&Limit=32"), token);
        // Keep the two shelves independent when one endpoint is slow or unavailable.
        async Task<Item[]> ReadShelf(Task<Item[]> request)
        {
            try { return await request; }
            catch (Exception e) when (!token.IsCancellationRequested &&
                (e is TaskCanceledException || e is HttpRequestException { StatusCode: not System.Net.HttpStatusCode.Unauthorized }))
            {
                Tell("首页部分内容未能加载，请稍后刷新。");
                return [];
            }
        }
        var resumeSlot = new StackPanel { IsVisible = false };
        sections.Children.Add(resumeSlot);
        // The preview is read-only. Build the actual carousel from this request.
        var slideLayer = new Grid { Name = "HeroSlides", ClipToBounds = true };
        Image? preview = null;
        var previous = vm.HomePreview;
        if (!AndroidLayout && previous != null)
        {
            preview = Art(previous, true, 1920, onAmbient: ApplyHeroMood);
            preview.Tag = "HomePreview";
            slideLayer.Children.Add(preview);
            heroSlot.Children.Insert(0, slideLayer);
        }
        async Task ShowResume()
        {
            var rows = await ReadShelf(resumeTask);
            if (token.IsCancellationRequested || rows.Length == 0) return;
            resumeSlot.IsVisible = true;
            resumeSlot.Children.Add(Stack(12, Heading("继续观看", () => Go(() => Browse("继续观看", "resume"))), Strip(rows, true)));
        }
        var showResume = ShowResume();
        var latest = await ReadShelf(latestTask);
        token.ThrowIfCancellationRequested();

        var picks = latest.Where(i => i.BackdropImageTags?.Length > 0).ToArray();
        if (picks.Length == 0) picks = latest;

        if (!AndroidLayout && picks.Length > 0)
        {
            var random = new Random(DateTime.Today.DayOfYear);
            var daily = picks.OrderBy(_ => random.Next()).Take(8).ToArray();
            if (preview != null && (preview.Source == null ||
                api.PictureKey(previous!, true, 1920) != api.PictureKey(daily[0], true, 1920)))
            {
                slideLayer.Children.Clear();
                preview = null;
            }
            vm.HomePreview = daily[0];
            BuildHeroCarousel(heroSlot, slideLayer, preview, daily, ApplyHeroMood, token);
        }
        else if(!AndroidLayout)
        {
            heroSlot.Children.Remove(slideLayer);
            vm.HomePreview = null;
            heroSlot.Height = Phone ? 140 : 180;
            heroSlot.Background = Brushes.Transparent;
            var emptyHero = T("欢迎使用 Luma", Phone ? 22 : 28, Ink, true);
            emptyHero.Margin = Phone ? new(16, 48, 16, 0) : new(28, 64, 28, 0);
            heroSlot.Children.Add(emptyHero);
        }

        if (vm.Libraries.Length > 0)
        {
            var tiles = ScrollShelf(vm.Libraries.Select((l, j) =>
            {
                var tile = LibraryTile(l, AndroidLayout?null:latest.ElementAtOrDefault(j), Phone ? 148 : AndroidLayout ? 224 : 196);
                tile.Margin = new(0);
                return tile;
            }), 12);
            sections.Children.Insert(AndroidLayout ? 0 : 1, Stack(12, Heading("媒体库", () => Go(LibrariesPage)), tiles));
        }
        var libs = vm.Libraries.Where(l => l.CollectionType is null or "movies" or "tvshows" or "mixed" or "homevideos").ToArray();
        // Create each slot on demand, inserting completed rows in server order.
        using var slots = new SemaphoreSlim(3);
        var visible = new SortedSet<int>();
        var firstShelf = sections.Children.Count;
        async Task ShowLibrary(Item library, int index)
        {
            await slots.WaitAsync(token);
            Item[] items;
            try
            {
                items = await api.List(api.Query(Newest + "&ParentId=" + library.Id + "&Limit=16"), token);
            }
            catch (HttpRequestException) { return; }
            catch (TaskCanceledException) when (!token.IsCancellationRequested) { return; }
            finally { slots.Release(); }
            if (items.Length == 0 || token.IsCancellationRequested) return;
            var label = (AndroidLayout ? "" : "最新 ") + library.Name;
            var row = Stack(12, Heading(label, () => BrowseLibrary(library)), Strip(items));
            sections.Children.Insert(firstShelf + visible.Count(i => i < index), row);
            visible.Add(index);
        }
        await Task.WhenAll(libs.Select(ShowLibrary).Append(showResume));
        token.ThrowIfCancellationRequested();
        if (resumeSlot.Children.Count == 0) sections.Children.Remove(resumeSlot);
        int count = visible.Count;
        if (count == 0 && latest.Length > 0)
            Add("最新入库", Strip(latest), () => Go(() => Browse("最新入库", Newest)));
        if (latest.Length == 0 && count == 0 && resumeSlot.Children.Count == 0)
            sections.Children.Add(T("媒体库暂无影片", 15, Dim));
    }

    void BuildHeroCarousel(Grid heroSlot, Grid slideLayer, Image? preview, Item[] daily, Action<Color> onAmbient, CancellationToken token)
    {
        var baseColor = ((ISolidColorBrush)Base).Color;
        var scrimLayer = new Grid { IsHitTestVisible = false };

        // Top subtle vignette (keeps Windows caption buttons & phone top bar crisp)
        scrimLayer.Children.Add(new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new(0.5, 0, RelativeUnit.Relative),
                EndPoint = new(0.5, 1, RelativeUnit.Relative),
                GradientStops = new()
                {
                    new(Color.FromArgb(115, 0, 0, 0), 0.0),
                    new(Colors.Transparent, 0.28),
                }
            }
        });

        // Left horizontal scrim (keeps white editorial typography crisp on any artwork)
        scrimLayer.Children.Add(new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new(0, 0.5, RelativeUnit.Relative),
                EndPoint = new(1, 0.5, RelativeUnit.Relative),
                GradientStops = new()
                {
                    new(Color.FromArgb(204, 11, 12, 15), 0.0),
                    new(Color.FromArgb(140, 11, 12, 15), 0.36),
                    new(Colors.Transparent, 0.72),
                }
            }
        });

        // Bottom vertical fade smoothly into canvas Base
        scrimLayer.Children.Add(new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new(0.5, 0, RelativeUnit.Relative),
                EndPoint = new(0.5, 1, RelativeUnit.Relative),
                GradientStops = new()
                {
                    new(Colors.Transparent, 0.38),
                    new(Color.FromArgb(148, baseColor.R, baseColor.G, baseColor.B), 0.78),
                    new(baseColor, 1.0),
                }
            }
        });

        var copyHost = new Grid { ZIndex = 4 };
        var dotsPanel = Row(6);
        dotsPanel.VerticalAlignment = VerticalAlignment.Center;

        int index = 0;
        bool isHovered = false;
        bool inView = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
        token.Register(timer.Stop);
        void Schedule()
        {
            timer.Stop();
            if (daily.Length > 1 && MotionEnabled && !isHovered && inView && !token.IsCancellationRequested)
                timer.Start();
        }
        int generation = 0;
        Image? displayed = preview;
        Image? loading = null;
        void Backdrop(Item item)
        {
            // Keep the last successful backdrop beneath the incoming fade. Never
            // allow a late completion from a previous slide to change the glow.
            int request = ++generation;
            if (loading != null) slideLayer.Children.Remove(loading);
            async void Finish(bool success)
            {
                if (request != generation || loading == null) return;
                var fresh = loading;
                loading = null;
                var old = displayed;
                displayed = fresh;
                if (old == null) return;
                if (success && MotionEnabled) await Task.Delay(240);
                if (!token.IsCancellationRequested) slideLayer.Children.Remove(old);
            }
            loading = Art(item, true, 1920, onAmbient: c =>
            {
                if (request == generation) onAmbient(c);
            }, completed: Finish);
            slideLayer.Children.Add(loading);
        }

        void RenderSlide(int target)
        {
            index = ((target % daily.Length) + daily.Length) % daily.Length;
            var item = daily[index];

            // Backdrop
            if (preview == null) Backdrop(item);
            else { preview.Tag = null; preview = null; }

            // Editorial stack (bottom-left)
            var stack = new StackPanel
            {
                Spacing = Phone ? 8 : 11,
                MaxWidth = Phone ? double.PositiveInfinity : 560,
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = Phone ? new(16, 0, 16, 48) : new(36, 0, 26, 44)
            };

            if (item.ImageTags?.ContainsKey("Logo") == true)
            {
                var logo = Art(item, false, 640, "Logo");
                logo.Stretch = Stretch.Uniform;
                logo.Height = Phone ? 52 : 84;
                logo.Width = Phone ? 220 : 380;
                logo.HorizontalAlignment = HorizontalAlignment.Left;
                // Reserve space even before the logo has intrinsic dimensions.
                // Keep a readable title when a stale image tag returns 404.
                var fallback = T(item.Title, Phone ? 22 : 34, Brushes.White, true, 2);
                logo.PropertyChanged += (_, e) =>
                {
                    if (e.Property == Image.SourceProperty) fallback.IsVisible = logo.Source == null;
                };
                stack.Children.Add(new Grid { Children = { fallback, logo } });
            }
            else
            {
                var title = T(item.Title, Phone ? 22 : 34, Brushes.White, true, 2);
                stack.Children.Add(title);
            }

            // Metadata row
            var metaRow = new WrapPanel();
            metaRow.VerticalAlignment = VerticalAlignment.Center;
            if (item.CommunityRating > 0)
                metaRow.Children.Add(T($"★ {item.CommunityRating:0.0}", 15, B("#F5C451"), true));
            if (item.RottenTomatoesScore is int rt)
                metaRow.Children.Add(T($"🍅 {rt}%", 15, B("#FF6347"), true));
            if (item.ProductionYear != null)
                metaRow.Children.Add(T(item.ProductionYear.ToString(), 15, B("#E5E7EB"), true));
            if (item.Genres?.FirstOrDefault() is string g && !string.IsNullOrWhiteSpace(g))
                metaRow.Children.Add(T(g, 15, B("#E5E7EB")));
            if (item.RunTimeTicks >= 600000000)
                metaRow.Children.Add(T($"{item.RunTimeTicks / 600000000} 分钟", 15, B("#D1D5DB")));
            var info = PosterInfo.From(item.MediaStreams);
            foreach (var tag in new[] { info.Quality, info.Range }.Where(s => !string.IsNullOrEmpty(s)).Take(2))
            {
                metaRow.Children.Add(new Border
                {
                    Background = B("#2EFFFFFF"),
                    BorderBrush = B("#40FFFFFF"),
                    BorderThickness = new(1),
                    CornerRadius = new(5),
                    Padding = new(6, 1.5),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = T(tag!, 13, Brushes.White, true)
                });
            }
            foreach (var child in metaRow.Children) child.Margin = new(0, 0, 10, 2);
            if (metaRow.Children.Count > 0) stack.Children.Add(metaRow);

            // 2-line trimmed Overview
            if (!Phone && !string.IsNullOrWhiteSpace(item.Overview))
            {
                var ov = T(item.Overview, 16, B("#D1D5DB"), false, 2);
                ov.LineHeight = 24;
                stack.Children.Add(ov);
            }

            // Action row
            var playContent = Row(8,
                Glyph("play_filled", 14, B("#0B0C0F")),
                T(item.Start > 0 ? "继续播放" : "立即播放", 16, B("#0B0C0F"), true));
            var playBtn = new MotionButton(this)
            {
                Height = 40,
                Padding = new(0),
                CornerRadius = new(Luma.Theme.RadiusSm),
                Background = Brushes.Transparent,
                Foreground = B("#0B0C0F"),
                BorderThickness = new(0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = new Cursor(StandardCursorType.Hand),
                Template = new FuncControlTemplate<Button>((button, _) =>
                {
                    var bg = new Border
                    {
                        Child = playContent,
                        Background = B("#F4F5F7"),
                        CornerRadius = new(Luma.Theme.RadiusSm),
                        Padding = new(20, 0)
                    };
                    AnimateButton(button, bg, icon: false);
                    button.PointerEntered += (_, _) => bg.Background = Brushes.White;
                    button.PointerExited += (_, _) => bg.Background = B("#F4F5F7");
                    return bg;
                })
            };
            playBtn.Click += (_, _) => _ = Safe(() => StartItem(item));

            var detailBtn = HeroGlassButton(T("查看详情", 16, Brushes.White, true), () => OpenItem(item), 40, null, "查看详情");

            int slideIdx = index;
            bool isFav = item.UserData?.IsFavorite == true;
            var favIcon = new Grid();
            Control BuildFavGlyph() => Glyph(isFav ? "liked" : "unlike_detail", 17, isFav ? B("#F5C451") : Brushes.White);
            favIcon.Children.Add(BuildFavGlyph());
            Button favBtn = null!;
            favBtn = HeroGlassButton(favIcon, () =>
            {
                _ = Safe(async () =>
                {
                    favBtn.IsEnabled = false;
                    try
                    {
                        await Api.Send($"Users/{Api.U}/FavoriteItems/{item.Id}", null, isFav);
                        isFav = !isFav;
                        var currentItem = daily[slideIdx];
                        daily[slideIdx] = currentItem with { UserData = (currentItem.UserData ?? new State()) with { IsFavorite = isFav } };
                        favIcon.Children.Clear();
                        favIcon.Children.Add(BuildFavGlyph());
                        var tip = isFav ? "取消收藏" : "收藏";
                        ToolTip.SetTip(favBtn, tip);
                        favBtn.SetValue(AutomationProperties.NameProperty, tip);
                    }
                    finally
                    {
                        favBtn.IsEnabled = true;
                    }
                });
            }, 40, 40, isFav ? "取消收藏" : "收藏");

            var actions = Row(10, playBtn, detailBtn, favBtn);
            actions.Margin = new(0, 4, 0, 0);
            stack.Children.Add(actions);

            copyHost.Children.Clear();
            copyHost.Children.Add(stack);
            EnterView(stack, 10);

            // Pagination dots
            dotsPanel.Children.Clear();
            for (int i = 0; i < daily.Length; i++)
            {
                int jump = i;
                bool active = i == index;
                var dot = new Border
                {
                    Width = active ? 20 : 6,
                    Height = 6,
                    CornerRadius = new(3),
                    Background = active ? Brushes.White : B("#59FFFFFF"),
                    Transitions = new Transitions { new DoubleTransition { Property = WidthProperty, Duration = TimeSpan.FromMilliseconds(200) } }
                };
                var dotBtn = new Button
                {
                    Background = Brushes.Transparent,
                    BorderThickness = new(0),
                    Padding = new(0, 6),
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Template = new FuncControlTemplate<Button>((_, _) => dot)
                };
                dotBtn.Click += (_, _) =>
                {
                    if (jump != index) RenderSlide(jump);
                    Schedule();
                };
                dotsPanel.Children.Add(dotBtn);
            }
        }

        // Insert layers behind phone bar / drag strip
        if (slideLayer.Parent == null) heroSlot.Children.Insert(0, slideLayer);
        heroSlot.Children.Insert(1, scrimLayer);
        heroSlot.Children.Insert(2, copyHost);

        if (daily.Length > 1)
        {
            Button SmallNav(string iconName, string tip, int delta)
            {
                var btn = new MotionButton(this)
                {
                    Width = 28,
                    Height = 28,
                    CornerRadius = new(14),
                    Background = B("#80101218"),
                    BorderBrush = B("#30FFFFFF"),
                    BorderThickness = new(1),
                    Padding = new(0),
                    Content = Glyph(iconName, 14, Brushes.White),
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Template = new FuncControlTemplate<Button>((button, _) =>
                    {
                        var chrome = new Border
                        {
                            CornerRadius = button.CornerRadius,
                            Background = B("#80101218"),
                            BorderBrush = B("#30FFFFFF"),
                            BorderThickness = new(1),
                            Child = new Avalonia.Controls.Presenters.ContentPresenter
                            {
                                Name = "CircleContent",
                                Content = button.Content,
                                Background = Brushes.Transparent,
                                BorderThickness = new(0),
                                HorizontalAlignment = HorizontalAlignment.Center,
                                VerticalAlignment = VerticalAlignment.Center
                            }
                        };
                        AnimateButton(button, chrome, icon: true);
                        button.PointerEntered += (_, _) => { chrome.Background = B("#B81E222E"); chrome.BorderBrush = B("#55FFFFFF"); };
                        button.PointerExited += (_, _) => { chrome.Background = B("#80101218"); chrome.BorderBrush = B("#30FFFFFF"); };
                        return chrome;
                    })
                };
                ToolTip.SetTip(btn, tip);
                btn.Click += (_, _) =>
                {
                    RenderSlide(index + delta);
                    Schedule();
                };
                return btn;
            }

            var pager = Row(10, SmallNav("chevron_left", "上一部", -1), dotsPanel, SmallNav("chevron_right", "下一部", 1));
            pager.HorizontalAlignment = HorizontalAlignment.Right;
            pager.VerticalAlignment = VerticalAlignment.Bottom;
            void FitPager()
            {
                bool narrow = heroSlot.Bounds.Width < 660;
                pager.Margin = narrow ? new(0, 0, 16, 12) : new(0, 0, 32, 44);
                if (copyHost.Children.FirstOrDefault() is StackPanel copy)
                    copy.Margin = Phone ? new(16, 0, 16, 50) : new(36, 0, 26, narrow ? 57 : 44);
            }
            heroSlot.SizeChanged += (_, _) => FitPager();
            copyHost.Children.CollectionChanged += (_, _) => FitPager();
            pager.ZIndex = 6;
            heroSlot.Children.Add(pager);
        }

        RenderSlide(0);

        if (daily.Length > 1)
        {
            timer.Tick += (_, _) =>
            {
                if (token.IsCancellationRequested || isHovered || !inView || !IsActive ||
                    WindowState == WindowState.Minimized || !MotionEnabled || playing) return;
                RenderSlide(index + 1);
            };
            heroSlot.PointerEntered += (_, _) => { isHovered = true; Schedule(); };
            heroSlot.PointerExited += (_, _) => { isHovered = false; Schedule(); };
            heroSlot.EffectiveViewportChanged += (_, e) =>
            {
                bool nowVisible = e.EffectiveViewport.Intersects(new Rect(heroSlot.Bounds.Size));
                if (nowVisible == inView) return;
                inView = nowVisible;
                Schedule();
            };
            heroSlot.DetachedFromVisualTree += (_, _) => { inView = false; timer.Stop(); };
            inView = scroll.Offset.Y < heroSlot.Height;
            Schedule();
        }
    }

    async Task Browse(string title, string query, bool filters = false)
    {
        var ct = page.Token;
        var count = T("", 13, Dim);
        count.Name = "BrowseCount";
        MediaWall wall = null!;
        var batch = IconBtn("download", "批量下载已加载的电影或单集", () => _ = Safe(() => wall.Downloads(title)), 18);
        batch.Name = "BatchDownloads";
        DescribeDownloadAction(batch);
        batch.IsVisible = false;
        wall = new MediaWall(this,count,batch,query == Server.HistoryQuery);
        var header = Header(title, batch, IconBtn("search_black_24", "搜索", () => Go(SearchPage), 18), IconBtn("grid_type", "调整海报大小", wall.ChangeDensity, 18));
        var spec = new BrowseQuery(query);
        bool allowFilters = query != "resume" && spec.Field("SortBy") != "Random" && (filters || spec.Kinds.Length > 0);
        var key = Api.Account.Key + "|" + query;
        var state = current == null ? new BrowseSelection() : browseSelections.GetOrCreateValue(current);
        if (state.Key != key)
        {
            state.Key = key;
            state.Values = spec.Defaults;
            state.Expanded = state.Loaded = false;
            state.Years = [];
            state.Genres = [];
        }
        Task Refresh()
        {
            var q = query == "resume" ? ResumePath : Api.Query(allowFilters ? spec.Build(state.Values) : query);
            // Detail and playback fetch the full item independently.
            var fields = query == Server.HistoryQuery ? "UserData" : "Genres,UserData,MediaStreams,ChildCount,OriginalTitle,ProviderIds";
            return wall.Reset(q.Replace("Fields="+Server.Fields,"Fields="+fields));
        }
        var p = Stack(16, header, allowFilters ? FilterPanel(spec, state, count, Refresh, ct) : count, wall);
        ShowPage(p);
        var parentId = spec.Field("ParentId");
        Sidebar(
            title == "收藏" ? "收藏"
            : title == "观看历史" ? "观看历史"
            : query.Contains("SearchTerm=") ? "搜索"
            : !string.IsNullOrEmpty(parentId) ? "lib:" + parentId
            : title is "每日推荐" or "继续观看" or "最新入库" ? "首页"
            : "");

        await Refresh();
        if(!ct.IsCancellationRequested&&!offlineView&&pageStyle.Rating&&wall.Total>0&&
            parentId.Length>0&&spec.Kinds.Contains("Series"))
            _=Scores.Preload(Api,parentId,ct);
    }

    Task<Item[]> Episodes(Item i) =>
        Api.List($"Shows/{(i.Type == "Series" ? i.Id : i.SeriesId)}/Episodes?UserId={Api.U}&Fields={Server.Fields}" + (i.Type == "Season" ? "&SeasonId=" + i.Id : ""), page.Token);

    Control EpisodeRows(Item[] episodes)
    {
        var host=Stack(14);
        var list=Stack(14);
        var more=SecondaryBtn("更多剧集",()=>{});
        more.HorizontalAlignment=HorizontalAlignment.Center;
        host.Children.Add(list);host.Children.Add(more);
        int shown=0;
        void Append(){
            foreach(var episode in episodes.Skip(shown).Take(24)){
                var picture=new Grid{Width=Phone?132:360,Height=Phone?74:202,Background=Surface};
                picture.Children.Add(Glyph("movie",24,Dim));
                string? episodeImage = null;
                if (episode.ImageTags is { } tags)
                    episodeImage = tags.ContainsKey("Thumb") ? "Thumb" : tags.ContainsKey("Primary") ? "Primary" : null;
                // Prefer the episode-specific still/poster. Passing wide=true
                // without a kind asks Jellyfin for the series backdrop, which
                // makes every episode row show the same image.
                picture.Children.Add(Art(episode,Phone ? false : episodeImage == null,Phone ? 600 : 840,episodeImage));
                if(!Phone){
                    var quality=Row(4);
                    foreach(var tag in new[]{"1080p","HEVC"}) quality.Children.Add(PillTag(tag,Brushes.White,B("#179FE8"),B("#35FFFFFF"),13));
                    quality.Margin=new(8);quality.VerticalAlignment=VerticalAlignment.Top;quality.HorizontalAlignment=HorizontalAlignment.Left;
                    quality.IsHitTestVisible=false;picture.Children.Add(quality);
                    var play=Glyph("play_filled",25,Brushes.White);
                    var playBg=new Border{Width=54,Height=54,CornerRadius=new(12),Background=B("#66000000"),Child=play,
                        HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Padding=new(14)};
                    playBg.IsHitTestVisible=false;picture.Children.Add(playBg);
                    if(episode.CommunityRating>0){
                        var rating=PillTag($"★ {episode.CommunityRating:0.0}",RatingGold,B("#CC0B0C0F"),B("#55F5C451"),13);
                        rating.HorizontalAlignment=HorizontalAlignment.Right;rating.VerticalAlignment=VerticalAlignment.Bottom;rating.Margin=new(0,0,8,8);rating.IsHitTestVisible=false;picture.Children.Add(rating);
                    }
                }
                if(episode.Start>0&&episode.RunTimeTicks>0)
                    picture.Children.Add(new ProgressBar{VerticalAlignment=VerticalAlignment.Bottom,Height=4,Foreground=Accent,
                        Maximum=episode.RunTimeTicks.Value,Value=episode.Start});
                var cover=new Border{ClipToBounds=true,CornerRadius=new(12),Child=picture};
                var caption=Stack(6,T($"{episode.IndexNumber}. {episode.Name}",16,Ink,true,2));
                caption.Margin=new(16,0,0,0);caption.VerticalAlignment=VerticalAlignment.Center;
                var duration=TimeSpan.FromTicks(episode.RunTimeTicks??0);
                var hint=episode.UserData?.Played==true?"已观看":episode.Start>0?PosterProgress(episode.Start,episode.RunTimeTicks):"";
                caption.Children.Add(T(string.Join("  ·  ",new[]{duration.TotalSeconds>0?$"{(int)duration.TotalMinutes}分{duration.Seconds}秒":"",hint}.Where(x=>x.Length>0)),14,Dim,false,2));
                if(!Phone&&!string.IsNullOrWhiteSpace(episode.Overview))caption.Children.Add(T(episode.Overview,14,Dim,false,3));
                if(episode.RottenTomatoesScore is int episodeScore)caption.Children.Add(T($"🍅 {episodeScore}%",13,Ink,true));
                var launch=Flat(Pair(cover,caption,"Auto,*"),()=>_=Safe(()=>StartItem(episode)));
                AutomationProperties.SetName(launch,episode.Title);
                launch.Name="PlayEpisode";
                if(Phone){
                    var detail=IconBtn("more_detail","单集详情",()=>OpenItem(episode),19);
                    list.Children.Add(Pair(launch,detail));
                }else{
                    var actions=Row(12,
                        IconBtn("info","单集详情",()=>OpenItem(episode),21),
                        IconBtn("done_detail","标记观看",()=>_=Safe(async()=>await Api.Send($"Users/{Api.U}/PlayedItems/{episode.Id}",null,episode.UserData?.Played!=true)),21),
                        IconBtn("liked","收藏",()=>_=Safe(async()=>await Api.Send($"Users/{Api.U}/FavoriteItems/{episode.Id}",null,episode.UserData?.IsFavorite!=true)),21),
                        IconBtn("more_detail","更多操作",()=>OpenItem(episode),21));
                    actions.VerticalAlignment=VerticalAlignment.Center;
                    var row=Pair(launch,actions,"*,Auto");
                    row.Margin=new(0,0,0,4);
                    list.Children.Add(row);
                }
                shown++;
            }
            more.IsVisible=shown<episodes.Length;
        }
        more.Click+=(_,_)=>Append();
        Append();
        return host;
    }

    Control SeasonBrowser(Item[] episodes, Item seriesItem)
    {
        var seasons = episodes.GroupBy(i => i.ParentIndexNumber).ToArray();
        var next = episodes.FirstOrDefault(i => i.Start > 0) ?? episodes.FirstOrDefault(i => i.UserData?.Played != true) ?? episodes[0];
        var choose = new ComboBox
        {
            Name = "SeasonPicker",
            ItemsSource = seasons.Select(s => s.Key switch { 0 => "特别篇", null => "未分季", _ => $"第 {s.Key} 季" }).ToArray(),
            SelectedIndex = Array.FindIndex(seasons, s => s.Key == next.ParentIndexNumber),
            MinWidth = 120
        };
        var reverse = SecondaryBtn("倒序", () => { });
        reverse.Padding = new(14, 7);
        reverse.FontSize = 13;
        var count = T("", 13, Dim);
        var rack = new Border();
        bool descending = false;
        void RenderSeason()
        {
            if (choose.SelectedIndex < 0) return;
            var list = seasons[choose.SelectedIndex].ToArray();
            count.Text = $"已看 {list.Count(i => i.UserData?.Played == true)} / {list.Length} 集";
            if (descending) Array.Reverse(list);
            rack.Child = EpisodeRows(list);
            reverse.Content = descending ? "正序" : "倒序";
        }
        choose.SelectionChanged += (_, _) => RenderSeason();
        reverse.Click += (_, _) => { descending = !descending; RenderSeason(); };
        RenderSeason();
        var downloadSeason = IconBtn("download", "选择本季下载", () =>
        {
            if (choose.SelectedIndex >= 0)
                PickDownloads(episodes[0].SeriesName ?? "剧集", episodes, true, seasons[choose.SelectedIndex].Key);
        }, 18);
        downloadSeason.Name = "DownloadSeason";
        DescribeDownloadAction(downloadSeason);
        var bar = Pair(Pair(choose, count, "Auto,*"), Row(5, downloadSeason, reverse));
        count.Margin = new(10, 0, 0, 0);
        bar.VerticalAlignment = VerticalAlignment.Center;
        if(!Phone && !AndroidLayout){
            var cards=new ScrollViewer{HorizontalScrollBarVisibility=ScrollBarVisibility.Hidden,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled};
            var cardRow=Row(14);cards.Content=cardRow;
            for(int index=0;index<seasons.Length;index++){
                var seasonIndex=index;
                var season=seasons[seasonIndex];
                var art=new Grid{Width=220,Height=330,Background=Surface};
                // Season tiles use the series primary poster. Episode artwork is
                // usually a landscape still and becomes badly cropped here.
                art.Children.Add(Art(seriesItem,false,560));
                art.Children.Add(new Border{Background=new LinearGradientBrush{
                    StartPoint=new(0.5,0,RelativeUnit.Relative),EndPoint=new(0.5,1,RelativeUnit.Relative),
                    GradientStops=new(){new(Colors.Transparent,0.48),new(Color.FromArgb(220,0,0,0),1)}}});
                var countText=T($"{season.Count()} 集",13,Brushes.White,true);
                countText.Margin=new(10,0,0,10);countText.VerticalAlignment=VerticalAlignment.Bottom;
                art.Children.Add(countText);
                var label=T(season.Key switch{0=>"特别篇",null=>"未分季",_=>$"第 {season.Key} 季"},17,Ink,true);
                label.Margin=new(0,8,0,0);
                var tile=Stack(0,new Border{CornerRadius=new(12),ClipToBounds=true,Child=art},label);
                tile.Width=220;tile.Margin=new(0,0,0,4);
                var chooseTile=Flat(tile,()=>choose.SelectedIndex=seasonIndex,$"选择{label.Text}");
                cardRow.Children.Add(chooseTile);
            }
            var seasonHeading=Heading("季");
            return Stack(14,seasonHeading,cards,bar,rack);
        }
        return Stack(14, bar, rack);
    }

    async Task Details(Item original)
    {
        var ct = page.Token;
        var item = await Api.Detail(original.Id);
        ct.ThrowIfCancellationRequested();
        FullPage(true);

        var rootGrid = new Grid();
        var ambientLayer = new Border
        {
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            Height = Phone ? 460 : 760,
            Opacity = 0,
            Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(450) } }
        };
        rootGrid.Children.Add(ambientLayer);

        void ApplyDetailMood(Color mood)
        {
            ambientLayer.Background = AmbientColor.CreateAmbientGlow(mood, light);
            ambientLayer.Opacity = 1;
        }

        var full = new StackPanel();
        rootGrid.Children.Add(full);
        scroll.Content = rootGrid;

        bool seriesDesktop = !Phone && !AndroidLayout && item.Type is ("Series" or "Season");
        double coverWidth = Phone ? 112 : seriesDesktop ? Math.Clamp(Bounds.Width * 0.24, 260, 390) : Math.Clamp(Bounds.Width * 0.16, 162, 224);
        var heroHeight = Phone ? 250 : AndroidLayout ? Math.Clamp(Bounds.Height*.60,420,640) : seriesDesktop ? Math.Clamp(Bounds.Height * .68, 520, 720) : 450;
        var hero = new Grid { Height = heroHeight, Background = Surface };
        hero.Children.Add(Art(item, true, 1920, onAmbient: ApplyDetailMood));

        var bg = ((ISolidColorBrush)Base).Color;
        var solid = Color.FromArgb(AndroidLayout ? (light ? (byte)228 : (byte)210) : (byte)238, bg.R, bg.G, bg.B);
        var fade = Color.FromArgb(AndroidLayout ? (light ? (byte)130 : (byte)110) : (byte)140, bg.R, bg.G, bg.B);
        if (!Phone)
        {
            hero.Children.Add(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new(0, 0.5, RelativeUnit.Relative),
                    EndPoint = new(1, 0.5, RelativeUnit.Relative),
                    GradientStops = new()
                    {
                        new(solid, 0.0),
                        new(solid, 0.30),
                        new(fade, 0.62),
                        new(Colors.Transparent, 1.0),
                    }
                },
                IsHitTestVisible = false
            });
        }
        hero.Children.Add(new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new(0.5, 0, RelativeUnit.Relative),
                EndPoint = new(0.5, 1, RelativeUnit.Relative),
                GradientStops = new()
                {
                    new(Color.FromArgb(96, 0, 0, 0), 0.0),
                    new(Colors.Transparent, 0.34),
                    new(Color.FromArgb(165, bg.R, bg.G, bg.B), 0.80),
                    new(bg, 1.0),
                }
            },
            IsHitTestVisible = false
        });

        // Draggable invisible top edge
        var dragStrip = new Border
        {
            Height = 38,
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ZIndex = 8
        };
        WireDrag(dragStrip);
        hero.Children.Add(dragStrip);

        // Floating frosted circular Back button
        var back = new MotionButton(this)
        {
            Width = 36,
            Height = 36,
            CornerRadius = new(18),
            Background = B("#99101218"),
            BorderBrush = B("#30FFFFFF"),
            BorderThickness = new(1),
            Padding = new(0),
            Content = Glyph("arrow_back", 18, Brushes.White),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new(20, Phone ? 40 : 28, 0, 0),
            ZIndex = 12,
            Cursor = new Cursor(StandardCursorType.Hand),
            Template = new FuncControlTemplate<Button>((button, _) =>
            {
                var chrome = new Border
                {
                    CornerRadius = button.CornerRadius,
                    Background = B("#99101218"),
                    BorderBrush = B("#30FFFFFF"),
                    BorderThickness = new(1),
                    Child = new Avalonia.Controls.Presenters.ContentPresenter
                    {
                        Name = "CircleContent",
                        Content = button.Content,
                        Background = Brushes.Transparent,
                        BorderThickness = new(0),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                AnimateButton(button, chrome, icon: true);
                button.PointerEntered += (_, _) => { chrome.Background = B("#CC1E222E"); chrome.BorderBrush = B("#55FFFFFF"); };
                button.PointerExited += (_, _) => { chrome.Background = B("#99101218"); chrome.BorderBrush = B("#30FFFFFF"); };
                return chrome;
            })
        };
        ToolTip.SetTip(back, "返回");
        back.SetValue(AutomationProperties.NameProperty, "返回");
        back.Click += (_, _) => Back();
        ShowFloatingBack(back);

        full.Children.Add(hero);

        var content = Stack(24);
        content.Margin = Phone ? new(16, -64, 16, 48) : new(36, 12, 36, 48);
        if (AndroidLayout && !Phone) content.Margin = new(28, 12, 28, 48);
        full.Children.Add(content);

        // Poster Cover with crisp rim + elevated shadow
        var cover = new Border
        {
            Width = coverWidth,
            Height = Math.Round(coverWidth * 1.5),
            CornerRadius = new(12),
            BoxShadow = ElevatedShadow,
            Child = new Grid
            {
                Children =
                {
                    new Border
                    {
                        CornerRadius = new(12),
                        ClipToBounds = true,
                        Background = Surface,
                        Child = Art(item, false, 560)
                    },
                    new Border
                    {
                        CornerRadius = new(12),
                        BorderBrush = HairlineStrong,
                        BorderThickness = new(1),
                        IsHitTestVisible = false
                    }
                }
            }
        };

        var data = Stack(10, T(item.Title, Phone ? 21 : 30, Ink, true, 2));
        if (!string.IsNullOrWhiteSpace(item.OriginalTitle) && item.OriginalTitle != item.Name)
            data.Children.Add(T(item.OriginalTitle, 14, Dim));

        var metadata = string.Join("  ·  ", new[]
        {
            item.ProductionYear?.ToString(),
            item.RunTimeTicks > 0 ? $"{item.RunTimeTicks / 600000000} 分钟" : null,
            item.OfficialRating
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (metadata.Length > 0)
            data.Children.Add(T(metadata, 14, Dim));

        if (item.Genres?.Length > 0)
        {
            var genres = new WrapPanel();
            foreach (var genre in item.Genres.Take(6))
            {
                var g = genre;
                var chip = new Border
                {
                    Background = Surface,
                    BorderBrush = Hairline,
                    BorderThickness = new(1),
                    CornerRadius = new(6),
                    Padding = new(10, 3.5),
                    Child = T(g, 12, Ink, false)
                };
                var tag = Flat(chip, () => Go(() => Browse(g, "IncludeItemTypes=Movie,Series&Genres=" + Uri.EscapeDataString(g), true)), g, hoverFill: false);
                tag.PointerEntered += (_, _) => { chip.Background = SurfaceHover; chip.BorderBrush = HairlineStrong; };
                tag.PointerExited += (_, _) => { chip.Background = Surface; chip.BorderBrush = Hairline; };
                tag.Margin = new(0, 0, 7, 6);
                genres.Children.Add(tag);
            }
            data.Children.Add(genres);
        }

        // Compact tech & rating pills (neutral theme tokens + gold rating)
        var badges = new WrapPanel();
        var info = PosterInfo.From(item.MediaStreams);
        foreach (var tag in new[] { info.Quality, info.Range, info.Codec }.Where(t => !string.IsNullOrEmpty(t)).Take(Phone ? 2 : 3))
            badges.Children.Add(PillTag(tag!, Ink, SurfaceHover, Hairline, 12));
        foreach (var badge in badges.Children) badge.Margin = new(0,0,7,4);
        DetailScores(item,badges,ct);
        data.Children.Add(badges);

        data.Margin = Phone ? new(14, 68, 0, 0) : new(26, 0, 0, 0);
        data.VerticalAlignment = VerticalAlignment.Center;

        // Proportioned Action Row
        var playFg = AndroidLayout?AccentInk:new SolidColorBrush(light ? Colors.White : Color.Parse("#0B0C0F"));
        var playLabel = Row(8, Glyph("play_filled", 14, playFg), T(item.Start > 0 ? "继续播放" : "播放", 14, playFg, true));
        var play = PrimaryBtn("", () => _ = Safe(() => StartItem(item)),AndroidLayout);
        play.Content = playLabel;
        play.Height = 42;
        play.Width = Phone ? double.NaN : 164;
        play.Padding = new(20, 0);
        play.CornerRadius = new(Luma.Theme.RadiusSm);
        play.HorizontalAlignment = Phone ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;

        Button SquareAction(Control icon, Action click, string tip)
        {
            var b = new MotionButton(this)
            {
                Width = 40,
                Height = 40,
                CornerRadius = new(Luma.Theme.RadiusSm),
                Background = Surface,
                BorderBrush = Hairline,
                BorderThickness = new(1),
                Padding = new(0),
                Content = icon,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            b.Classes.Add("luma-btn");
            b.Classes.Add("motion-icon");
            b.Click += (_, _) => click();
            ToolTip.SetTip(b, tip);
            b.SetValue(AutomationProperties.NameProperty, tip);
            return b;
        }

        Button Toggle(bool favorite)
        {
            bool set = (favorite ? item.UserData?.IsFavorite : item.UserData?.Played) == true;
            var toggle = SquareAction(new Panel(), () => { }, "");
            void Draw()
            {
                IBrush iconColor = set ? (favorite ? Accent : StatusSuccess) : Ink;
                toggle.Content = Glyph(favorite ? (set ? "liked" : "unlike_detail") : "done_detail", 18, iconColor);
                toggle.BorderBrush = set ? Luma.Theme.WithAlpha(favorite ? AccentColor : ((ISolidColorBrush)StatusSuccess).Color, 110) : Hairline;
                var tip = favorite ? (set ? "取消收藏" : "收藏") : (set ? "标为未观看" : "标为已观看");
                ToolTip.SetTip(toggle, tip);
                toggle.SetValue(AutomationProperties.NameProperty, tip);
            }
            Draw();
            toggle.Click += (_, _) => _ = Safe(async () =>
            {
                toggle.IsEnabled = false;
                try
                {
                    await Api.Send($"Users/{Api.U}/{(favorite ? "FavoriteItems" : "PlayedItems")}/{item.Id}", null, set);
                    set = !set;
                    Draw();
                }
                finally
                {
                    toggle.IsEnabled = true;
                }
            });
            return toggle;
        }

        var actions = Row(8, Toggle(true), Toggle(false));
        if (item.Type is "Movie" or "Episode" or "Video")
        {
            var download = SquareAction(Glyph("download", 18, Ink), () => QueueDownload(item), "下载原文件");
            download.Name = "DownloadItem";
            DescribeDownloadAction(download);
            actions.Children.Add(download);
        }
        if (item.Type is "Series" or "Season")
        {
            var batch = SquareAction(Glyph("download", 18, Ink), () => OpenSeriesDownloads(item), "选集下载");
            batch.Name = "DownloadSeries";
            DescribeDownloadAction(batch);
            actions.Children.Add(batch);
        }
        var more = SquareAction(Glyph("more_detail", 18, Ink), () => { }, "更多");
        more.Click += (_, _) =>
        {
            var menu = new List<(string, Action)>();
            if (item.Type is "Movie" or "Episode")
                menu.Add(("从头播放", () => _ = Safe(() => Play(item with { UserData = (item.UserData ?? new State()) with { PlaybackPositionTicks = 0 } }))));
            if (item.SeriesId != null)
                menu.Add(("查看整部剧集", () => Go(() => Details(item with { Id = item.SeriesId }))));
            menu.Add(("离线下载", () => Go(DownloadPage)));
            menu.Add(("刷新", () => Go(current!, false)));
            menu.Add(("播放设置", () => Go(Settings)));
            Menu(more, menu.ToArray());
        };
        actions.Children.Add(more);
        actions.VerticalAlignment = VerticalAlignment.Center;

        if (AndroidLayout && !Phone)
        {
            cover.IsVisible = false;
            data.Margin = default;
            var trackPills = new WrapPanel { Margin = new(0, 2, 0, 0) };
            foreach (var track in (item.MediaStreams ?? []).Where(t => t.Type is "Audio" or "Subtitle").GroupBy(t => t.Type).Select(g => g.FirstOrDefault(t => t.IsDefault) ?? g.First()).Take(2))
            {
                var caption = track.DisplayTitle ?? track.Language ?? track.Codec;
                if (string.IsNullOrEmpty(caption)) continue;
                var tag = PillTag((track.Type == "Audio" ? "音轨 · " : "字幕 · ") + caption, Dim, SurfaceHover, Hairline, 12);
                tag.MaxWidth = 340;
                tag.Margin = new(0, 0, 8, 6);
                trackPills.Children.Add(tag);
            }
            if (trackPills.Children.Count > 0) data.Children.Add(trackPills);
        }
        var summary = Pair(cover, data, "Auto,*");
        if (Phone)
        {
            actions.Margin = new(10, 0, 0, 0);
            var phoneActions = Pair(play, actions, "*,Auto");
            phoneActions.SizeChanged += (_, e) =>
            {
                play.Padding = e.NewSize.Width < 365 ? new Thickness(7, 0) : new Thickness(20, 0);
                actions.Spacing = e.NewSize.Width < 365 ? 6 : 10;
            };
            content.Children.Add(summary);
            content.Children.Add(phoneActions);
        }
        else
        {
            var controls = Row(12, play, actions);
            controls.Margin = new(0, 6, 0, 0);
            data.Children.Add(controls);
            summary.Margin = AndroidLayout?new(28,54,28,20):seriesDesktop?new(48,48,48,34):new(36,72,36,20);
            summary.HorizontalAlignment = HorizontalAlignment.Left;
            summary.MaxWidth = seriesDesktop ? Math.Min(1180, Math.Max(760, Bounds.Width - coverWidth - 120)) : Math.Min(960, Math.Max(640, Bounds.Width - 72));
            summary.VerticalAlignment = VerticalAlignment.Bottom;
            hero.Children.Add(summary);

            if (item.ImageTags?.ContainsKey("Logo") == true)
            {
                var logo = Art(item, false, 650, "Logo");
                logo.Stretch = Stretch.Uniform;
                logo.MaxHeight = 100;
                logo.Width = Math.Min(280, Bounds.Width * 0.22);
                logo.Height = 100;
                logo.VerticalAlignment = VerticalAlignment.Bottom;
                logo.HorizontalAlignment = HorizontalAlignment.Right;
                logo.Margin = new(36, 0, 36, 28);
                logo.IsHitTestVisible = false;
                void FitLogo()
                {
                    var width = hero.Bounds.Width;
                    logo.Width = Math.Min(280, width * 0.22);
                    logo.IsVisible = width - 72 - summary.Bounds.Width >= logo.Width + 16;
                }
                hero.SizeChanged += (_, _) => FitLogo();
                summary.SizeChanged += (_, _) => FitLogo();
                hero.Children.Add(logo);
            }
            hero.SizeChanged += (_, e) =>
            {
                cover.Width = seriesDesktop ? Math.Clamp(e.NewSize.Width * .24, 260, 390) : Math.Clamp(e.NewSize.Width * .16, 162, 224);
                cover.Height = Math.Round(cover.Width * 1.5);
                summary.MaxWidth = seriesDesktop ? Math.Min(1180, Math.Max(760, e.NewSize.Width - cover.Width - 120)) : Math.Min(960, Math.Max(640, e.NewSize.Width - 72));
            };
        }

        // Resume progress bar
        if (item.Start > 0 && item.RunTimeTicks is long total && total > item.Start)
        {
            var done = TimeSpan.FromTicks(item.Start);
            var stamp = $"已看 {(int)done.TotalMinutes} 分钟  ·  剩余 {Math.Ceiling((total - item.Start) / 6e8)} 分钟";
            var progress = new ProgressBar
            {
                Maximum = total,
                Value = item.Start,
                Height = 3,
                CornerRadius = new(2),
                Foreground = Accent,
                Background = HairlineStrong,
                MaxWidth = 420,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            content.Children.Add(Stack(6, T(stamp, 13, Dim), progress));
        }

        // Overview (expandable on click)
        if (!string.IsNullOrWhiteSpace(item.Overview))
        {
            var overview = T(item.Overview, 15, AndroidLayout?Ink:Dim, false, Phone ? 4 : 3);
            overview.LineHeight = 26;
            overview.MaxWidth = 860;
            overview.HorizontalAlignment = HorizontalAlignment.Left;
            var description = Flat(overview, () => overview.MaxLines = overview.MaxLines == 0 ? (Phone ? 4 : 3) : 0, "点击展开或收起简介");
            description.HorizontalAlignment = HorizontalAlignment.Left;
            content.Children.Add(description);
        }

        // Seasons & Episodes
        if (item.Type is "Series" or "Season")
        {
            var episodes = await Episodes(item);
            ct.ThrowIfCancellationRequested();
            if (episodes.Length > 0) content.Children.Add(SeasonBrowser(episodes, item));
            else content.Children.Add(T("尚无可播放的剧集", 15, Dim));
        }

        // Chapters (16:9 rounded cards with dark vignette & tabular timestamp pill)
        if (item.Chapters?.Length > 1)
        {
            content.Children.Add(Heading("章节"));
            content.Children.Add(ScrollShelf(item.Chapters.Select((chapter, index) =>
            {
                var time = TimeSpan.FromTicks(chapter.StartPositionTicks);
                var stamp = $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";
                var w = Phone ? 188 : 228;
                var h = Math.Round(w * 9.0 / 16.0);
                var tile = new Grid { Width = w, Height = h, Background = Surface };
                tile.Children.Add(Art(item, true, 480));
                if (!string.IsNullOrWhiteSpace(chapter.ImageTag))
                    tile.Children.Add(Art(item, false, 480, $"Chapter/{index}"));
                tile.Children.Add(new Border
                {
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new(0.5, 0, RelativeUnit.Relative),
                        EndPoint = new(0.5, 1, RelativeUnit.Relative),
                        GradientStops = new()
                        {
                            new(Colors.Transparent, 0.25),
                            new(Color.FromArgb(205, 8, 10, 14), 1.0),
                        }
                    },
                    IsHitTestVisible = false
                });
                var tsText = T(stamp, 12, Brushes.White, true);
                var tsPill = new Border
                {
                    Background = B("#B30B0C0F"),
                    CornerRadius = new(5),
                    Padding = new(6, 2),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Child = tsText
                };
                var text = Stack(4, tsPill, T(chapter.Name ?? $"第 {index + 1} 章", 14, Brushes.White, true));
                text.VerticalAlignment = VerticalAlignment.Bottom;
                text.Margin = new(10);
                tile.Children.Add(text);
                tile.Children.Add(new Border
                {
                    CornerRadius = new(Luma.Theme.RadiusMd),
                    BorderBrush = Hairline,
                    BorderThickness = new(1),
                    IsHitTestVisible = false
                });
                return Flat(
                    new Border { Child = tile, CornerRadius = new(Luma.Theme.RadiusMd), ClipToBounds = true },
                    () => _ = Safe(() => Play(item with { UserData = (item.UserData ?? new State()) with { PlaybackPositionTicks = chapter.StartPositionTicks } })),
                    chapter.Name ?? $"第 {index + 1} 章");
            }), 14));
        }

        // Cast & Crew: 2:3 portrait with Name & Role cleanly BELOW the frame (never overlaid on faces!)
        if (item.People?.Length > 0)
        {
            content.Children.Add(Heading("演职人员"));
            content.Children.Add(ScrollShelf(item.People.Take(32).Select(person =>
            {
                double pw = Phone ? 100 : 124;
                double ph = Math.Round(pw * 1.5);
                var portrait = new Grid { Width = pw, Height = ph, Background = Surface };
                portrait.Children.Add(Glyph("user", 36, InkMuted));
                if (person.Id != null)
                    portrait.Children.Add(Art(item with { Id = person.Id, ImageTags = null }, false, 280));
                portrait.Children.Add(new Border
                {
                    CornerRadius = new(Luma.Theme.RadiusMd),
                    BorderBrush = Hairline,
                    BorderThickness = new(1),
                    IsHitTestVisible = false
                });

                var frameBox = new Border
                {
                    Width = pw,
                    Height = ph,
                    CornerRadius = new(Luma.Theme.RadiusMd),
                    BorderBrush = Hairline,
                    BorderThickness = new(1),
                    ClipToBounds = true,
                    Child = portrait
                };

                var caption = new StackPanel { Spacing = 2, Width = pw };
                var pName = T(person.Name, 14, Ink, true);
                pName.TextAlignment = TextAlignment.Left;
                caption.Children.Add(pName);
                if (!string.IsNullOrWhiteSpace(person.Role))
                {
                    var pRole = T(person.Role, 12, Dim);
                    pRole.TextAlignment = TextAlignment.Left;
                    caption.Children.Add(pRole);
                }

                Control card = Stack(8, frameBox, caption);
                if (string.IsNullOrWhiteSpace(person.Id)) return card;
                var actor = Flat(
                    card,
                    () => Go(() => Browse(person.Name + " · 相关作品", "PersonIds=" + Uri.EscapeDataString(person.Id) + "&IncludeItemTypes=Movie,Series,Episode", true)),
                    person.Name + " · 相关作品",
                    hoverFill: false);
                actor.PointerEntered += (_, _) => frameBox.BorderBrush = HairlineStrong;
                actor.PointerExited += (_, _) => frameBox.BorderBrush = Hairline;
                actor.Name = "CastMember";
                return actor;
            }), 14));
        }

        // Studios
        if (item.Studios?.Length > 0)
        {
            content.Children.Add(Row(10,
                T("制作公司", 14, InkMuted, true),
                T(string.Join("  /  ", item.Studios.Select(s => s.Name)), 14, Dim, false, 3)));
        }

        // Media Info card with 1px horizontal dividers & micro-tags
        if (item.MediaStreams?.Length > 0)
        {
            var streamList = item.MediaStreams.Where(t => t.Type is "Video" or "Audio" or "Subtitle").ToArray();
            var tracks = new StackPanel { Spacing = 0 };
            for (int i = 0; i < streamList.Length; i++)
            {
                var t = streamList[i];
                if (i > 0)
                    tracks.Children.Add(new Border { Height = 1, Background = Hairline, Margin = new(0) });

                var text = T(t.DisplayTitle ?? t.Codec ?? t.Type, 14, Ink, false, 2);
                text.Margin = new(12, 0, 10, 0);
                var tagsRow = Row(6);
                tagsRow.VerticalAlignment = VerticalAlignment.Center;
                if (t.IsDefault)
                    tagsRow.Children.Add(PillTag("默认", Accent, Luma.Theme.WithAlpha(AccentColor, light ? (byte)24 : (byte)32), Luma.Theme.WithAlpha(AccentColor, 70), 11));
                if (t.IsExternal)
                    tagsRow.Children.Add(PillTag("外挂", Dim, SurfaceHover, Hairline, 11));

                var line = new Grid { ColumnDefinitions = new("Auto,*,Auto"), Margin = new(0, 11) };
                var glyph = Glyph(t.Type.ToLowerInvariant() + "_stream", 16, Dim);
                line.Children.Add(glyph);
                Grid.SetColumn(text, 1);
                line.Children.Add(text);
                Grid.SetColumn(tagsRow, 2);
                line.Children.Add(tagsRow);
                tracks.Children.Add(line);
            }

            var trackBox = SurfaceCard(tracks, 12, new(16, 4));
            var chev = Glyph("chevron_right", 12, Dim);
            chev.RenderTransformOrigin = RelativePoint.Center;
            if (MotionEnabled)
            {
                EnsureTransitions(chev, new Avalonia.Animation.TransformOperationsTransition
                {
                    Property = RenderTransformProperty,
                    Duration = TimeSpan.FromMilliseconds(180),
                    Easing = new Avalonia.Animation.Easings.CubicEaseOut()
                });
            }
            var trackCountLabel = T("", 13, Dim);
            bool tracksOpen = streamList.Length <= 4;
            void Expand(bool show, bool animate)
            {
                tracksOpen = show;
                if (animate) AnimateReveal(trackBox, show, -6);
                else { trackBox.IsVisible = show; trackBox.Opacity = show ? 1 : 0; }
                chev.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse(show ? "rotate(90deg)" : "rotate(0deg)");
                trackCountLabel.Text = $"{streamList.Length} 条轨道  ·  {(show ? "收起" : "展开")}";
            }
            var disclosure = Flat(Row(10, T("媒体信息", 18, Ink, true), trackCountLabel, chev), () => Expand(!tracksOpen, true), "展开或收起媒体信息", hoverFill: false);
            disclosure.Name = "TrackDetails";
            disclosure.HorizontalAlignment = HorizontalAlignment.Left;
            disclosure.Padding = new(0, 4);
            Expand(tracksOpen, false);
            content.Children.Add(disclosure);
            content.Children.Add(trackBox);
        }

        // Similar recommendations
        try
        {
            var related = await Api.List($"Items/{item.Id}/Similar?UserId={Api.U}&Limit=12&Fields={Server.Fields}", ct);
            if (related.Length > 0 && !ct.IsCancellationRequested)
            {
                content.Children.Add(Heading("相关推荐"));
                content.Children.Add(Strip(related));
            }
        }
        catch (HttpRequestException) { }
    }
}
