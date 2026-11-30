using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class SessionPanel
    {
        private readonly Dictionary<Uri, JObject> savedStatuses = new Dictionary<Uri, JObject>();
        private DateTime nextDiscovery;
        private DateTime nextSessionProbe;
        private string probedSessionId;
        private bool? sessionPasswordRequired;
        private int nextSavedProbe;
        private Expander hostOptions;
        private bool rehostNeedsPassword;
        private Button cancelRehost;

        private static int ParsePort(string value, bool allowAutomatic = false)
        {
            if (!int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port < (allowAutomatic ? 0 : 1) || port > 65535)
                throw new InvalidOperationException(allowAutomatic ? "Enter a port from 0 to 65535. Use 0 for an automatic port." : "Enter a port from 1 to 65535.");
            return port;
        }

        private static int ParseMaxUsers(string value) =>
            int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int count) && count >= 2 ?
                count : throw new InvalidOperationException("Max Users must be at least 2.");

        private static void AddConnectionField(Panel target, string title, FrameworkElement field)
        {
            var label = Label(title);
            label.Width = 86;
            label.VerticalAlignment = VerticalAlignment.Center;
            var row = new DockPanel();
            row.Children.Add(label);
            row.Children.Add(field);
            AutomationProperties.SetLabeledBy(field, label);
            target.Children.Add(row);
        }

        private static Slider AddCapacityField(Panel target, TextBox input)
        {
            var slider = new Slider { Minimum = 2, Maximum = 32, TickFrequency = 1, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), ToolTip = "Use the number field to enter a limit above 32." };
            AutomationProperties.SetName(slider, "Max Users Slider");
            input.MinWidth = 60;
            input.MaxWidth = 90;
            input.HorizontalAlignment = HorizontalAlignment.Left;
            input.ToolTip = "Enter a whole number of at least 2.";
            bool syncing = false;
            void SyncSlider()
            {
                if (!int.TryParse(input.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int count) || count < 2) return;
                syncing = true;
                slider.Value = Math.Min(count, 32);
                syncing = false;
            }
            SyncSlider();
            input.TextChanged += (_, __) => SyncSlider();
            slider.ValueChanged += (_, __) =>
            {
                if (!syncing) input.Text = ((int)slider.Value).ToString(CultureInfo.InvariantCulture);
            };
            var row = new DockPanel();
            DockPanel.SetDock(input, Dock.Right);
            row.Children.Add(input);
            row.Children.Add(slider);
            AddConnectionField(target, "Max Users", row);
            AutomationProperties.SetLabeledBy(input, AutomationProperties.GetLabeledBy(row));
            return slider;
        }

        private static void AddRightActions(Panel target, params Button[] buttons)
        {
            var actions = new RightAlignedWrapPanel();
            for (int i = 0; i < buttons.Length; i++) actions.Children.Add(buttons[i]);
            actions.HorizontalAlignment = HorizontalAlignment.Right;
            target.Children.Add(actions);
        }

        private Task EndHostedSession()
        {
            var result = MessageBox.Show("End this hosted session for every connected developer?", "Code Together", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No);
            return result == MessageBoxResult.Yes ? Request("stop-host") : Task.CompletedTask;
        }

        private Task Rehost(JObject prior)
        {
            hostName.Text = (string)prior["name"];
            int port = (int?)prior["port"] ?? 8080;
            hostPort.Text = port.ToString(CultureInfo.InvariantCulture);
            hostLimit.Text = Math.Max(2, (int?)prior["maxUsers"] ?? 16).ToString(CultureInfo.InvariantCulture);
            hostPassword.Clear();
            ClearRehost();
            if ((bool?)prior["passwordRequired"] == true)
            {
                rehostNeedsPassword = true;
                hostSession.Content = "Rehost Session";
                cancelRehost.Visibility = Visibility.Visible;
                hostOptions.IsExpanded = true;
                hostPassword.BringIntoView();
                hostPassword.Focus();
                error.Text = "Enter the password for the session, then choose Host Session.";
                return Task.CompletedTask;
            }
            return StartHost();
        }

        private async Task StartHost()
        {
            if (rehostNeedsPassword && hostPassword.Password.Length == 0)
                throw new InvalidOperationException("Enter the password for this session before rehosting.");
            await Request("host", ("name", hostName.Text), ("port", ParsePort(hostPort.Text, allowAutomatic: true)),
                ("maxUsers", ParseMaxUsers(hostLimit.Text)), ("password", hostPassword.Password));
            ClearRehost();
        }

        private void ClearRehost()
        {
            rehostNeedsPassword = false;
            hostSession.Content = "Host Session";
            cancelRehost.Visibility = Visibility.Collapsed;
        }

        private JObject FindOwnedHost(JToken item, Uri endpoint)
        {
            if (!Guid.TryParseExact((string)item["sessionId"], "D", out Guid id)) return null;
            string sessionId = id.ToString("D");
            string text = SharedFiles.ReadText(System.IO.Path.Combine(SharedFiles.ProfileDirectory, "hosted", sessionId + ".json"));
            if (text != null)
            {
                try
                {
                    var record = JObject.Parse(text);
                    if (record["name"]?.Type == JTokenType.String && !string.IsNullOrWhiteSpace((string)record["name"]) &&
                        record["port"]?.Type == JTokenType.Integer && (long)record["port"] >= 0 && (long)record["port"] <= 65535)
                        return record;
                }
                catch (JsonException) { }
            }
            return (lastHostHistory as JArray)?.OfType<JObject>().FirstOrDefault(host => (string)host["sessionId"] == sessionId)
                ?? localSessions.OfType<JObject>().FirstOrDefault(host => (string)host["sessionId"] == sessionId && (int?)host["port"] == endpoint.Port);
        }

        private void RenderHosted()
        {
            locals.Children.Clear();
            if (!(lastHost is JObject host)) { locals.Children.Add(Label("No servers started in Visual Studio.")); return; }
            Uri.TryCreate((string)host["url"], UriKind.Absolute, out Uri endpoint);
            JToken info = endpoint == null ? null : SavedStatus(endpoint);
            string state = endpoint == null ? "Online" : ConnectionStatus(endpoint, host, info, running: true);
            Button join = Button("Join", () => SelectEndpoint(endpoint), primary: true);
            join.IsEnabled = endpoint != null && canSelectEndpoint;
            locals.Children.Add(ConnectionRow((string)host["name"], state, true, join, Button("Stop", EndHostedSession)));
        }

        private string JoinEndpoint()
        {
            string host = address.Text.Trim();
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown || host.IndexOf('%') >= 0)
                throw new InvalidOperationException("Enter a hostname or IP address. Use the Port field for the port.");
            return new UriBuilder("ws", host.Trim('[', ']'), ParsePort(joinPort.Text)).Uri.AbsoluteUri;
        }

        private void SetEndpoint(Uri endpoint)
        {
            address.Text = endpoint.Host;
            joinPort.Text = endpoint.Port.ToString(CultureInfo.InvariantCulture);
        }

        private Task SelectEndpoint(Uri endpoint)
        {
            if ((string)session.State["phase"] != "idle") return Task.CompletedTask;
            SetEndpoint(endpoint);
            password.Clear();
            password.BringIntoView();
            password.Focus();
            return Task.CompletedTask;
        }

        private Task StartCoordinator()
        {
            if (session.Ready) return Task.CompletedTask;
            runtime.Text = session.RuntimeFolder = SharedFiles.ResolveRuntime(runtime.Text);
            SharedFiles.SetPreference(SharedFiles.RuntimeFolderKey, runtime.Text);
            displayedRuntimeFolder = runtime.Text;
            session.Start();
            return Task.CompletedTask;
        }

        private Task LocateRuntime()
        {
            using (var browser = new System.Windows.Forms.FolderBrowserDialog { Description = "Locate Shared Perspective", SelectedPath = runtime.Text })
            {
                if (browser.ShowDialog() != System.Windows.Forms.DialogResult.OK) return Task.CompletedTask;
                runtime.Text = SharedFiles.ResolveRuntime(browser.SelectedPath);
            }
            if (!session.Ready) return StartCoordinator();
            SharedFiles.SetPreference(SharedFiles.RuntimeFolderKey, runtime.Text);
            displayedRuntimeFolder = session.RuntimeFolder = runtime.Text;
            return Task.CompletedTask;
        }

        private JToken SavedStatus(Uri endpoint)
        {
            if (session.IsPreview) return session.PreviewDiscovery.FirstOrDefault(server => Uri.TryCreate((string)server["url"], UriKind.Absolute, out Uri local) && local == endpoint);
            if (savedStatuses.TryGetValue(endpoint, out JObject info) && info != null) return info;
            return localSessions.FirstOrDefault(server => Uri.TryCreate((string)server["url"], UriKind.Absolute, out Uri local) && local == endpoint);
        }

        private string ConnectionStatus(Uri endpoint, JToken item, JToken info, bool running = false)
        {
            JToken active = session.State["server"];
            string id = (string)active?["sessionId"];
            bool fromActiveSession = session.Joined && id != null && (id == (string)info?["sessionId"] || id == (string)item?["sessionId"] ||
                Uri.TryCreate((string)active["url"], UriKind.Absolute, out Uri current) && current == endpoint);
            if (!running && !fromActiveSession && info == null)
                return savedStatuses.ContainsKey(endpoint) ? "Offline" : "Checking…";
            int? users = fromActiveSession && session.Participants.Count > 0 ? session.Participants.Count : ReadUserCount(info);
            string status = users.HasValue ? "Online · " + users.Value + " connected" : "Online";
            return (bool?)(info ?? item)?["passwordRequired"] == true ? status + " · Password required" : status;
        }

        private static int? ReadUserCount(JToken info)
        {
            JToken count = info?["userCount"];
            return count?.Type == JTokenType.Integer && int.TryParse(count.ToString(), out int users) && users >= 0 ? users : (int?)null;
        }

        private async Task RefreshSavedStatuses()
        {
            var endpoints = new HashSet<Uri>();
            var live = new List<Uri>();
            AddEndpoints(lastFavorites as JArray);
            AddEndpoints(lastVisited as JArray);
            if (Uri.TryCreate((string)lastHost?["url"], UriKind.Absolute, out Uri hosted) && endpoints.Add(hosted)) live.Add(hosted);
            void AddEndpoints(JArray entries)
            {
                for (int i = 0; entries != null && i < entries.Count; i++)
                    if (Uri.TryCreate((string)entries[i]["url"], UriKind.Absolute, out Uri endpoint) &&
                        (endpoint.Scheme == "ws" || endpoint.Scheme == "wss") && endpoints.Add(endpoint)) live.Add(endpoint);
            }
            if (savedStatuses.Count > 0)
            {
                Uri[] removed = savedStatuses.Keys.Where(endpoint => !endpoints.Contains(endpoint)).ToArray();
                for (int i = 0; i < removed.Length; i++) savedStatuses.Remove(removed[i]);
            }
            var probes = new Task<JObject>[Math.Min(4, live.Count)];
            for (int i = 0; i < probes.Length; i++) probes[i] = ProbeSavedSession(live[(nextSavedProbe + i) % live.Count]);
            JObject[] results = await Task.WhenAll(probes);
            for (int i = 0; i < results.Length; i++) savedStatuses[live[(nextSavedProbe + i) % live.Count]] = results[i];
            nextSavedProbe = live.Count == 0 ? 0 : (nextSavedProbe + probes.Length) % live.Count;
            RenderConnections(recent, lastVisited as JArray, false);
            RenderConnections(favorites, lastFavorites as JArray, true);
            RenderHosted();
        }

        private static async Task<JObject> ProbeSavedSession(Uri endpoint)
        {
            if (SessionController.Instance.IsPreview) return null;
            using (var socket = new ClientWebSocket())
            using (var timeout = new CancellationTokenSource(1800))
            using (var message = new MemoryStream())
            {
                try
                {
                    await socket.ConnectAsync(endpoint, timeout.Token).ConfigureAwait(false);
                    byte[] buffer = new byte[4096];
                    WebSocketReceiveResult packet;
                    do
                    {
                        packet = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), timeout.Token).ConfigureAwait(false);
                        if (packet.MessageType != WebSocketMessageType.Text || message.Length + packet.Count > 65536) return null;
                        message.Write(buffer, 0, packet.Count);
                    } while (!packet.EndOfMessage);
                    var greeting = JObject.Parse(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length));
                    var info = greeting["data"] as JObject;
                    return (string)greeting["type"] == "session.info" && (string)greeting["route"] == "sender" &&
                        Guid.TryParseExact((string)info?["sessionId"], "D", out _) && info["clientCount"]?.Type == JTokenType.Integer ? info : null;
                }
                catch (Exception error) when (error is WebSocketException || error is OperationCanceledException || error is IOException ||
                    error is NotSupportedException || error is JsonException) { return null; }
            }
        }

        private async Task RefreshSessionPassword()
        {
            var server = session.State["server"];
            string id = (string)server?["sessionId"];
            if (id == null || id == (string)session.Settings["activeHost"]?["sessionId"] ||
                !Uri.TryCreate((string)server["url"], UriKind.Absolute, out Uri endpoint) ||
                (endpoint.Scheme != "ws" && endpoint.Scheme != "wss")) return;
            nextSessionProbe = DateTime.UtcNow.AddSeconds(5);
            JToken info = await ProbeSavedSession(endpoint);
            if (id != (string)session.State["server"]?["sessionId"]) return;
            bool? required = (string)info?["sessionId"] == id && info["passwordRequired"]?.Type == JTokenType.Boolean ? (bool?)info["passwordRequired"] : null;
            if (probedSessionId == id && sessionPasswordRequired == required) return;
            probedSessionId = id;
            sessionPasswordRequired = required;
            Render();
        }

        private static FrameworkElement ConnectionRow(string name, string status, bool online, params Button[] buttons)
        {
            var row = new ConnectionActionRow();
            for (int i = 0; i < buttons.Length; i++)
            {
                buttons[i].MinHeight = 20;
                buttons[i].Margin = new Thickness(4, 0, 0, 0);
                buttons[i].Padding = new Thickness(6, 1, 6, 1);
            }
            var actions = new RightAlignedWrapPanel();
            for (int i = 0; i < buttons.Length; i++) actions.Children.Add(buttons[i]);
            var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0),
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = name + " · " + status };
            label.Inlines.Add(new Run(name) { FontWeight = FontWeights.SemiBold });
            string color = online ? "CtOnline" : "CtMuted";
            var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(9, 0, 5, 0) };
            dot.SetResourceReference(Shape.FillProperty, color);
            label.Inlines.Add(new InlineUIContainer(dot) { BaselineAlignment = BaselineAlignment.Center });
            var detail = new Run(status);
            detail.SetResourceReference(TextElement.ForegroundProperty, color);
            label.Inlines.Add(detail);
            row.Children.Add(label);
            row.Children.Add(actions);
            var chrome = Frame(row, "CtChip");
            chrome.Padding = new Thickness(7, 3, 6, 3);
            chrome.Margin = new Thickness(0, 2, 0, 2);
            chrome.SetResourceReference(Border.BorderBrushProperty, "CtControlEdge");
            return chrome;
        }
    }
}
