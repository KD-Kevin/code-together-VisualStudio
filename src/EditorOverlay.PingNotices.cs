using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.Text.Editor;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class EditorOverlay
    {
        private Border pingNotices;
        private StackPanel pingNoticeRows;
        private bool showAllPings;

        private void BuildPingNotices()
        {
            pingNoticeRows = new StackPanel();
            var items = new ScrollViewer { MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = pingNoticeRows };
            pingNotices = new Border { Child = items, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Padding = new Thickness(4),
                Visibility = Visibility.Collapsed, Resources = contextBar.Resources };
            pingNotices.SetResourceReference(Border.BackgroundProperty, "CtCard");
            pingNotices.SetResourceReference(Border.BorderBrushProperty, "CtEdge");
            layer.AddAdornment(AdornmentPositioningBehavior.OwnerControlled, null, pingNotices, pingNotices, null);
        }

        private void UpdatePingNotices()
        {
            if (pingNotices == null) return;
            pingNoticeRows.Children.Clear();
            if (!EditorPreferences.SimplePings && SessionController.Instance.Joined)
            {
                var pings = collaboration.PingNotices;
                if (pings.Count != 0)
                {
                    pingNoticeRows.Children.Add(ContextButton(showAllPings ? "Hide Recent Pings" : "Recent Pings (" + pings.Count + ")", null, () =>
                    {
                        showAllPings = !showAllPings;
                        UpdatePingNotices();
                        PlaceContextBar();
                        return Task.CompletedTask;
                    }));
                    if (showAllPings)
                        for (int i = pings.Count - 1; i >= 0; i--) AddPingRow(pings[i]);
                    else if (EditorPreferences.ShowPingPopup && collaboration.NewestPing is EditorMark newest && collaboration.CanGoToPing(newest)) AddPingRow(newest);
                }
            }
            pingNotices.Visibility = pingNoticeRows.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void AddPingRow(EditorMark mark)
        {
            var row = new DockPanel { LastChildFill = false };
            var dismiss = ContextButton("Dismiss", null, () => { collaboration.DismissPing(mark); return Task.CompletedTask; });
            DockPanel.SetDock(dismiss, Dock.Right);
            row.Children.Add(dismiss);
            string sender = collaboration.Participant(mark.Source);
            var go = ContextButton("Go to Ping · " + sender, collaboration.ParticipantColor(mark.Source), () => collaboration.GoToPing(mark));
            go.ToolTip = sender + " pinged " + mark.Path;
            go.IsEnabled = collaboration.CanGoToPing(mark);
            row.Children.Add(go);
            pingNoticeRows.Children.Add(row);
        }

        private void PlacePingNotices(double width)
        {
            if (pingNotices.Visibility != Visibility.Visible) return;
            pingNotices.MaxWidth = width;
            pingNotices.Measure(new Size(width, double.PositiveInfinity));
            Canvas.SetLeft(pingNotices, View.ViewportLeft + 4 + System.Math.Max(0, width - pingNotices.DesiredSize.Width));
            Canvas.SetTop(pingNotices, View.ViewportTop + System.Math.Max(0, View.ViewportHeight - contextBar.DesiredSize.Height - pingNotices.DesiredSize.Height - 8));
        }
    }
}
