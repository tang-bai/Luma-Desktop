using System.Runtime.CompilerServices;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using Avalonia.Media.Transformation;

namespace Luma;

partial class MainWindow
{
    event Action? MotionChanged;

    void SetMotionEnabled(bool enabled)
    {
        if (MotionEnabled == enabled) return;
        MotionEnabled = enabled;
        MotionChanged?.Invoke();
    }

    sealed class MotionButton(MainWindow owner) : Button
    {
        protected override Type StyleKeyOverride => typeof(Button);
        public bool FixedHitArea { get; set; }

        public override void Render(DrawingContext context)
        {
            // Keep the original edges clickable while the template shrinks.
            if (FixedHitArea) context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            base.Render(context);
        }

        protected override void OnApplyTemplate(TemplateAppliedEventArgs args)
        {
            base.OnApplyTemplate(args);
            if (args.NameScope.Find("PART_ContentPresenter") is ContentPresenter face)
                owner.AnimateButton(this, face, Classes.Contains("motion-icon"), !Classes.Contains("motion-row"));
        }
    }

    static readonly TransformOperations RestScale = ParseTransform("scale(1)");
    static readonly TransformOperations IconPress = ParseTransform("scale(0.94)");
    static readonly TransformOperations TextPress = ParseTransform("scale(0.97)");

    void AnimateButton(Button button, Control face, bool icon, bool scale = true)
    {
        if (button is MotionButton target) target.FixedHitArea = scale;
        var easing = new CubicEaseOut();
        var zoom = new TransformOperationsTransition { Property = RenderTransformProperty, Easing = easing };
        var colors = new Transitions();
        void AddColor(AvaloniaProperty property) =>
            colors.Add(new BrushTransition { Property = property, Easing = easing });
        if (face is ContentPresenter)
        {
            AddColor(ContentPresenter.BackgroundProperty);
            AddColor(ContentPresenter.BorderBrushProperty);
            AddColor(ContentPresenter.ForegroundProperty);
        }
        else
        {
            AddColor(Border.BackgroundProperty);
            AddColor(Border.BorderBrushProperty);
        }
        if (scale)
        {
            face.RenderTransformOrigin = RelativePoint.Center;
            colors.Add(zoom);
        }

        void Hover()
        {
            var duration = TimeSpan.FromMilliseconds(button.IsPointerOver ? 150 : 180);
            foreach (var transition in colors)
                if (transition is BrushTransition brush) brush.Duration = duration;
        }

        void Press()
        {
            if (!scale || face.Transitions == null) return;
            zoom.Duration = TimeSpan.FromMilliseconds(button.IsPressed ? 80 : 180);
            face.RenderTransform = button.IsPressed ? (icon ? IconPress : TextPress) : RestScale;
        }

        void Reset()
        {
            face.Transitions = null;
            if (scale) face.RenderTransform = null;
        }

        void Refresh()
        {
            Reset();
            if (!MotionEnabled || !button.IsEffectivelyEnabled) return;
            Hover();
            if (scale) face.RenderTransform = RestScale;
            face.Transitions = colors;
            Press();
        }

        void Changed(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Button.IsEffectivelyEnabledProperty) Refresh();
            else if (e.Property == Button.IsPressedProperty) Press();
            else if (e.Property == Button.IsPointerOverProperty) Hover();
        }

