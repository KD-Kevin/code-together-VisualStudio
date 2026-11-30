using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class SessionPanel : UserControl
    {
        private static readonly string[] Tabs = { "User", "Connection", "Session", "Chat", "AI", "Misc" };
        private const string ChatPref = "code-together.chat.at-bottom";
        private const string AiFooterPref = "code-together.ai.at-bottom";
        private const string PresencePref = "code-together.presence.minimized";
        private readonly SessionController session = SessionController.Instance;
        private readonly TabControl tabs = new TabControl();
        private TabItem sessionTab;
        private readonly TextBlock status = Label("");
        private readonly TextBlock error = Label("");
        private readonly TextBlock localSessionStatus = MutedNote(""), participantStatus = MutedNote(""), favoriteColor = Label("");
        private readonly TextBlock sessionPasswordStatus = MutedNote(""), sessionColorTitle = Label("");
        private Button joinLocal, leaveLocal, joinInSession, leaveInSession, endHostedSession;
        private Button favoriteSession;
        private readonly TextBox sessionName = Field("Session Name"), sessionCapacity = Field("Max Users", 10);
        private FrameworkElement sessionSettingsCard;
        private Slider sessionCapacitySlider;
        private readonly PasswordBox newSessionPassword = new PasswordBox { MaxLength = 256 };
        private readonly CheckBox removeSessionPassword = new CheckBox { Content = "Remove Password" };
        private readonly StackPanel hostSettings = new StackPanel();
        private string displayedSessionId, displayedSessionName, displayedSessionLimit;
        private Popup sessionColors;
        private readonly StackPanel profileSessionColors = new StackPanel();
        private readonly TextBlock profileSessionColorName = Label("");
        private readonly Button[] profileSessionSwatches;
        private readonly StackPanel roster = new StackPanel(), locals = new StackPanel(), recent = new StackPanel(), favorites = new StackPanel();
        private StackPanel permissions, allowList, denyList, activeBans;
        private FrameworkElement permissionsCard, allowListCard, denyListCard, activeBansCard;
        private long nextBanExpiration = long.MaxValue;
        private readonly StackPanel footer = new StackPanel();
        private readonly TextBox name = Field("Display Name", 64), address = Field("Address"), runtime = Field("Shared Perspective Folder");
        private readonly TextBox joinPort = Field("Port", 5);
        private readonly TextBox hostName = Field("Session Name", 80), hostPort = Field("Port", 5), hostLimit = Field("Max Users", 10);
        private JToken lastHost, lastHostHistory;
        private Button joinManual, hostSession, startCoordinator;
        private UIElement manualCard, hostCard;
        private readonly PasswordBox password = new PasswordBox(), hostPassword = new PasswordBox();
        private readonly CheckBox showChat = new CheckBox { Content = "Show Chat at Bottom of Tabs" };
        private readonly CheckBox showAi = new CheckBox { Content = "Show AI Request at Bottom of Tabs" };
        private ChatRequestPanel footerPanels, aiPanels;
        private FrameworkElement aiRequestCard, chatPageComposer;
        private TextBlock footerTitle;
        private readonly ListBox chatLog = new ListBox { Height = 228 };
        private readonly ListBox footerLog = new ListBox { MinHeight = 52, MaxHeight = 125 };
        private readonly string[] paletteNames;
        private readonly string[] paletteColors;
        private readonly Button[] swatches;
        private readonly Button[] sessionSwatches;
        private readonly DispatcherTimer poll;
        private int lastRosterUser;
        private string lastRosterApp, lastRosterPhase;
        private JArray localSessions = new JArray();
        private JToken lastRoster, lastModeration, lastVisited, lastFavorites;
        private bool refreshing, settingControls, canSelectEndpoint;
        private int renderedChat;
        private string lastChat;
        private string nameAtFocus;
        private string renderedEndpoint;
        private string displayedRuntimeFolder;

        internal SessionPanel()
        {
            session.Attach(Dispatcher);
            documents.StartHeartbeat(Dispatcher);
            Resources.MergedDictionaries.Add(PanelStyles.Value);
            JArray palette = EditorPalette.Presets;
            paletteNames = palette.Select(entry => (string)entry["name"]).ToArray();
            paletteColors = palette.Select(entry => (string)entry["hex"]).ToArray();
            swatches = new Button[palette.Count];
            sessionSwatches = new Button[palette.Count];
            profileSessionSwatches = new Button[palette.Count];

            var layout = new DockPanel { Margin = new Thickness(12, 10, 12, 8) };
            var header = new StackPanel();
            var title = Label("Code Together");
            title.FontSize = 20;
            title.FontWeight = FontWeights.Bold;
            title.Margin = new Thickness(0, 2, 0, 8);
            title.SetResourceReference(ForegroundProperty, "CtTitle");
            header.Children.Add(title);
            header.Children.Add(BuildPresence());
            error.TextWrapping = TextWrapping.Wrap;
            header.Children.Add(error);
            DockPanel.SetDock(header, Dock.Top);
            layout.Children.Add(header);

            StackPanel footerBody = Card(footer, "Chat", out Expander footerExpander);
            footerTitle = (TextBlock)footerExpander.Header;
            footerPanels = new ChatRequestPanel(this, footerBody, ChatPanel(footerLog), CreateAiComposer());
            DockPanel.SetDock(footer, Dock.Bottom);
            layout.Children.Add(footer);
            tabs.BorderThickness = new Thickness(0);
            tabs.Padding = new Thickness(0, 3, 0, 0);
            tabs.Background = Brushes.Transparent;
            tabs.SetResourceReference(Control.TemplateProperty, "CtFullWidthTabs");
            tabs.Tag = Tabs.Length - 1;
            tabs.SelectionChanged += (_, args) => { if (args.Source == tabs) RenderFooter(); };
            Action<StackPanel>[] build = { BuildUser, BuildConnection, BuildSession, BuildChat, BuildAi, BuildMisc };
            for (int i = 0; i < Tabs.Length; i++)
            {
                var page = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
                build[i](page);
                var item = new TabItem { Header = Tabs[i], Padding = new Thickness(2, 4, 2, 4), Margin = new Thickness(0, 0, 3, 0),
                    ToolTip = Tabs[i] };
                if (Tabs[i] == "Session")
                {
                    sessionTab = item;
                    item.Visibility = Visibility.Collapsed;
                }
                item.Style = TabStyle();
                item.Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
                tabs.Items.Add(item);
            }
            layout.Children.Add(tabs);
            Content = layout;
            SetResourceReference(BackgroundProperty, "CtSurface");
            SetResourceReference(ForegroundProperty, "CtText");
            poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            poll.Tick += async (_, __) => await Tick();
            Loaded += (_, __) =>
            {
                documents.CreateEditorChat = CreateEditorChat;
                documents.EditorAiAvailable = IsEditorAiAvailable;
                session.Changed -= Render;
                session.Changed += Render;
                session.Message -= ReceiveAi;
                session.Message += ReceiveAi;
                VSColorTheme.ThemeChanged -= ThemeChanged;
                VSColorTheme.ThemeChanged += ThemeChanged;
                ApplyTheme();
                RefreshRoot();
                runtime.Text = displayedRuntimeFolder = session.RuntimeFolder = SharedFiles.RuntimeFolder(documents.Root);
                Render();
                poll.Start();
                UpdatePresence();
                if (!session.Ready && !string.IsNullOrEmpty(runtime.Text))
                    _ = Run(() => { session.Start(); return Task.CompletedTask; });
            };
            Unloaded += (_, __) =>
            {
                if (documents.CreateEditorChat == CreateEditorChat)
                {
                    documents.CreateEditorChat = null;
                    documents.EditorAiAvailable = null;
                }
                session.Message -= ReceiveAi;
                poll.Stop();
                StopPresence();
                session.Changed -= Render;
                VSColorTheme.ThemeChanged -= ThemeChanged;
            };
        }

        private void BuildUser(StackPanel page)
        {
            StackPanel profile = Card(page, "Profile");
            name.GotKeyboardFocus += (_, __) => nameAtFocus = name.Text;
            name.LostKeyboardFocus += async (_, __) => await SaveName();
            name.KeyDown += async (_, args) => { if (args.Key == Key.Enter) { args.Handled = true; await SaveName(); } };
            AddField(profile, "Display Name", name);
            favoriteColor.FontWeight = FontWeights.SemiBold;
            profile.Children.Add(favoriteColor);
            AddColors(profile, swatches, index => Request("profile", ("favorite", paletteNames[index])));
            profileSessionColors.Children.Add(profileSessionColorName);
            profileSessionColorName.FontWeight = FontWeights.SemiBold;
            AddColors(profileSessionColors, profileSessionSwatches, ChangeSessionColor);
            profile.Children.Add(profileSessionColors);
            profile.Children.Add(Label("Your favorite color is used when it’s available in the session."));
        }

        private void BuildConnection(StackPanel page)
        {
            var local = Card(page, "Local Session");
            local.Children.Add(localSessionStatus);
            joinLocal = Button("Join in Visual Studio", () => Join(null), primary: true);
            leaveLocal = Button("Leave Session", () => Request("leave"));
            local.Children.Add(Actions(joinLocal, leaveLocal));
            var manual = Card(page, "Join by Address");
            manualCard = page.Children[page.Children.Count - 1];
            joinPort.Text = "8080";
            address.ToolTip = "Server hostname or IP address";
            AddConnectionField(manual, "Address", address);
            AddConnectionField(manual, "Port", joinPort);
            AddConnectionField(manual, "Password", password);
            joinManual = Button("Join Session", () => Join(JoinEndpoint()), primary: true);
            AddRightActions(manual, joinManual);
            var host = Card(page, "Host a Session");
            hostCard = page.Children[page.Children.Count - 1];
            hostName.Text = "Code Together Session";
            hostPort.Text = "8080";
            hostLimit.Text = "16";
            AddConnectionField(host, "Session Name", hostName);
            var options = Card(host, "Settings", out hostOptions, expanded: false);
            AddConnectionField(options, "Port", hostPort);
            AddConnectionField(options, "Password", hostPassword);
            AddCapacityField(options, hostLimit);
            hostSession = Button("Host Session", StartHost, primary: true);
            cancelRehost = Button("Cancel Rehost", () => { ClearRehost(); return Task.CompletedTask; });
            cancelRehost.Visibility = Visibility.Collapsed;
            AddRightActions(host, cancelRehost, hostSession);
            var discovered = Card(page, "Local Servers");
            discovered.Children.Add(locals);
            Card(page, "Favorites").Children.Add(favorites);
            Card(page, "Recent Connections").Children.Add(recent);
            var setup = Card(page, "Shared Perspective");
            runtime.Text = displayedRuntimeFolder = session.RuntimeFolder;
            AddField(setup, "Server Folder", runtime);
            startCoordinator = Button("Start Coordinator", StartCoordinator);
            setup.Children.Add(Actions(Button("Locate Shared Perspective", LocateRuntime), Button("Download", () =>
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://github.com/KD-Kevin/Shared-Perspective") { UseShellExecute = true });
                return Task.CompletedTask;
            }), startCoordinator));
        }

        private void BuildSession(StackPanel page)
        {
            var participants = Card(page, "Participants");
            participants.Children.Add(roster);
            var picker = new StackPanel();
            sessionColorTitle.FontWeight = FontWeights.SemiBold;
            picker.Children.Add(sessionColorTitle);
            AddColors(picker, sessionSwatches, async index =>
            {
                await ChangeSessionColor(index);
                sessionColors.IsOpen = false;
            });
            var popupFrame = Frame(picker, "CtCard");
            popupFrame.Margin = new Thickness(0);
            sessionColors = new Popup { Child = popupFrame, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
            popupFrame.PreviewKeyDown += (_, args) =>
            {
                if (args.Key != Key.Escape) return;
                args.Handled = true;
                sessionColors.IsOpen = false;
                sessionColors.PlacementTarget?.Focus();
            };
            participants.Children.Add(sessionColors);
            joinInSession = Button("Join in Visual Studio", () => Join(null), primary: true);
            leaveInSession = Button("Leave Session", () => Request("leave"));
            endHostedSession = Button("End Hosted Session", EndHostedSession);
            participantStatus.TextAlignment = TextAlignment.Right;
            participants.Children.Add(participantStatus);
            AddRightActions(participants, joinInSession, leaveInSession, endHostedSession);
            var settings = Card(page, "Session Settings");
            sessionSettingsCard = (FrameworkElement)page.Children[page.Children.Count - 1];
            sessionName.IsReadOnly = sessionCapacity.IsReadOnly = true;
            AddConnectionField(settings, "Session Name", sessionName);
            sessionCapacitySlider = AddCapacityField(settings, sessionCapacity);
            settings.Children.Add(sessionPasswordStatus);
            AddConnectionField(hostSettings, "New Password", newSessionPassword);
            hostSettings.Children.Add(removeSessionPassword);
            removeSessionPassword.Click += (_, __) => newSessionPassword.IsEnabled = removeSessionPassword.IsChecked != true;
            AddRightActions(hostSettings, Button("Save Session Settings", async () =>
            {
                string nextPassword = removeSessionPassword.IsChecked == true ? "" : newSessionPassword.Password.Length > 0 ? newSessionPassword.Password : null;
                await Request("host-update", ("name", sessionName.Text), ("maxUsers", ParseMaxUsers(sessionCapacity.Text)), ("password", nextPassword));
                newSessionPassword.Clear();
                removeSessionPassword.IsChecked = false;
                newSessionPassword.IsEnabled = true;
            }, primary: true));
            settings.Children.Add(hostSettings);
            favoriteSession = Button("Add Current Session to Favorites", () => SaveFavorite(session.State["server"], true));
            settings.Children.Add(favoriteSession);
            BuildDocuments(page);
            permissions = ModerationCard(page, "Permissions", out permissionsCard, expanded: true);
            allowList = ModerationCard(page, "Allow List", out allowListCard);
            denyList = ModerationCard(page, "Deny List", out denyListCard);
            activeBans = ModerationCard(page, "Active Bans", out activeBansCard);
        }

        private Task ChangeSessionColor(int index) =>
            session.Send("user.profile.update", "server", new JObject { ["color"] = paletteColors[index] });

        private void BuildChat(StackPanel page)
        {
            var display = Card(page, "Chat");
            chatPageComposer = ChatPanel(chatLog);
            display.Children.Add(chatPageComposer);
            BuildPingHistory(display);
            var divider = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 5) };
            divider.SetResourceReference(Border.BackgroundProperty, "CtEdge");
            display.Children.Add(divider);
            var showInEditor = new CheckBox { Content = "Show Chat in Editor", IsChecked = EditorPreferences.ShowEditorChat };
            AddSwitch(display, showInEditor);
            showInEditor.Click += async (_, __) => await Run(() =>
            {
                EditorPreferences.Set("editorChat", showInEditor.IsChecked == true);
                return Task.CompletedTask;
            });
            AddSwitch(display, showChat);
            showChat.Click += async (_, __) => await SetToggle(ChatPref, showChat);
            AddComposerSlider(display, "Chat Input Lines", false);
            AddComposerSlider(display, "AI Request Lines", true);
        }

        private async Task SetToggle(string key, CheckBox toggle)
        {
            if (settingControls) return;
            await Run(() =>
            {
                SharedFiles.SetPreference(key, toggle.IsChecked == true ? "true" : "false");
                RenderFooter();
                return Task.CompletedTask;
            });
        }

        private async Task SaveName()
        {
            if (nameAtFocus == null || name.Text == nameAtFocus) return;
            string value = name.Text;
            nameAtFocus = value;
            await Run(() => Request("profile", ("name", value)));
        }

        private Task Join(string url)
        {
            if (url != null && url.Length == 0) throw new InvalidOperationException("Enter a session address.");
            return Request("join", ("options", new JObject { ["url"] = url, ["password"] = url == null ? null : password.Password }));
        }

        private Task SaveFavorite(JToken server, bool enabled)
        {
            if (server == null) throw new InvalidOperationException("Join a session first.");
            return Request("favorite", ("server", server), ("enabled", enabled));
        }

        private async Task Discover()
        {
            nextDiscovery = DateTime.UtcNow.AddSeconds(5);
            var discovered = (JArray)await session.Request(new JObject { ["op"] = "discovery" });
            if (locals.Children.Count == 0 || !JToken.DeepEquals(localSessions, discovered))
            {
                localSessions = discovered;
                RenderHosted();
            }
            await RefreshSavedStatuses();
        }

        private async Task Tick()
        {
            if (session.IsPreview) return;
            _ = RefreshAiReadiness();
            if (!runtime.IsKeyboardFocusWithin)
            {
                string sharedFolder = (string)SharedFiles.Preference(SharedFiles.RuntimeFolderKey);
                if (!string.IsNullOrEmpty(sharedFolder) && sharedFolder != displayedRuntimeFolder &&
                    (runtime.Text == displayedRuntimeFolder || runtime.Text == sharedFolder))
                    runtime.Text = displayedRuntimeFolder = session.RuntimeFolder = SharedFiles.RuntimeFolder(documents.Root);
            }
            if (refreshing || !session.Ready) return;
            refreshing = true;
            try
            {
                await session.Refresh();
                if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= nextBanExpiration) RenderModeration();
                if (DateTime.UtcNow >= nextDiscovery && tabs.SelectedIndex == 1) await Discover();
                if (DateTime.UtcNow >= nextSessionProbe && tabs.SelectedIndex == 2) await RefreshSessionPassword();
                RefreshRoot();
            }
            catch (Exception failure) { error.Text = failure.Message; }
            finally { refreshing = false; }
        }

        private async Task Request(string op, params (string key, object value)[] fields)
        {
            var request = new JObject { ["op"] = op };
            for (int i = 0; i < fields.Length; i++) request[fields[i].key] = fields[i].value == null ? JValue.CreateNull() : JToken.FromObject(fields[i].value);
            if (op == "join" || op == "host")
            {
                if (session.Joined) throw new InvalidOperationException("Leave the current session before joining another.");
                SetGrant(request, op == "host" ? request : (JObject)request["options"], op == "host");
            }
            await session.Request(request);
            if (op == "profile" || op == "preference" || op == "favorite" || op == "forget" || op == "stop-host" || op == "host-update") await session.Refresh();
            if (op == "join" || op == "host") nextDiscovery = DateTime.MinValue;
        }

        private async Task Run(Func<Task> action)
        {
            try { error.Text = ""; await action(); }
            catch (ScriptAccessException failure) { ShowScriptAccess(failure); }
            catch (Exception failure) { error.Text = failure.Message; }
        }

        private bool wasScreenshotPreview;

        private void Render()
        {
            if (wasScreenshotPreview && !session.IsPreview)
            {
                sharedAi = null;
                SetLocalAi(null);
                nextAiCheck = nextDiscovery = DateTime.MinValue;
                error.Text = "";
                RenderAi();
            }
            wasScreenshotPreview = session.IsPreview;
            string app = (string)session.State["app"];
            string phase = (string)session.State["phase"];
            string server = (string)session.State["server"]?["name"];
            string sessionId = (string)session.State["server"]?["sessionId"];
            JToken activeHost = session.Settings["activeHost"];
            bool owned = sessionId != null && sessionId == (string)activeHost?["sessionId"];
            bool active = phase == "active";
            if (!active && tabs.SelectedItem == sessionTab) tabs.SelectedIndex = 1;
            sessionTab.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            int tabCount = active ? Tabs.Length : Tabs.Length - 1;
            if (!Equals(tabs.Tag, tabCount)) tabs.Tag = tabCount;
            if (owned) server = (string)activeHost["name"];
            bool canJoin = active && app == "idle";
            status.Text = app == "joined" ? server ?? "Connected" : app == "reconnecting" ? "Reconnecting…" :
                app == "joining" || phase == "joining" ? "Joining session…" : phase == "leaving" ? "Leaving session…" :
                canJoin ? "Session available \u00b7 Join in Visual Studio" : "No session connected";
            status.ToolTip = status.Text;
            localSessionStatus.Text = session.Joined ? status.Text + " \u00b7 Connected in Visual Studio" :
                canJoin && server != null ? server + " \u00b7 Available locally" : status.Text;
            participantStatus.Text = owned ? server + " \u00b7 Hosted on this computer" : active ? localSessionStatus.Text : "";
            participantStatus.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            joinLocal.Visibility = joinInSession.Visibility = canJoin ? Visibility.Visible : Visibility.Collapsed;
            leaveLocal.Visibility = active || phase == "joining" ? Visibility.Visible : Visibility.Collapsed;
            leaveInSession.Visibility = active && !owned ? Visibility.Visible : Visibility.Collapsed;
            endHostedSession.Visibility = active && owned ? Visibility.Visible : Visibility.Collapsed;
            sessionSettingsCard.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            manualCard.Visibility = hostCard.Visibility = phase == null || phase == "idle" ? Visibility.Visible : Visibility.Collapsed;
            string maxUsers = (owned ? activeHost["maxUsers"]?.ToString() : session.SessionCapacity?.ToString()) ?? "Unavailable";
            if (displayedSessionId != sessionId || displayedSessionName != server)
                sessionName.Text = server ?? "";
            if (displayedSessionId != sessionId || displayedSessionLimit != maxUsers)
                sessionCapacity.Text = maxUsers;
            if (displayedSessionId != sessionId)
            {
                newSessionPassword.Clear();
                removeSessionPassword.IsChecked = false;
                newSessionPassword.IsEnabled = true;
            }
            displayedSessionId = sessionId;
            displayedSessionName = server;
            displayedSessionLimit = maxUsers;
            sessionName.IsReadOnly = sessionCapacity.IsReadOnly = !owned;
            sessionCapacitySlider.Visibility = owned ? Visibility.Visible : Visibility.Collapsed;
            sessionPasswordStatus.Text = (owned ? (bool?)activeHost["passwordRequired"] : sessionId == probedSessionId ? sessionPasswordRequired : null) switch
            {
                true => "Password required",
                false => "Open to join",
                _ => "Password status unavailable"
            };
            hostSettings.Visibility = owned ? Visibility.Visible : Visibility.Collapsed;
            favoriteSession.IsEnabled = session.Joined;
            if (session.IsPreview)
            {
                error.Text = session.Problem ?? "";
                sharedAi = null;
                SetLocalAi(session.PreviewWorkspace);
                RenderAi();
            }
            else if (!string.IsNullOrEmpty(session.Problem)) error.Text = session.Problem;
            if (!name.IsKeyboardFocusWithin) name.Text = (string)session.Settings["name"] ?? SharedFiles.ReadText(Path.Combine(SharedFiles.IdentityDirectory, "DisplayName.txt")) ?? "";
            string endpoint = (string)session.Settings["endpoint"];
            if (!address.IsKeyboardFocusWithin && !joinPort.IsKeyboardFocusWithin && endpoint != renderedEndpoint)
            {
                renderedEndpoint = endpoint;
                if (Uri.TryCreate(endpoint, UriKind.Absolute, out Uri saved)) SetEndpoint(saved);
            }
            bool canSelect = session.Ready && phase == "idle";
            joinManual.IsEnabled = canSelect;
            hostSession.IsEnabled = canSelect && !(session.Settings["activeHost"] is JObject);
            if (!JToken.DeepEquals(lastHost, session.Settings["activeHost"]) || !JToken.DeepEquals(lastHostHistory, session.Settings["hostHistory"]))
            {
                lastHost = session.Settings["activeHost"];
                lastHostHistory = session.Settings["hostHistory"];
                RenderHosted();
                RenderConnections(recent, lastVisited as JArray, false);
                RenderConnections(favorites, lastFavorites as JArray, true);
            }
            if (canSelectEndpoint != canSelect)
            {
                canSelectEndpoint = canSelect;
                RenderHosted();
                RenderConnections(recent, lastVisited as JArray, false);
                RenderConnections(favorites, lastFavorites as JArray, true);
            }
            startCoordinator.Visibility = session.Ready ? Visibility.Collapsed : Visibility.Visible;
            if (session.Joined && password.Password.Length > 0) password.Clear();
            settingControls = true;
            showChat.IsChecked = IsEnabledSetting("chat");
            showAi.IsChecked = IsEnabledSetting("ai");
            settingControls = false;
            var me = session.Participants.FirstOrDefault(user => (int?)user["userId"] == session.UserId);
            string profileColor = EditorPalette.FavoriteName((string)session.Settings["favorite"]);
            favoriteColor.Text = "Favorite Color: " + profileColor;
            string sessionColor = (string)me?["color"];
            profileSessionColors.Visibility = session.Joined ? Visibility.Visible : Visibility.Collapsed;
            int colorIndex = Array.FindIndex(paletteColors, color => string.Equals(color, sessionColor, StringComparison.OrdinalIgnoreCase));
            sessionColorTitle.Text = profileSessionColorName.Text = "Session Color" + (colorIndex >= 0 ? ": " + paletteNames[colorIndex] : "");
            for (int i = 0; i < swatches.Length; i++)
            {
                SetSwatchSelection(swatches[i], paletteNames[i] == profileColor);
                SetSwatchSelection(sessionSwatches[i], i == colorIndex);
                SetSwatchSelection(profileSessionSwatches[i], i == colorIndex);
                profileSessionSwatches[i].IsEnabled = sessionSwatches[i].IsEnabled = session.Joined &&
                    !session.Participants.Any(user => (int?)user["userId"] != session.UserId && string.Equals((string)user["color"], paletteColors[i], StringComparison.OrdinalIgnoreCase));
            }
            if (!session.Joined) sessionColors.IsOpen = false;
            if (!ReferenceEquals(lastRoster, session.Participants) || lastRosterUser != session.UserId || lastRosterApp != app || lastRosterPhase != phase)
            {
                lastRoster = session.Participants;
                lastRosterUser = session.UserId;
                lastRosterApp = app;
                lastRosterPhase = phase;
                RenderRoster();
                if (tabs.SelectedIndex == 1)
                {
                    RenderHosted();
                    RenderConnections(recent, lastVisited as JArray, false);
                    RenderConnections(favorites, lastFavorites as JArray, true);
                }
            }
            RenderPresence();
            bool moderationChanged = !JToken.DeepEquals(lastModeration, session.Moderation);
            if (moderationChanged || (permissionsCard.Visibility == Visibility.Visible) != session.Joined)
            {
                lastModeration = session.Moderation;
                RenderModeration();
                RenderFilePermissions();
            }
            if (!JToken.DeepEquals(lastVisited, session.Settings["visited"]))
            {
                lastVisited = session.Settings["visited"] ?? new JArray();
                RenderConnections(recent, lastVisited as JArray, false);
            }
            if (!JToken.DeepEquals(lastFavorites, session.Settings["favorites"]))
            {
                lastFavorites = session.Settings["favorites"] ?? new JArray();
                RenderConnections(favorites, lastFavorites as JArray, true);
            }
            string newest = session.Chat.Count == 0 ? null : session.Chat[session.Chat.Count - 1].Text;
            if (renderedChat != session.Chat.Count || newest != lastChat)
            {
                renderedChat = session.Chat.Count;
                lastChat = newest;
                var lines = session.Chat.Select(line => line.Name + "  " + line.Text).ToArray();
                chatLog.ItemsSource = footerLog.ItemsSource = aiChatLog.ItemsSource = lines;
                if (lines.Length > 0) { chatLog.ScrollIntoView(lines[lines.Length - 1]); footerLog.ScrollIntoView(lines[lines.Length - 1]); }
            }
            RenderFooter();
        }

        private bool IsEnabledSetting(string key)
        {
            string preference = key == "chat" ? ChatPref : key == "ai" ? AiFooterPref : PresencePref;
            JToken value = SharedFiles.Preference(preference) ?? session.Settings[key];
            return string.Equals(value?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
        }
        private void RenderFooter()
        {
            int index = tabs.SelectedIndex;
            var layout = new ChatRequestLayout((string)session.State["phase"] == "active", IsEnabledSetting("chat"), IsEnabledSetting("ai"),
                AiRequestAvailable, index == 3, index == 4);
            if (chatPageComposer != null) chatPageComposer.Visibility = layout.ChatPage ? Visibility.Visible : Visibility.Collapsed;
            if (aiRequestCard != null)
            {
                aiRequestCard.Visibility = layout.AiPageRequest ? Visibility.Visible : Visibility.Collapsed;
                aiPanels.Show(layout.AiPageChat, layout.AiPageRequest);
            }
            footerTitle.Text = layout.FooterChat ? layout.FooterRequest ? "Chat & AI Request" : "Chat" : "AI Request";
            footerPanels.Show(layout.FooterChat, layout.FooterRequest);
            footer.Visibility = layout.FooterChat || layout.FooterRequest ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RenderConnections(StackPanel target, JArray entries, bool? saved)
        {
            target.Children.Clear();
            if (entries == null || entries.Count == 0)
            {
                target.Children.Add(Label(saved == true ? "No favorites saved." : saved == false ? "Servers appear here after you join them." : "No local servers."));
                return;
            }
            for (int i = 0; i < entries.Count; i++)
            {
                JToken item = entries[i];
                string url = (string)item["url"];
                if (!Uri.TryCreate(url, UriKind.Absolute, out Uri endpoint)) continue;
                string text = (string)item["name"] ?? "Session";
                var join = Button("Join", () => SelectEndpoint(endpoint), primary: true);
                join.IsEnabled = canSelectEndpoint;
                join.ToolTip = "Open the join form with this server’s address.";
                JToken info = saved.HasValue ? SavedStatus(endpoint) : item;
                string details = ConnectionStatus(endpoint, item, info);
                bool alreadyFavorite = (lastFavorites as JArray)?.Any(server => (string)server["url"] == url) == true;
                JObject previousHost = FindOwnedHost(item, endpoint);
                if (previousHost != null)
                {
                    join = Button("Rehost", () => Rehost(previousHost), primary: true);
                    join.IsEnabled = hostSession.IsEnabled && !localSessions.Any(server => (int?)server["port"] == (int?)previousHost["port"]);
                }
                var remove = saved == true ? Button("Unfavorite", () => SaveFavorite(item, false)) : Button("Forget", () => Request("forget", ("url", url)));
                bool online = details.StartsWith("Online", StringComparison.Ordinal);
                if (alreadyFavorite || saved == true) target.Children.Add(ConnectionRow(text, details, online, join, remove));
                else target.Children.Add(ConnectionRow(text, details, online, join, Button("Favorite", () => SaveFavorite(item, true)), remove));
            }
        }

        private void RenderRoster()
        {
            roster.Children.Clear();
            sessionColors.IsOpen = false;
            if (!session.Joined)
            {
                roster.Children.Add(MutedNote((string)session.State["phase"] == "active" ? "Join in Visual Studio to view participants." : status.Text));
                return;
            }
            if (session.Participants.Count == 0) roster.Children.Add(MutedNote("No participants."));
            for (int i = 0; i < session.Participants.Count; i++)
            {
                JToken user = session.Participants[i];
                string displayName = (string)user["username"];
                string activity = ParticipantActivity(ParticipantPose(user));
                string apps = ParticipantApps(user);
                AddParticipantRow(user, displayName, activity, apps);
            }
        }

        private static StackPanel ModerationCard(StackPanel page, string title, out FrameworkElement frame, bool expanded = false)
        {
            StackPanel body = Card(page, title, expanded);
            frame = (FrameworkElement)page.Children[page.Children.Count - 1];
            frame.Visibility = Visibility.Collapsed;
            return body;
        }

        private void RenderModeration()
        {
            nextBanExpiration = long.MaxValue;
            permissionsCard.Visibility = session.Joined ? Visibility.Visible : Visibility.Collapsed;
            permissions.Children.Clear();
            string role = session.Joined ? (string)session.Moderation["role"] : null;
            bool canManage = role == "owner" || role == "admin";
            allowListCard.Visibility = denyListCard.Visibility = activeBansCard.Visibility = canManage ? Visibility.Visible : Visibility.Collapsed;
            if (!canManage)
            {
                if (session.Joined) permissions.Children.Add(MutedNote(role == "member" ? "Your session role is Member." : "Moderation requires an updated Shared Perspective host."));
                return;
            }
            var members = session.Moderation["members"] as JArray;
            string protectedId = null;
            for (int i = 0; members != null && i < members.Count; i++)
            {
                JToken member = members[i];
                string current = (string)member["role"];
                bool self = (bool?)member["isLocal"] == true;
                if (self) protectedId = (string)member["memberId"];
                var actions = new System.Collections.Generic.List<Button>();
                if (current != "owner" && (string)session.Moderation["mode"] == "standalone" &&
                    (role == "owner" || (bool?)session.Moderation["hasOwner"] == false))
                    actions.Add(Button("Make Owner", () =>
                        MessageBox.Show($"Set {(string)member["name"]} as the session owner?", "Make Owner", MessageBoxButton.OKCancel) == MessageBoxResult.OK
                            ? Moderate("owner", member) : Task.CompletedTask));
                if (role == "owner" && current != "owner" && !self)
                {
                    actions.Add(Button(current == "admin" ? "Demote" : "Make Admin", () => Moderate(current == "admin" ? "demote" : "promote", member)));
                }
                if (!self && current != "owner" && (role == "owner" || role == "admin"))
                {
                    if (!(session.Moderation["allowList"] is JArray allowed) || !allowed.Any(entry => (string)entry["memberId"] == (string)member["memberId"]))
                        actions.Add(Button("Allow", () => Moderate("allow", member)));
                    var ban = Button("Ban…", () => Task.CompletedTask);
                    ban.Click += (_, __) =>
                    {
                        var menu = new ContextMenu { PlacementTarget = ban, Placement = PlacementMode.Bottom };
                        string[] labels = { "1 hour", "1 day", "1 week", "1 month (30 days)", "Permanent" };
                        string[] durations = { "hour", "day", "week", "month", "permanent" };
                        for (int j = 0; j < labels.Length; j++)
                        {
                            string duration = durations[j];
                            var entry = new MenuItem { Header = labels[j] };
                            entry.Click += async (ignored, args) => await Run(() => Moderate("ban", member, duration: duration));
                            menu.Items.Add(entry);
                        }
                        menu.IsOpen = true;
                    };
                    if (role == "owner" || current != "admin") actions.Add(ban);
                }
                permissions.Children.Add(ModerationRow((string)member["name"], Role(current) + (self ? " (You)" : ""), actions.ToArray()));
            }
            FillAccess(allowList, "allowList", protectedId);
            FillAccess(denyList, "denyList");
            FillAccess(activeBans, "bans");
        }

        private void FillAccess(StackPanel content, string list, string protectedId = null)
        {
            content.Children.Clear();
            var items = session.Moderation[list] as JArray;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            for (int i = 0; items != null && i < items.Count; i++)
            {
                JToken item = items[i];
                string until = "";
                if (list == "bans")
                {
                    long expires = (long?)item["expiresAt"] ?? 0;
                    if (expires <= now || expires > 253402300799999L) continue;
                    nextBanExpiration = Math.Min(nextBanExpiration, expires);
                    until = "Until " + DateTimeOffset.FromUnixTimeMilliseconds(expires).ToLocalTime().ToString("g");
                }
                string displayName = (string)item["name"];
                content.Children.Add(protectedId != null && (string)item["memberId"] == protectedId
                    ? ModerationRow(displayName, until)
                    : ModerationRow(displayName, until, Button("Remove", () => Moderate("remove", item, list))));
            }
            if (content.Children.Count == 0) content.Children.Add(MutedNote("No entries."));
        }

        private static FrameworkElement ModerationRow(string name, string detail, params Button[] buttons)
        {
            var tile = Frame(Row(name, detail, buttons), "CtChip");
            tile.Padding = new Thickness(7, 2, 7, 2);
            tile.Margin = new Thickness(0, 2, 0, 3);
            tile.SetResourceReference(Border.BorderBrushProperty, "CtControlEdge");
            return tile;
        }

        private static TextBlock MutedNote(string message)
        {
            TextBlock note = Label(message);
            note.SetResourceReference(TextBlock.ForegroundProperty, "CtMuted");
            return note;
        }

        private Task Moderate(string operation, JToken member, string list = null, string duration = null) =>
            session.Send("session.moderation", "server", new JObject { ["operation"] = operation, ["memberId"] = member["memberId"], ["list"] = list, ["duration"] = duration });

        private static string Role(string value) => value == "owner" ? "Owner / Host" : value == "admin" ? "Admin" : "Member";

        private StackPanel ChatPanel(ListBox log)
        {
            var panel = new StackPanel();
            panel.Children.Add(log);
            var chatStatus = MutedNote("");
            chatStatus.Margin = new Thickness(0, 6, 0, 3);
            panel.Children.Add(chatStatus);
            var input = Field("Chat Message", 4000);
            ConfigureComposer(input, false);
            input.GotKeyboardFocus += (_, __) => documents.ChatFocused = true;
            input.LostKeyboardFocus += (_, __) => documents.ChatFocused = false;
            async Task Send()
            {
                string text = input.Text.Trim();
                if ((string)session.State["phase"] != "active" || text.Length == 0 || text[0] != '/' && !session.Joined) return;
                if (text[0] == '/') await SendAiCommand(text);
                else await session.Send("chat.message", "all", new JObject { ["text"] = text });
                input.Clear();
            }
            input.PreviewKeyDown += async (_, args) =>
            {
                if (args.Key != Key.Enter || input.AcceptsReturn && Keyboard.Modifiers == ModifierKeys.Shift) return;
                args.Handled = true;
                await Run(Send);
            };
            var send = Button("Send", Send, primary: true);
            send.Margin = new Thickness(0, 2, 0, 0);
            send.HorizontalAlignment = HorizontalAlignment.Right;
            panel.Children.Add(input);
            panel.Children.Add(send);
            void UpdateChat()
            {
                string app = (string)session.State["app"];
                bool active = (string)session.State["phase"] == "active";
                string text = input.Text.TrimStart();
                input.IsEnabled = active && (session.Joined || app == "idle");
                send.IsEnabled = input.IsEnabled && text.Length != 0 && (session.Joined || text[0] == '/');
                string note = session.Joined ? (session.Chat.Count == 0 ? "No messages yet." : "") :
                    app == "reconnecting" ? "Visual Studio is reconnecting." : "Join in Visual Studio from the Session tab to chat.";
                chatStatus.Text = note;
                chatStatus.Visibility = note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            input.TextChanged += (_, __) => UpdateChat();
            panel.Loaded += (_, __) => { session.Changed += UpdateChat; UpdateChat(); };
            panel.Unloaded += (_, __) => session.Changed -= UpdateChat;
            UpdateChat();
            return panel;
        }

        private bool IsEditorAiAvailable() => AiRequestAvailable;

        private FrameworkElement CreateEditorChat()
        {
            var log = new ListBox { Height = 140 };
            var compose = ChatPanel(log);
            int displayed = -1;
            string newest = null;
            void RefreshChat()
            {
                int count = session.Chat.Count;
                string last = count > 0 ? session.Chat[count - 1].Text : null;
                if (count == displayed && newest == last) return;
                displayed = count;
                newest = last;
                var lines = session.Chat.Skip(Math.Max(0, count - 12)).Select(line => line.Name + "  " + line.Text).ToArray();
                log.ItemsSource = lines;
                if (lines.Length > 0) log.ScrollIntoView(lines[lines.Length - 1]);
            }
            compose.Loaded += (_, __) => { session.Changed += RefreshChat; RefreshChat(); };
            compose.Unloaded += (_, __) => session.Changed -= RefreshChat;
            var surface = new StackPanel();
            var presenters = new ChatRequestPanel(this, surface, compose, CreateAiComposer());
            void Update() => presenters.Show(session.Joined && EditorPreferences.ShowEditorChat, AiRequestAvailable && EditorPreferences.ShowEditorAi);
            surface.Loaded += (_, __) =>
            {
                session.Changed += Update;
                documents.EditorAiChanged += Update;
                EditorPreferences.Changed += Update;
                Update();
            };
            surface.Unloaded += (_, __) =>
            {
                session.Changed -= Update;
                documents.EditorAiChanged -= Update;
                EditorPreferences.Changed -= Update;
            };
            Update();
            return surface;
        }

        private void AddColors(StackPanel target, Button[] buttons, Func<int, Task> select)
        {
            var grid = new UniformGrid { Columns = 5, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 3, 0, 5) };
            for (int i = 0; i < buttons.Length; i++)
            {
                int index = i;
                var button = Button("", () => select(index));
                button.Width = button.Height = 29;
                button.MinHeight = 0;
                button.Margin = new Thickness(2);
                button.Padding = new Thickness(2);
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.VerticalContentAlignment = VerticalAlignment.Stretch;
                button.ToolTip = paletteNames[i];
                button.SetResourceReference(Control.BackgroundProperty, "CtSurface");
                button.Content = new Border { Background = ColorBrush(paletteColors[i]), CornerRadius = new CornerRadius(2) };
                AutomationProperties.SetName(button, paletteNames[i]);
                grid.Children.Add(button);
                buttons[i] = button;
            }
            target.Children.Add(grid);
        }

        private static void SetSwatchSelection(Button button, bool selected)
        {
            if (button.Tag is bool current && current == selected) return;
            button.Tag = selected;
            button.BorderThickness = new Thickness(selected ? 2 : 1);
            button.Padding = new Thickness(selected ? 1 : 2);
            button.SetResourceReference(Control.BorderBrushProperty, selected ? "CtTitle" : "CtControlEdge");
        }

        private static TextBox Field(string name, int max = 0)
        {
            var field = new TextBox { MinHeight = 22, Margin = new Thickness(0, 2, 0, 4), MaxLength = max };
            AutomationProperties.SetName(field, name);
            return field;
        }

        private static TextBlock Label(string text) => new TextBlock { Text = text, Margin = new Thickness(0, 2, 0, 2), TextWrapping = TextWrapping.Wrap };

        private static void AddField(Panel target, string title, Control field)
        {
            var label = Label(title);
            target.Children.Add(label);
            AutomationProperties.SetLabeledBy(field, label);
            target.Children.Add(field);
        }

        private Button Button(string title, Func<Task> action, bool primary = false)
        {
            var button = new Button { Content = title, MinHeight = 24, Padding = new Thickness(9, 2, 9, 2), Margin = new Thickness(0, 3, 4, 2), HorizontalAlignment = HorizontalAlignment.Left };
            if (primary)
            {
                button.SetResourceReference(Control.BackgroundProperty, "CtSelected");
                button.SetResourceReference(Control.ForegroundProperty, "CtSelectedText");
                button.SetResourceReference(Control.BorderBrushProperty, "CtFocus");
            }
            button.Click += async (_, __) => await Run(action);
            return button;
        }

        private static WrapPanel Actions(params Button[] buttons)
        {
            var panel = new WrapPanel();
            for (int i = 0; i < buttons.Length; i++) panel.Children.Add(buttons[i]);
            return panel;
        }

        private static FrameworkElement Row(string name, string details, params Button[] buttons)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var actions = Actions(buttons);
            DockPanel.SetDock(actions, Dock.Right);
            row.Children.Add(actions);
            row.Children.Add(Label(string.IsNullOrEmpty(details) ? name : name + "  ·  " + details));
            return row;
        }

        private static StackPanel Card(StackPanel parent, string title, bool expanded = true) => Card(parent, title, out _, expanded);

        private static StackPanel Card(StackPanel parent, string title, out Expander expander, bool expanded = true)
        {
            var contents = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
            expander = new Expander { Header = Label(title), IsExpanded = expanded, Content = contents };
            ((TextBlock)expander.Header).FontWeight = FontWeights.SemiBold;
            expander.SetResourceReference(ForegroundProperty, "CtText");
            parent.Children.Add(Frame(expander, "CtCard"));
            return contents;
        }

        private static Border Frame(UIElement content, string key)
        {
            var border = new Border { Child = content, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 3, 0, 5) };
            border.SetResourceReference(Border.BackgroundProperty, key);
            border.SetResourceReference(Border.BorderBrushProperty, "CtEdge");
            return border;
        }

        private static Style TabStyle()
        {
            var style = new Style(typeof(TabItem));
            var chrome = new FrameworkElementFactory(typeof(Border));
            chrome.Name = "Chrome";
            chrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            chrome.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            chrome.SetResourceReference(Border.BorderBrushProperty, "CtEdge");
            chrome.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            chrome.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var caption = new FrameworkElementFactory(typeof(TextBlock));
            caption.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(TabItem.Header))
                { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            caption.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
            caption.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            chrome.AppendChild(caption);
            var template = new ControlTemplate(typeof(TabItem)) { VisualTree = chrome };
            var focused = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
            focused.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("CtTitle"), "Chrome"));
            template.Triggers.Add(focused);
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            style.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("CtCard")));
            style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("CtText")));
            var selected = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
            selected.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("CtSelected")));
            selected.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("CtSelectedText")));
            selected.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Bold));
            style.Triggers.Add(selected);
            return style;
        }

        private void ThemeChanged(ThemeChangedEventArgs args) => Dispatcher.BeginInvoke(new Action(ApplyTheme));

        internal static readonly Lazy<ResourceDictionary> PanelStyles = new Lazy<ResourceDictionary>(() =>
        {
            using (Stream style = Assembly.GetExecutingAssembly().GetManifestResourceStream("CodeTogether.SessionPanel.xaml"))
                return (ResourceDictionary)System.Windows.Markup.XamlReader.Load(style);
        });

        private void ApplyTheme() => ApplyPalette(Resources);

        internal static void ApplyPalette(ResourceDictionary resources)
        {
            var baseColor = VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBackgroundColorKey);
            bool dark = baseColor.R + baseColor.G + baseColor.B < 384;
            bool contrast = SystemParameters.HighContrast;
            resources["CtSurface"] = contrast ? SystemColors.WindowBrush : ColorBrush(dark ? "#171B25" : "#F3F6FB");
            resources["CtText"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(dark ? "#EDF2FB" : "#212937");
            resources["CtCard"] = contrast ? SystemColors.ControlBrush : ColorBrush(dark ? "#212937" : "#FFFFFF");
            resources["CtPresence"] = contrast ? SystemColors.ControlBrush : ColorBrush(dark ? "#202936" : "#E8F0FB");
            resources["CtEdge"] = contrast ? SystemColors.ActiveBorderBrush : ColorBrush(dark ? "#3D4F66" : "#BACBE1");
            resources["CtTitle"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(dark ? "#B9D6FF" : "#284F82");
            resources["CtSelected"] = contrast ? SystemColors.HighlightBrush : ColorBrush("#2B548A");
            resources["CtSelectedText"] = contrast ? SystemColors.HighlightTextBrush : Brushes.White;
            resources["CtInput"] = contrast ? SystemColors.WindowBrush : ColorBrush(dark ? "#343F51" : "#E5EDF8");
            resources["CtButton"] = contrast ? SystemColors.ControlBrush : ColorBrush(dark ? "#27354B" : "#D7E5F6");
            resources["CtControlEdge"] = contrast ? SystemColors.ActiveBorderBrush : ColorBrush(dark ? "#536882" : "#8DA6C5");
            resources["CtFocus"] = contrast ? SystemColors.HighlightBrush : ColorBrush(dark ? "#86B4F4" : "#37669E");
            resources["CtMuted"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(dark ? "#B0C3DC" : "#486180");
            resources["CtOnline"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(dark ? "#8CCB9A" : "#24683B");
            resources["CtChip"] = contrast ? SystemColors.ControlBrush : ColorBrush(dark ? "#2C394D" : "#DBE8F8");
        }

        internal static Brush ColorBrush(string hex)
        {
            try
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                brush.Freeze();
                return brush;
            }
            catch (FormatException) { return Brushes.SlateBlue; }
        }
    }
}




