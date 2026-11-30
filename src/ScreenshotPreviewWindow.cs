using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.Shell;

namespace CodeTogether.VisualStudio
{
    [Guid("3114B5DD-A602-4948-A9EF-1B4D4C832BC9")]
    public sealed class ScreenshotPreviewWindow : ToolWindowPane
    {
        public ScreenshotPreviewWindow()
        {
            Caption = "Code Together Screenshot Preview";
            var scenario = new ScreenshotScenario();
            var panel = new StackPanel { Margin = new Thickness(12) };
            var note = new TextBlock { Text = "Stage sample data in the Code Together window and your open script.", TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(note);
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) };
            panel.Children.Add(status);

            Choose("Connection", Enum.GetValues(typeof(PreviewConnection)), scenario.Connection, value => scenario.Connection = (PreviewConnection)value);
            Choose("Local Role", Enum.GetValues(typeof(PreviewRole)), scenario.Role, value => scenario.Role = (PreviewRole)value);
            Choose("AI Agent", Enum.GetValues(typeof(PreviewAgent)), scenario.Agent, value => scenario.Agent = (PreviewAgent)value);
            var counts = new int[ScreenshotScenario.Names.Length];
            for (int i = 0; i < counts.Length; i++) counts[i] = i + 1;
            Choose("Participants", counts, scenario.Participants, value => scenario.Participants = (int)value);
            for (int i = 0; i < ScreenshotScenario.Names.Length; i++)
            {
                int participant = i;
                Choose(ScreenshotScenario.Names[i] + " Activity", ScreenshotScenario.Activities, scenario.Poses[i], value => scenario.Poses[participant] = (string)value);
            }

            Toggle("Example Chat", scenario.Chat, value => scenario.Chat = value);
            Toggle("Editor Chat and AI Request", scenario.EditorChat, value => scenario.EditorChat = value);
            Toggle("Compact Presence", scenario.Compact, value => scenario.Compact = value);
            Toggle("Editor Cursors and Annotations", scenario.EditorActivity, value => scenario.EditorActivity = value);
            ActionButton("Apply Preview", () =>
            {
                SessionController.Instance.ApplyScreenshotPreview(scenario);
                status.Text = "Screenshot Preview is active.";
            });
            ActionButton("Stage Active Script", () => EditorCollaboration.Instance.StagePreviewEditor(force: true));
            ActionButton("Preview Incoming Ping", () => EditorCollaboration.Instance.StagePreviewPing());
            ActionButton("Preview Ping Cursor", () => EditorCollaboration.Instance.StagePreviewCursor("Ping"));
            ActionButton("Preview Eraser Cursor", () => EditorCollaboration.Instance.StagePreviewCursor("Brush"));
            ActionButton("Stop Preview", () => { SessionController.Instance.StopScreenshotPreview(); status.Text = "Screenshot Preview stopped."; });
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

            void Choose(string title, System.Collections.IEnumerable values, object selected, Action<object> change)
            {
                panel.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0, 5, 0, 2) });
                var choice = new ComboBox { ItemsSource = values, SelectedItem = selected };
                System.Windows.Automation.AutomationProperties.SetName(choice, title);
                choice.SelectionChanged += (_, __) => { if (choice.SelectedItem != null) change(choice.SelectedItem); };
                panel.Children.Add(choice);
            }

            void Toggle(string title, bool initial, Action<bool> change)
            {
                var toggle = new CheckBox { Content = title, IsChecked = initial, Margin = new Thickness(0, 5, 0, 0) };
                toggle.Click += (_, __) => change(toggle.IsChecked == true);
                panel.Children.Add(toggle);
            }

            void ActionButton(string title, Action action)
            {
                var button = new Button { Content = title, Margin = new Thickness(0, 5, 0, 0) };
                button.Click += (_, __) =>
                {
                    try { action(); }
                    catch (InvalidOperationException error) { status.Text = error.Message; }
                };
                panel.Children.Add(button);
            }
        }

        protected override void OnClose()
        {
            SessionController.Instance.StopScreenshotPreview();
            base.OnClose();
        }
    }
}