        void Attach()
        {
            button.PropertyChanged += Changed;
            MotionChanged += Refresh;
            Refresh();
        }
        face.AttachedToVisualTree += (_, _) => Attach();
        face.DetachedFromVisualTree += (_, _) =>
        {
            button.PropertyChanged -= Changed;
            MotionChanged -= Refresh;
            Reset();
        };
        if (face.IsAttachedToVisualTree()) Attach();
    }

    bool returning;
    readonly ConditionalWeakTable<Control, StrongBox<int>> motionGen = new();

    int NextMotionGen(Control target)
    {
        var box = motionGen.GetValue(target, static _ => new StrongBox<int>(0));
        return ++box.Value;
    }

    int CurrentMotionGen(Control target)
        => motionGen.TryGetValue(target, out var box) ? box.Value : 0;

    static void EnsureTransitions(Control control, params ITransition[] additions)
    {
        var list = control.Transitions ?? new Transitions();
        foreach (var addition in additions)
        {
            if (addition is TransitionBase tb)
            {
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    if (list[i] is TransitionBase existing && existing.Property == tb.Property)
                        list.RemoveAt(i);
                }
            }
            list.Add(addition);
        }
        control.Transitions = list;
    }

    static TransformOperations ParseTransform(string spec) => TransformOperations.Parse(spec);
    static string TranslateY(double y) => FormattableString.Invariant($"translateY({y:0.##}px)");
    static readonly TransformOperations IdentityTransform = TransformOperations.Parse("translateY(0px) scale(1)");

    // Set initial visual state synchronously before attach so views never flash at Opacity=1.
    void EnterView(Control view, double offset = 14)
    {
        int gen = NextMotionGen(view);
        if (!MotionEnabled || !IsLoaded)
        {
            view.Opacity = 1;
            view.RenderTransform = null;
            return;
        }
        var existing = view.Transitions;
        view.Transitions = null;
        view.Opacity = 0;
        view.RenderTransformOrigin = RelativePoint.Center;
        view.RenderTransform = ParseTransform(TranslateY(offset));
        view.Transitions = existing;

        EnsureTransitions(view,
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(220), Easing = new CubicEaseOut() },
            new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(250), Easing = new CubicEaseOut() });

        void Run()
        {
            if (CurrentMotionGen(view) != gen) return;
            if (!MotionEnabled) { view.Opacity = 1; view.RenderTransform = null; return; }
            view.Opacity = 1;
            view.RenderTransform = ParseTransform("translateY(0px)");
        }

        if (view.IsLoaded)
        {
            Dispatcher.UIThread.Post(Run, DispatcherPriority.Render);
        }
        else
        {
            void OnLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
            {
                view.Loaded -= OnLoaded;
                Dispatcher.UIThread.Post(Run, DispatcherPriority.Render);
            }
            view.Loaded += OnLoaded;
        }
    }

    void EnterDialog(Control overlay, Control dialog)
    {
        int gen = NextMotionGen(overlay);
        NextMotionGen(dialog);
        if (!MotionEnabled)
        {
            overlay.Opacity = 1;
            dialog.Opacity = 1;
            dialog.RenderTransform = null;
            return;
        }
        var existingOverlay = overlay.Transitions;
        overlay.Transitions = null;
        overlay.Opacity = 0;
        overlay.Transitions = existingOverlay;

        var existingDialog = dialog.Transitions;
        dialog.Transitions = null;
        dialog.Opacity = 0;
        dialog.RenderTransformOrigin = RelativePoint.Center;
        dialog.RenderTransform = ParseTransform("translateY(10px) scale(0.96)");
        dialog.Transitions = existingDialog;

        EnsureTransitions(overlay,
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(160), Easing = new CubicEaseOut() });
        EnsureTransitions(dialog,
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(200), Easing = new CubicEaseOut() },
            new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(200), Easing = new CubicEaseOut() });

        void Run()
        {
            if (CurrentMotionGen(overlay) != gen) return;
            overlay.Opacity = 1;
            dialog.Opacity = 1;
            dialog.RenderTransform = MotionEnabled ? IdentityTransform : null;
        }

        if (overlay.IsLoaded)
        {
            Dispatcher.UIThread.Post(Run, DispatcherPriority.Render);
        }
        else
        {
            void OnLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
            {
                overlay.Loaded -= OnLoaded;
                Dispatcher.UIThread.Post(Run, DispatcherPriority.Render);
            }
            overlay.Loaded += OnLoaded;
        }
    }

    void ExitDialog(Panel host, Control overlay, Control dialog, Action? after = null)
    {
        overlay.IsHitTestVisible = false;
        int gen = NextMotionGen(overlay);
        NextMotionGen(dialog);
        if (!MotionEnabled)
        {
            host.Children.Remove(overlay);
            after?.Invoke();
            return;
        }
        EnsureTransitions(overlay,
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(120), Easing = new CubicEaseIn() });
        EnsureTransitions(dialog,
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(120), Easing = new CubicEaseIn() },
            new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(120), Easing = new CubicEaseIn() });

        overlay.Opacity = 0;
        dialog.Opacity = 0;
        dialog.RenderTransform = ParseTransform("translateY(6px) scale(0.97)");

        _ = Finish();
        async Task Finish()
        {
            await Task.Delay(130);
            if (CurrentMotionGen(overlay) == gen)
            {
                host.Children.Remove(overlay);
                after?.Invoke();
            }
        }
    }

    void AnimateReveal(Control target, bool show, double offset = -6)
    {
        int gen = NextMotionGen(target);
        if (!MotionEnabled)
        {
            target.IsVisible = show;
            target.Opacity = show ? 1 : 0;
            target.RenderTransform = null;
            return;
        }

        if (show)
        {
            var existing = target.Transitions;
            target.Transitions = null;
            target.IsVisible = true;
            target.Opacity = 0;
            target.RenderTransformOrigin = RelativePoint.Center;
            target.RenderTransform = ParseTransform(TranslateY(offset));
            target.Transitions = existing;
            EnsureTransitions(target,
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(180), Easing = new CubicEaseOut() },
                new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(180), Easing = new CubicEaseOut() });
            Dispatcher.UIThread.Post(() =>
            {
                if (CurrentMotionGen(target) != gen) return;
                if (!MotionEnabled) { target.Opacity = 1; target.RenderTransform = null; return; }
                target.Opacity = 1;
                target.RenderTransform = ParseTransform("translateY(0px)");
            }, DispatcherPriority.Render);
        }
        else
        {
            if (!target.IsVisible) return;
            EnsureTransitions(target,
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(130), Easing = new CubicEaseIn() },
                new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(130), Easing = new CubicEaseIn() });
            target.Opacity = 0;
            target.RenderTransform = ParseTransform(TranslateY(offset));
            _ = Hide();
            async Task Hide()
            {
                await Task.Delay(135);
                if (CurrentMotionGen(target) == gen)
                    target.IsVisible = false;
            }
        }
    }

    void AnimateToast(Control toast, bool show)
    {
        int gen = NextMotionGen(toast);
        if (!MotionEnabled)
        {
            toast.IsVisible = show;
            toast.Opacity = show ? 1 : 0;
            toast.RenderTransform = null;
            return;
        }

        if (show)
        {
            bool wasVisible = toast.IsVisible && toast.Opacity > 0.01;
            if (!wasVisible)
            {
                var existing = toast.Transitions;
                toast.Transitions = null;
                toast.IsVisible = true;
                toast.Opacity = 0;
                toast.RenderTransformOrigin = RelativePoint.Center;
                toast.RenderTransform = ParseTransform("translateY(8px)");
                toast.Transitions = existing;
            }
            EnsureTransitions(toast,
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(170), Easing = new CubicEaseOut() },
                new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(170), Easing = new CubicEaseOut() });
            Dispatcher.UIThread.Post(() =>
            {
                if (CurrentMotionGen(toast) != gen) return;
                if (!MotionEnabled) { toast.Opacity = 1; toast.RenderTransform = null; return; }
                toast.Opacity = 1;
                toast.RenderTransform = ParseTransform("translateY(0px)");
            }, DispatcherPriority.Render);
        }
        else
        {
            if (!toast.IsVisible) return;
            EnsureTransitions(toast,
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(150), Easing = new CubicEaseIn() },
                new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(150), Easing = new CubicEaseIn() });
            toast.Opacity = 0;
            toast.RenderTransform = ParseTransform("translateY(8px)");
            _ = Hide();
            async Task Hide()
            {
                await Task.Delay(160);
                if (CurrentMotionGen(toast) == gen)
                    toast.IsVisible = false;
            }
        }
    }

    void AnimatePopover(Control popover, bool show, Action? afterHide = null)
    {
        int gen = NextMotionGen(popover);
        if (!MotionEnabled)
        {
            popover.IsVisible = show;
            popover.Opacity = show ? 1 : 0;
            popover.RenderTransform = null;
            if (!show) afterHide?.Invoke();
            return;
        }

        if (show)
        {
            var existing = popover.Transitions;
            popover.Transitions = null;
            popover.IsVisible = true;
            popover.Opacity = 0;
            popover.RenderTransformOrigin = RelativePoint.Center;
            popover.RenderTransform = ParseTransform("translateX(14px)");
            popover.Transitions = existing;
            EnsureTransitions(popover,
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(190), Easing = new CubicEaseOut() },
                new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(190), Easing = new CubicEaseOut() });
            Dispatcher.UIThread.Post(() =>
            {
                if (CurrentMotionGen(popover) != gen) return;
                if (!MotionEnabled) { popover.Opacity = 1; popover.RenderTransform = null; return; }
                popover.Opacity = 1;
                popover.RenderTransform = ParseTransform("translateX(0px)");
            }, DispatcherPriority.Render);
        }
        else
        {
            if (!popover.IsVisible) { afterHide?.Invoke(); return; }
            EnsureTransitions(popover,
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(140), Easing = new CubicEaseIn() },
                new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(140), Easing = new CubicEaseIn() });
            popover.Opacity = 0;
            popover.RenderTransform = ParseTransform("translateX(14px)");
            _ = Hide();
            async Task Hide()
            {
                await Task.Delay(150);
                if (CurrentMotionGen(popover) == gen)
                {
                    popover.IsVisible = false;
                    afterHide?.Invoke();
                }
            }
        }
    }

    void AnimateHudFade(Control hud, bool show)
    {
        int gen = NextMotionGen(hud);
        if (!MotionEnabled)
        {
            hud.IsVisible = show;
            hud.IsHitTestVisible = show;
            hud.Opacity = show ? 1 : 0;
            return;
        }

        if (show)
        {
            if (!hud.IsVisible)
            {
                var existing = hud.Transitions;
                hud.Transitions = null;
                hud.Opacity = 0;
                hud.IsVisible = true;
                hud.Transitions = existing;
            }
            hud.IsHitTestVisible = true;
            EnsureTransitions(hud,
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(160), Easing = new CubicEaseOut() });
            Dispatcher.UIThread.Post(() =>
            {
                if (CurrentMotionGen(hud) != gen) return;
                hud.Opacity = 1;
            }, DispatcherPriority.Render);
        }
        else
        {
            if (!hud.IsVisible) return;
            hud.IsHitTestVisible = false;
            EnsureTransitions(hud,
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(260), Easing = new CubicEaseInOut() });
            hud.Opacity = 0;
            _ = Hide();
            async Task Hide()
            {
                await Task.Delay(270);
                if (CurrentMotionGen(hud) == gen)
                    hud.IsVisible = false;
            }
        }
    }
}
