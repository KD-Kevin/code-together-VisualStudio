using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class SessionPanel
    {
        private event Action ComposerSizeChanged;

        private void BuildMisc(StackPanel page)
        {
            var drawing = Card(page, "Drawing");
            AddSlider(drawing, "Pencil and Shape Width", EditorPreferences.StrokeWidth, 1, 16, 1, value => EditorPreferences.SetNumber("strokeWidth", (int)value));
            AddSlider(drawing, "Eraser Brush Radius", EditorPreferences.EraserRadius, 3, 48, 1, value => EditorPreferences.SetNumber("eraserRadius", (int)value));
            var highlights = Card(page, "Highlights");
            var toggleHighlight = new CheckBox { Content = "Rehighlight to unhighlight", IsChecked = EditorPreferences.ToggleHighlight };
            AddSwitch(highlights, toggleHighlight);
            toggleHighlight.Click += async (_, __) => await Run(() =>
            {
                EditorPreferences.Set("toggleHighlight", toggleHighlight.IsChecked == true);
                return Task.CompletedTask;
            });
            AddSlider(highlights, "Duration (s)", EditorPreferences.HighlightSeconds, 0, 600, 1, value => EditorPreferences.SetNumber("highlightSeconds", (int)value));
            highlights.Children.Add(MutedNote("0 keeps highlights for the session."));
            AddSlider(highlights, "Transparency (%)", EditorPreferences.HighlightTransparency, 10, 75, 1,
                value => EditorPreferences.SetNumber("highlightTransparency", (int)value));
            AddChoice(highlights, "Typing Inside", new[] { "Extend Highlight", "Remove Highlight" },
                EditorPreferences.RemoveEditedHighlight ? "Remove Highlight" : "Extend Highlight",
                value => EditorPreferences.Set("removeEditedHighlight", value == "Remove Highlight"));
            BuildLocalScriptPermissions(page, includeProjectAccess: true);
            var ping = Card(page, "Context Ping");
            var bindings = new[] { "Middle Click", "Left Click", "Right Click", "Mouse Back", "Mouse Forward", "Space" }
                .Concat(Enumerable.Range('A', 26).Select(value => ((char)value).ToString()))
                .Concat(Enumerable.Range(1, 12).Select(value => "F" + value)).ToArray();
            AddChoice(ping, "Notification Mode", new[] { "Default", "Simple" }, EditorPreferences.SimplePings ? "Simple" : "Default",
                value => EditorPreferences.Set("pingMode", value));
            var popup = new CheckBox { Content = "Show Ping Popup", IsChecked = EditorPreferences.ShowPingPopup };
            AddSwitch(ping, popup);
            popup.Click += async (_, __) => await Run(() =>
            {
                EditorPreferences.Set("showPingPopup", popup.IsChecked == true);
                return Task.CompletedTask;
            });
            var chatPings = new CheckBox { Content = "Show Ping History in Chat", IsChecked = EditorPreferences.PingChatHistory };
            AddSwitch(ping, chatPings);
            chatPings.Click += async (_, __) => await Run(() =>
            {
                EditorPreferences.Set("pingChatHistory", chatPings.IsChecked == true);
                return Task.CompletedTask;
            });
            AddChoice(ping, "Ping Binding", bindings, EditorPreferences.PingBinding, value => EditorPreferences.Set("pingBinding", value));
            AddChoice(ping, "Modifier", new[] { "None", "Shift", "Control", "Alt" }, EditorPreferences.PingModifier, value => EditorPreferences.Set("pingModifier", value));
            AddSlider(ping, "Duration (s)", EditorPreferences.PingSeconds, 0.5, 30, 0.5, value => EditorPreferences.Set("pingSeconds", value));
            AddSlider(ping, "Size", EditorPreferences.PingSize, 0.25, 3, 0.05, value => EditorPreferences.Set("pingSize", value));
            var motion = new CheckBox { Content = "Reduced Motion", IsChecked = EditorPreferences.ReducedMotion };
            AddSwitch(ping, motion);
            motion.Click += async (_, __) => await Run(() =>
            {
                EditorPreferences.Set("reducedMotion", motion.IsChecked == true);
                return Task.CompletedTask;
            });
            var presence = Card(page, "Editor Presence");
            var cursors = new CheckBox { Content = "Show Live Cursors", IsChecked = EditorPreferences.ShowLiveCursors };
            AddSwitch(presence, cursors);
            cursors.Click += async (_, __) => await Run(() =>
            {
                EditorPreferences.Set("liveCursors", cursors.IsChecked == true);
                return Task.CompletedTask;
            });
            var audio = Card(page, "Audio");
            AddAudio(audio, "Join");
            AddAudio(audio, "Disconnect");
            AddAudio(audio, "Ping");
        }

        private static void AddSwitch(Panel parent, CheckBox toggle)
        {
            toggle.SetResourceReference(FrameworkElement.StyleProperty, "CtSwitch");
            toggle.Margin = new Thickness(0, 3, 0, 3);
            parent.Children.Add(toggle);
        }

        private void AddChoice(Panel parent, string label, string[] choices, string selected, Action<string> save)
        {
            var input = new ComboBox { ItemsSource = choices, SelectedItem = selected, Margin = new Thickness(0, 2, 0, 3) };
            AddSettingsField(parent, label, input);
            input.SelectionChanged += async (_, __) =>
            {
                if (input.SelectedItem is string value) await Run(() => { save(value); return Task.CompletedTask; });
            };
        }

        private static void AddSettingsField(Panel parent, string label, FrameworkElement field)
        {
            var title = Label(label);
            title.Width = 104;
            title.VerticalAlignment = VerticalAlignment.Center;
            var row = new DockPanel();
            row.Children.Add(title);
            row.Children.Add(field);
            AutomationProperties.SetLabeledBy(field, title);
            parent.Children.Add(row);
        }

        private void AddSlider(Panel parent, string label, double value, double minimum, double maximum, double step, Action<double> save)
        {
            var input = Field(label, 12);
            input.Width = 52;
            var slider = new Slider { Minimum = minimum, Maximum = maximum, TickFrequency = step, IsSnapToTickEnabled = true,
                IsMoveToPointEnabled = true, Value = value, Margin = new Thickness(3, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(slider, label + " Slider");
            string Format(double number) => number.ToString("0.##", CultureInfo.InvariantCulture);
            input.Text = Format(value);
            bool updating = false;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            void Commit(double next)
            {
                timer.Stop();
                _ = Run(() => { save(next); return Task.CompletedTask; });
            }
            timer.Tick += (_, __) => Commit(slider.Value);
            slider.ValueChanged += (_, __) =>
            {
                if (updating) return;
                input.Text = Format(slider.Value);
                timer.Stop();
                timer.Start();
            };
            void CommitInput()
            {
                if (!double.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double next) || double.IsNaN(next))
                {
                    input.Text = Format(slider.Value);
                    return;
                }
                next = Math.Round(Math.Max(minimum, Math.Min(maximum, next)), step >= 1 ? 0 : 2);
                if (input.Text == Format(slider.Value)) return;
                updating = true;
                slider.Value = next;
                input.Text = Format(next);
                updating = false;
                Commit(next);
            }
            input.LostKeyboardFocus += (_, __) => CommitInput();
            input.KeyDown += (_, args) =>
            {
                if (args.Key != Key.Enter) return;
                args.Handled = true;
                CommitInput();
            };
            var row = new DockPanel();
            DockPanel.SetDock(input, Dock.Right);
            row.Children.Add(input);
            row.Children.Add(slider);
            AddSettingsField(parent, label, row);
            AutomationProperties.SetLabeledBy(input, AutomationProperties.GetLabeledBy(row));
        }

        private void AddAudio(StackPanel parent, string key)
        {
            string clip = EditorPreferences.Clip(key);
            double volume = EditorPreferences.Volume(key);
            AddChoice(parent, key + " Sound", EditorPreferences.Clips(key), clip, value =>
            {
                SharedFiles.SetPreference(EditorPreferences.AudioKey(key, "clip"), value);
                clip = value;
            });
            AddSlider(parent, key + " Volume", volume, 0, 1, 0.01, value =>
            {
                SharedFiles.SetPreference(EditorPreferences.AudioKey(key, "volume"), value);
                volume = value;
            });
            var previewSound = Button("Preview " + key, () =>
            {
                EditorPreferences.Play(key, clip, volume);
                return Task.CompletedTask;
            });
            previewSound.HorizontalAlignment = HorizontalAlignment.Stretch;
            parent.Children.Add(previewSound);
        }

        private static string ComposerKey(bool ai) => ai ? "code-together.ai.input-lines" : "code-together.chat.input-lines";

        private static int ComposerRows(bool ai)
        {
            var saved = SharedFiles.Preference(ComposerKey(ai));
            return saved is Newtonsoft.Json.Linq.JValue && int.TryParse((string)saved, out int value) ? Math.Max(2, Math.Min(8, value)) :
                EditorPreferences.Number(ai ? "aiLines" : "chatLines", ai ? 3 : 5, 2, 8);
        }

        private void AddComposerSlider(Panel parent, string label, bool ai)
        {
            AddSlider(parent, label, ComposerRows(ai), 2, 8, 1, value =>
            {
                SharedFiles.SetPreference(ComposerKey(ai), (int)value);
                ComposerSizeChanged?.Invoke();
            });
        }

        private void ConfigureComposer(TextBox input, bool ai)
        {
            void UpdateSize()
            {
                int rows = ComposerRows(ai);
                input.AcceptsReturn = true;
                input.Height = 12 + 16 * rows;
                input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                input.TextWrapping = TextWrapping.Wrap;
            }
            UpdateSize();
            input.Loaded += (_, __) => { ComposerSizeChanged += UpdateSize; UpdateSize(); };
            input.Unloaded += (_, __) => ComposerSizeChanged -= UpdateSize;
        }
    }
}
