using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Animation;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text.Editor;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class EditorOverlay
    {
        private DockPanel contextBar;
        private ScrollViewer contextScroll, teammateScroll;
        private Panel contextButtons, teammateTabs;
        private Border authority, authorityDot;
        private Border editorChat;
        private TextBlock editorComposerTitle;
        private Button editorComposerToggle;
        private bool editorChatMinimized;
        private TextBlock authorityName;
        private string authorityColor;
        private bool openingContext;

        private FrameworkElement BuildAuthority()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            authorityDot = ColorDot(EditorPalette.DefaultColor);
            authorityDot.Margin = new Thickness(0, 0, 5, 0);
            row.Children.Add(authorityDot);
            authorityName = new TextBlock { MaxWidth = 120, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            authorityName.SetResourceReference(TextBlock.ForegroundProperty, "CtText");
            row.Children.Add(authorityName);
            authority = new Border { Child = row, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
                Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(3, 1, 2, 1) };
            authority.SetResourceReference(Border.BackgroundProperty, "CtCard");
            return authority;
        }

        private void BuildContextBar()
        {
            contextBar = new DockPanel { LastChildFill = false };
            contextBar.Resources.MergedDictionaries.Add(SessionPanel.PanelStyles.Value);
            contextButtons = new WrapPanel();
            teammateTabs = new RightAlignedWrapPanel();
            contextScroll = ContextStrip(contextButtons);
            teammateScroll = ContextStrip(teammateTabs);
            DockPanel.SetDock(teammateScroll, Dock.Right);
            contextBar.Children.Add(contextScroll);
            contextBar.Children.Add(teammateScroll);
            BuildPingNotices();
            SessionPanel.ApplyPalette(contextBar.Resources);
            layer.AddAdornment(AdornmentPositioningBehavior.OwnerControlled, null, contextBar, contextBar, null);
            collaboration.Updated += UpdateContextBar;
            EditorPreferences.Changed += UpdateEditorChat;
            collaboration.EditorAiChanged += UpdateEditorChat;
            View.VisualElement.IsVisibleChanged += ContextVisibilityChanged;
            UpdateContextBar();
        }

        private void ContextVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
        {
            if ((bool)args.NewValue) UpdateContextBar();
        }

        private static ScrollViewer ContextStrip(Panel panel) => new ScrollViewer { Content = panel, MaxHeight = 76,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false, Margin = new Thickness(0, 0, 2, 0) };

        private void UpdateContextBar()
        {
            if (View.IsClosed || !View.VisualElement.IsVisible) return;
            if (IsRemote)
            {
                string name = collaboration.Participant(version.Source);
                authorityName.Text = name;
                authority.ToolTip = name + " owns this script context and saves its changes.";
                string color = collaboration.ParticipantColor(version.Source);
                if (authorityColor != color && SessionPanel.ColorBrush(color) is SolidColorBrush brush)
                {
                    authorityColor = color;
                    authority.BorderBrush = authorityDot.Background = brush;
                    authority.Effect = new DropShadowEffect { Color = brush.Color, ShadowDepth = 0, BlurRadius = 10, Opacity = 0.72 };
                }
            }
            contextButtons.Children.Clear();
            teammateTabs.Children.Clear();
            if (collaboration.FollowedUser != 0)
            {
                var stop = ContextButton("Stop Following", null, () => { collaboration.StopFollowing(); return Task.CompletedTask; });
                stop.ToolTip = collaboration.FollowStatus;
                AutomationProperties.SetHelpText(stop, collaboration.FollowStatus);
                contextButtons.Children.Add(stop);
            }
            if (IsRemote)
            {
                var back = ContextButton("Return to My Context", null, () => OpenLocal(collaboration.LocalContextFile(version)));
                back.IsEnabled = collaboration.LocalContextFile(version) != null;
                back.ToolTip = back.IsEnabled ? "Open your copy or return to your last local script." : "There is no local script to return to.";
                contextButtons.Children.Add(back);
            }

            uint scope = version?.Scope ?? collaboration.Scope;
            using (var choices = collaboration.ContextChoices(Path, scope, version?.Source ?? 0).GetEnumerator())
                while (choices.MoveNext())
                {
                    RemoteDocument choice = choices.Current;
                    string name = collaboration.Participant(choice.Source);
                    contextButtons.Children.Add(ContextButton(name, collaboration.ParticipantColor(choice.Source), () => collaboration.Follow(choice.Source, choice.Path)));
                }
            using (var teammates = collaboration.TeammateContexts().GetEnumerator())
                while (teammates.MoveNext())
                {
                    var item = teammates.Current;
                    RemoteDocument target = item.Version;
                    string title = System.IO.Path.GetFileName(target.Path);
                    string viewer = collaboration.Participant(item.Viewer), owner = collaboration.Participant(target.Source);
                    var tab = ContextButton(title, collaboration.ParticipantColor(target.Source), () => target.Source == SessionController.Instance.ClientId
                        ? OpenLocal(collaboration.LocalContextFile(target, allowFallback: false)) : collaboration.Follow(target.Source, target.Path));
                    tab.SetResourceReference(FrameworkElement.StyleProperty, "CtScriptTab");
                    tab.BorderBrush = SessionPanel.ColorBrush(collaboration.ParticipantColor(item.Viewer));
                    AnimatePingTab(tab, collaboration.PingFlashSeconds(item.Viewer, target));
                    tab.ToolTip = viewer + " · " + target.Path + " · " + owner + "’s context";
                    AutomationProperties.SetName(tab, viewer + " is viewing " + title + " in " + owner + "’s context");
                    teammateTabs.Children.Add(tab);
                }
            contextScroll.Visibility = contextButtons.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            teammateScroll.Visibility = teammateTabs.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateEditorChat();
            UpdatePingNotices();
            PlaceContextBar();
        }

        private void UpdateEditorChat()
        {
            if (View.IsClosed) return;
            bool chatShown = SessionController.Instance.Joined && EditorPreferences.ShowEditorChat;
            bool aiShown = EditorPreferences.ShowEditorAi && collaboration.EditorAiAvailable?.Invoke() == true;
            string heading = chatShown ? aiShown ? "Chat & AI Request" : "Chat" : "AI Request";
            bool show = View.VisualElement.IsVisible && (chatShown || aiShown);
            if (show && editorChat == null && collaboration.CreateEditorChat is Func<FrameworkElement> create)
            {
                editorChat = BuildEditorChatFrame(create(), heading, out var scroll, out var title, out var toggle);
                SessionPanel.ApplyPalette(editorChat.Resources);
                editorComposerTitle = title;
                editorComposerToggle = toggle;
                toggle.Click += (_, __) =>
                {
                    editorChatMinimized = !editorChatMinimized;
                    scroll.Visibility = title.Visibility = editorChatMinimized ? Visibility.Collapsed : Visibility.Visible;
                    toggle.Content = editorChatMinimized ? editorComposerTitle.Text : "Minimize";
                    PlaceContextBar();
                };
                editorChat.SizeChanged += (_, __) => PlaceContextBar();
                layer.AddAdornment(AdornmentPositioningBehavior.OwnerControlled, null, editorChat, editorChat, null);
            }
            if (editorChat != null)
            {
                editorChat.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                editorComposerTitle.Text = heading;
                if (editorChatMinimized) editorComposerToggle.Content = heading;
            }
            surface.InvalidateVisual();
            UpdatePingNotices();
            PlaceContextBar();
        }

        internal static Border BuildEditorChatFrame(FrameworkElement content, string heading, out ScrollViewer scroll, out TextBlock title, out Button toggle)
        {
            scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            title = new TextBlock { Text = heading, VerticalAlignment = VerticalAlignment.Center };
            title.SetResourceReference(TextBlock.ForegroundProperty, "CtText");
            toggle = new Button { Content = "Minimize", HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(6, 1, 6, 1) };
            var header = new DockPanel();
            DockPanel.SetDock(toggle, Dock.Right);
            header.Children.Add(toggle);
            header.Children.Add(title);
            var body = new DockPanel();
            DockPanel.SetDock(header, Dock.Top);
            body.Children.Add(header);
            body.Children.Add(scroll);
            var frame = new Border { Child = body, Padding = new Thickness(6), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1) };
            frame.Resources.MergedDictionaries.Add(SessionPanel.PanelStyles.Value);
            frame.SetResourceReference(Border.BackgroundProperty, "CtCard");
            frame.SetResourceReference(Border.BorderBrushProperty, "CtEdge");
            return frame;
        }

        private Button ContextButton(string title, string color, Func<Task> action)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var caption = new TextBlock { Text = title, MaxWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(caption);
            if (color != null) row.Children.Add(ColorDot(color));
            var button = new Button { Content = row, Margin = new Thickness(2, 2, 2, 0), Padding = new Thickness(7, 4, 7, 3), ToolTip = title };
            AutomationProperties.SetName(button, title);
            button.Click += async (_, __) =>
            {
                if (openingContext) return;
                openingContext = true;
                try { await action(); }
                catch (ScriptAccessException error)
                {
                    MessageBox.Show(error.Help, "Script Collaboration", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception error) when (error is InvalidOperationException || error is TimeoutException || error is IOException || error is System.Runtime.InteropServices.COMException)
                {
                    var feedback = new ToolTip { Content = error.Message, PlacementTarget = button, IsOpen = true };
                    var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                    timer.Tick += (_, __) => { timer.Stop(); feedback.IsOpen = false; };
                    timer.Start();
                }
                finally { openingContext = false; }
            };
            return button;
        }

        private static Border ColorDot(string color) => new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4),
            Background = SessionPanel.ColorBrush(color), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

        private static void AnimatePingTab(Button tab, double remaining)
        {
            if (remaining <= 0 || !(tab.BorderBrush is SolidColorBrush color)) return;
            var glow = new DropShadowEffect { Color = color.Color, ShadowDepth = 0, BlurRadius = 15, Opacity = 1 };
            tab.Effect = glow;
            double elapsed = 2.4 - remaining;
            var duration = TimeSpan.FromSeconds(remaining);
            if (!EditorPreferences.ReducedMotion)
            {
                Color original = color.Color;
                string rgb = $"#{original.R:X2}{original.G:X2}{original.B:X2}";
                var tinted = (Color)ColorConverter.ConvertFromString(PingFlash.Tint(rgb));
                var flash = new ColorAnimationUsingKeyFrames { Duration = duration };
                int phase = (int)(elapsed / 0.3);
                flash.KeyFrames.Add(new DiscreteColorKeyFrame(phase % 2 == 0 ? original : tinted, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                for (int i = phase + 1; i < 8; i++)
                    flash.KeyFrames.Add(new DiscreteColorKeyFrame(i % 2 == 0 ? original : tinted, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(i * 0.3 - elapsed))));
                glow.BeginAnimation(DropShadowEffect.ColorProperty, flash);
            }
            var end = new DoubleAnimationUsingKeyFrames { Duration = duration };
            end.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(duration)));
            glow.BeginAnimation(DropShadowEffect.OpacityProperty, end);
        }

        private void PlaceContextBar()
        {
            double width = Math.Max(0, View.ViewportWidth - 8);
            contextBar.Width = width;
            bool both = contextScroll.Visibility == Visibility.Visible && teammateScroll.Visibility == Visibility.Visible;
            bool sharedRow = both && width >= 420;
            DockPanel.SetDock(contextScroll, both && !sharedRow ? Dock.Top : Dock.Left);
            teammateScroll.MaxWidth = sharedRow ? width * 0.55 : width;
            contextScroll.MaxWidth = sharedRow ? width * 0.45 : width;
            contextBar.Measure(new Size(width, double.PositiveInfinity));
            Canvas.SetLeft(contextBar, View.ViewportLeft + 4);
            Canvas.SetTop(contextBar, View.ViewportTop + Math.Max(0, View.ViewportHeight - contextBar.DesiredSize.Height - 3));
            PlacePingNotices(width);
            if (editorChat?.Visibility == Visibility.Visible)
            {
                bool hasLeftButtons = contextScroll.Visibility == Visibility.Visible;
                double bottom = hasLeftButtons ? 7 + contextBar.DesiredSize.Height : 4;
                double availableHeight = Math.Max(0, View.ViewportHeight - bottom);
                editorChat.MaxHeight = Math.Min(availableHeight, View.ViewportHeight * 0.6);
                editorChat.ClipToBounds = true;
                editorChat.MaxWidth = width;
                editorChat.Width = editorChatMinimized ? double.NaN : Math.Min(width, 260);
                editorChat.Measure(new Size(editorChat.MaxWidth, editorChat.MaxHeight));
                Canvas.SetLeft(editorChat, View.ViewportLeft + 4);
                Canvas.SetTop(editorChat, View.ViewportTop + availableHeight - editorChat.DesiredSize.Height);
            }
        }

        private void ContextViewportChanged(object sender, EventArgs args)
        {
            AnchorToolbar();
            PlaceContextBar();
        }

        private Task OpenLocal(string file)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (file == null) throw new InvalidOperationException("There is no local script to return to.");
            collaboration.StopFollowing();
            collaboration.CancelFollow();
            VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, file, Guid.Empty, out _, out _, out IVsWindowFrame frame, out _);
            frame?.Show();
            return Task.CompletedTask;
        }
    }
}
