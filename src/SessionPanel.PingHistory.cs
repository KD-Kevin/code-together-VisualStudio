using System.Windows;
using System.Windows.Controls;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class SessionPanel
    {
        private void BuildPingHistory(Panel parent)
        {
            var rows = new StackPanel();
            var history = new Expander { Header = "Recent Pings", Content = new ScrollViewer { Content = rows, MaxHeight = 130 },
                Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
            parent.Children.Add(history);
            history.Expanded += (_, __) => Render();
            history.Loaded += (_, __) =>
            {
                documents.Updated += Render;
                EditorPreferences.Changed += Render;
                Render();
            };
            history.Unloaded += (_, __) => { documents.Updated -= Render; EditorPreferences.Changed -= Render; };

            void Render()
            {
                var pings = documents.PingHistory;
                bool show = !EditorPreferences.SimplePings && EditorPreferences.PingChatHistory && pings.Count != 0;
                history.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                if (!show || !history.IsExpanded) return;
                rows.Children.Clear();
                for (int i = pings.Count - 1; i >= 0; i--)
                {
                    var ping = pings[i];
                    var go = Button(documents.Participant(ping.Source) + " · " + System.IO.Path.GetFileName(ping.Path), () => documents.GoToPing(ping));
                    go.ToolTip = "Go to ping in " + ping.Path;
                    go.IsEnabled = documents.CanGoToPing(ping);
                    rows.Children.Add(go);
                }
            }
        }
    }
}
