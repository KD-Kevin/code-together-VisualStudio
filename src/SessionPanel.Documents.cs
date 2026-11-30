using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Operations;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class SessionPanel
    {
        private readonly EditorCollaboration documents = EditorCollaboration.Instance;
        private readonly TextBox projectRoot = Field("Local Workspace Root");
        private readonly TextBox projectScope = Field("Project Scope ID", 10);
        private readonly PasswordBox projectToken = new PasswordBox();
        private readonly PasswordBox additionalGrants = new PasswordBox();
        private readonly TextBlock documentStatus = Label("");
        private readonly StackPanel filePermissions = new StackPanel(), projectPermissions = new StackPanel(), offers = new StackPanel();
        private readonly ComboBox permissionProjects = new ComboBox();
        private readonly ComboBox versions = new ComboBox { DisplayMemberPath = "Label" };
        private Button localLockButton;
        private RemoteDocument displayed;
        private bool selectingVersion;
        private Expander projectAccess, localPermissionSettings;
        private const string DefaultScope = "1";
        private bool selectingPermissionProject;
        private uint permissionProject;
        private string selectedPath;
        private IComponentModel ComponentModel => (IComponentModel)Microsoft.VisualStudio.Shell.ServiceProvider.GlobalProvider.GetService(typeof(SComponentModel));

        private void BuildDocuments(StackPanel page)
        {
            var activity = Card(page, "Script Activity");
            activity.Children.Add(documentStatus);
            AddField(activity, "Version", versions);
            localLockButton = Button("Toggle Local Lock", () =>
            {
                string path = selectedPath ?? documents.Active?.Path;
                if (path == null) throw new InvalidOperationException("Open a local script.");
                documents.ToggleLock(path);
                return Task.CompletedTask;
            });
            activity.Children.Add(Actions(Button("Refresh Version", RefreshVersion), Button("Offer Local Version", OfferSync), localLockButton));
            BuildLocalScriptPermissions(page);
            Card(page, "Session Script Permissions").Children.Add(filePermissions);
            Card(page, "Project File Access").Children.Add(projectPermissions);
            permissionProjects.SelectionChanged += (_, __) =>
            {
                if (selectingPermissionProject || !(permissionProjects.SelectedItem is uint scope)) return;
                permissionProject = scope;
                RenderFilePermissions();
            };
            Card(page, "Incoming Changes").Children.Add(offers);
            versions.SelectionChanged += async (_, __) =>
            {
                if (selectingVersion || !(versions.SelectedItem is VersionChoice choice)) return;
                await Run(async () =>
                {
                    if (choice.Client == 0) OpenLocal(selectedPath ?? documents.Active?.Path);
                    else await documents.Follow(choice.Client, selectedPath ?? documents.Active?.Path);
                });
            };
            Loaded += (_, __) =>
            {
                documents.Updated -= RenderDocuments;
                documents.Updated += RenderDocuments;
                documents.ReviewRequested -= ReviewInline;
                documents.ReviewRequested += ReviewInline;
                RefreshRoot();
                RenderDocuments();
            };
            Unloaded += (_, __) =>
            {
                documents.Updated -= RenderDocuments;
                documents.ReviewRequested -= ReviewInline;
            };
        }

        private void ReviewInline(PendingEdit edit) => _ = Run(() => Review(edit));

        private void ShowScriptAccess(ScriptAccessException failure)
        {
            if (!failure.NeedsSetup)
            {
                MessageBox.Show(failure.Message, "Script Collaboration", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (MessageBox.Show(failure.Help + "\n\nOpen Project Access now?", "Script Collaboration",
                MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;
            tabs.SelectedIndex = Array.IndexOf(Tabs, "Misc");
            localPermissionSettings.IsExpanded = true;
            projectAccess.IsExpanded = true;
            projectAccess.Dispatcher.BeginInvoke(new Action(projectAccess.BringIntoView));
        }

        private void BuildGrant(StackPanel parent)
        {
            var panel = AiFoldout(parent, "Project Access", out projectAccess);
            panel.Children.Add(MutedNote("Set the same scope ID and grant token as your teammates, then host or rejoin to share scripts."));
            var findRoot = Button("Find Root", () =>
            {
                string root = DetectWorkspaceRoot();
                if (root == null)
                    MessageBox.Show("Open a solution or folder in Visual Studio, or enter the path to your local checkout.", "Project Access",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                else
                {
                    projectRoot.Text = root;
                    RefreshRoot();
                }
                return Task.CompletedTask;
            });
            findRoot.ToolTip = "Use the folder for the current Visual Studio solution or open workspace.";
            projectRoot.ToolTip = "Your local checkout. If blank, Code Together uses the active solution or open folder.";
            var rootLabel = Label("Local Workspace Root");
            panel.Children.Add(rootLabel);
            System.Windows.Automation.AutomationProperties.SetLabeledBy(projectRoot, rootLabel);
            var rootRow = new DockPanel { MinHeight = 26, Margin = new Thickness(0, 2, 0, 4) };
            findRoot.Margin = new Thickness(7, 0, 0, 0);
            projectRoot.Margin = new Thickness(0);
            findRoot.VerticalAlignment = projectRoot.VerticalAlignment = VerticalAlignment.Stretch;
            DockPanel.SetDock(findRoot, Dock.Right);
            rootRow.Children.Add(findRoot);
            rootRow.Children.Add(projectRoot);
            panel.Children.Add(rootRow);
            projectScope.Text = DefaultScope;
            projectScope.ToolTip = "A positive number that identifies the project in this session. Teammates use the same value.";
            AddField(panel, "Project Scope ID", projectScope);
            var autoScope = new CheckBox { Content = "Use Scope ID 1 When Joining", IsChecked = EditorPreferences.UseDefaultProjectScopeOnJoin };
            autoScope.ToolTip = "Reset the scope ID to 1 when you join. Turn this off to join with a custom ID.";
            autoScope.Click += async (_, __) => await Run(() =>
            {
                EditorPreferences.Set("projectAccess.autoScopeOne", autoScope.IsChecked == true);
                return Task.CompletedTask;
            });
            AddSwitch(panel, autoScope);
            projectToken.ToolTip = "Use the host's grant token. Everyone who needs script access enters the same token.";
            AddField(panel, "Project Grant Token", projectToken);
            var generate = Button("Generate Token", () =>
            {
                if (projectToken.Password.Length == 0 || MessageBox.Show("Replace the token entered here? Teammates will need the new token when you next host.",
                    "Generate Project Token", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                {
                    var bytes = new byte[24];
                    using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
                    projectToken.Password = BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
                }
                return Task.CompletedTask;
            });
            generate.ToolTip = "Create a new token when hosting. If joining, paste the token from your host.";
            var copy = Button("Copy Token", () =>
            {
                Clipboard.SetText(projectToken.Password);
                return Task.CompletedTask;
            });
            copy.ToolTip = "Copy this token so you can share it privately with teammates.";
            copy.IsEnabled = projectToken.Password.Length > 0;
            projectToken.PasswordChanged += (_, __) => copy.IsEnabled = projectToken.Password.Length > 0;
            AddRightActions(panel, generate, copy);
            var advanced = AiFoldout(panel, "Additional Grants", out _);
            AddField(advanced, "Project Grants", additionalGrants);
            additionalGrants.ToolTip = "Optional. Enter scope ID and token pairs as ID=token, separated by commas. When hosting, these projects become available to teammates with grants.";
            projectRoot.LostKeyboardFocus += (_, __) => { try { RefreshRoot(); } catch (Exception failure) { error.Text = failure.Message; } };
        }

        private static string DetectWorkspaceRoot()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var solution = (IVsSolution)Microsoft.VisualStudio.Shell.ServiceProvider.GlobalProvider.GetService(typeof(SVsSolution));
            if (solution != null && solution.GetSolutionInfo(out string directory, out _, out _) == 0 && Directory.Exists(directory))
                return directory;
            try
            {
                var dte = (EnvDTE.DTE)Microsoft.VisualStudio.Shell.ServiceProvider.GlobalProvider.GetService(typeof(EnvDTE.DTE));
                string folder = dte?.Solution?.FullName;
                if (Directory.Exists(folder)) return folder;
            }
            catch (System.Runtime.InteropServices.COMException) { }
            return null;
        }

        private void RefreshRoot()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string path = projectRoot.Text.Trim();
            if (path.Length == 0) path = DetectWorkspaceRoot();
            string root = string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
            if (root == documents.Root) return;
            documents.Root = root;
            RenderDocuments();
        }

        private void SetGrant(JObject request, JObject options, bool host)
        {
            RefreshRoot();
            if (!host && EditorPreferences.UseDefaultProjectScopeOnJoin) projectScope.Text = DefaultScope;
            string scope = projectScope.Text.Trim(), token = projectToken.Password.Trim();
            var grants = new JArray();
            var used = new System.Collections.Generic.HashSet<uint>();
            uint primary = 0;
            uint AddGrant(string id, string secret)
            {
                if (!uint.TryParse(id, out uint number) || number == 0 || !System.Text.RegularExpressions.Regex.IsMatch(secret, "^[a-zA-Z0-9_-]{32,128}$"))
                    throw new ScriptAccessException("Enter a positive project scope ID and a grant token with 32 to 128 letters, digits, underscores, or hyphens.");
                if (!used.Add(number)) throw new ScriptAccessException("Enter each project scope only once.");
                grants.Add(new JObject { ["scopeId"] = number, ["token"] = secret });
                return number;
            }
            if (token.Length != 0)
            {
                if (!Directory.Exists(documents.Root)) throw new ScriptAccessException("Choose the local workspace root for this project grant.");
                primary = AddGrant(scope, token);
            }
            string[] additional = additionalGrants.Password.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < additional.Length; i++)
            {
                string[] pair = additional[i].Split('=');
                if (pair.Length != 2) throw new ScriptAccessException("Enter additional grants as ID=token, separated by commas.");
                AddGrant(pair[0].Trim(), pair[1].Trim());
            }
            if (grants.Count > 32) throw new ScriptAccessException("Use at most 32 project grants per session.");
            documents.Scope = primary;
            if (grants.Count == 0) return;
            options["scopeGrants"] = grants;
            if (host)
            {
                var hosted = (JArray)grants.DeepClone();
                for (int i = 0; i < hosted.Count; i++) hosted[i]["capabilities"] = new JArray("code");
                request["workspaceScopes"] = hosted;
            }
        }

        private void AddParticipantRow(JToken user, string displayName, string activity, string apps)
        {
            bool isLocal = (int?)user["userId"] == session.UserId;
            string caption = (displayName ?? "Participant") + (isLocal ? " (You)" : "");
            var identity = new StackPanel();
            var title = Label(caption);
            title.FontWeight = FontWeights.SemiBold;
            identity.Children.Add(title);
            if (apps.Length > 0) identity.Children.Add(MutedNote(apps));
            var row = new DockPanel();
            var dot = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 6, 0),
                Background = ColorBrush((string)user["color"] ?? "#8CA1BD"), VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(dot);
            var activityLabel = MutedNote(activity);
            activityLabel.Margin = new Thickness(8, 0, 0, 0);
            activityLabel.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(activityLabel, Dock.Right);
            row.Children.Add(activityLabel);
            row.Children.Add(identity);

            if (isLocal)
            {
                var select = Button("", () =>
                {
                    sessionColors.IsOpen = true;
                    sessionColors.Child.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
                    return Task.CompletedTask;
                });
                select.Content = row;
                select.HorizontalAlignment = HorizontalAlignment.Stretch;
                select.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                select.Margin = new Thickness(0, 2, 0, 3);
                select.Padding = new Thickness(7, 2, 7, 2);
                select.SetResourceReference(BackgroundProperty, "CtChip");
                select.SetResourceReference(BorderBrushProperty, "CtEdge");
                select.ToolTip = "Change your session color";
                System.Windows.Automation.AutomationProperties.SetName(select, caption + " · Change session color");
                roster.Children.Add(select);
                sessionColors.PlacementTarget = select;
                return;
            }

            var content = new StackPanel();
            content.Children.Add(row);
            var clients = user["clients"] as JArray;
            var choices = documents.Remote.Where(version => clients != null && clients.Any(app => (int?)app["clientId"] == version.Source)).ToArray();
            int userId = (int?)user["userId"] ?? 0;
            var actions = new WrapPanel();
            if (userId != 0 && session.Joined)
            {
                bool following = documents.FollowedUser == userId;
                var followDeveloper = Button(following ? "Stop Following" : "Follow Developer", () =>
                {
                    if (following) documents.StopFollowing();
                    else documents.FollowDeveloper(userId);
                    return Task.CompletedTask;
                });
                followDeveloper.ToolTip = following ? documents.FollowStatus : "Follow their active script, cursor, and scroll position in your project.";
                actions.Children.Add(followDeveloper);
                if (following) content.Children.Add(MutedNote(documents.FollowStatus));
            }
            int inspector = documents.ScriptInspectionClient(clients);
            if (inspector != 0) actions.Children.Add(Button("Inspect Scripts", () => InspectScripts(inspector, displayName)));
            if (choices.Length != 0)
            {
                for (int i = 0; i < choices.Length; i++)
                {
                    var version = choices[i];
                    var follow = Button(choices.Length == 1 ? "Open Script" : "Open " + Path.GetFileName(version.Path), () => documents.Follow(version.Source));
                    follow.ToolTip = version.Path;
                    actions.Children.Add(follow);
                }
            }
            if (actions.Children.Count != 0) content.Children.Add(actions);
            var tile = Frame(content, "CtChip");
            tile.Margin = new Thickness(0, 2, 0, 3);
            tile.Padding = new Thickness(7, 2, 7, 2);
            roster.Children.Add(tile);
        }

        private void RenderDocuments()
        {
            displayed = documents.DisplayedVersion;
            selectedPath = displayed?.Path;
            localLockButton.Visibility = displayed == null ? Visibility.Visible : Visibility.Collapsed;
            RenderRoster();
            string path = selectedPath ?? documents.Active?.Path;
            if (path == null) documentStatus.Text = documents.HasAccess ? "Open a script in the workspace." : "Join with a project grant to share script activity.";
            else if (displayed != null) documentStatus.Text = path + " (" + documents.Participant(displayed.Source) + ")";
            else documentStatus.Text = path + (documents.IsLocked(path) ? "  ·  Locked locally" : "");
            selectingVersion = true;
            var choices = documents.Versions.Where(item => item.Path == path && item.Scope == (displayed?.Scope ?? documents.Scope) && documents.CanRead(item))
                .Select(item => new VersionChoice(item.Source, documents.Participant(item.Source) + "  ·  " + item.Revision.Substring(0, 8))).ToList();
            if (path != null && (displayed == null || displayed.Scope == documents.Scope) && (documents.Local(path) != null || LocalFile(path) != null)) choices.Insert(0, new VersionChoice(0, "Local"));
            if (displayed != null && choices.All(item => item.Client != displayed.Source))
                choices.Add(new VersionChoice(displayed.Source, documents.Participant(displayed.Source) + "  ·  " + displayed.Revision.Substring(0, 8)));
            versions.ItemsSource = choices;
            versions.SelectedItem = choices.FirstOrDefault(item => item.Client == (displayed?.Source ?? 0));
            selectingVersion = false;
            RenderFilePermissions();
            offers.Children.Clear();
            if (documents.Pending.Count == 0) offers.Children.Add(Label("No changes awaiting review."));
            for (int i = 0; i < documents.Pending.Count; i++)
            {
                var offer = documents.Pending[i];
                offers.Children.Add(Row(offer.Sync ? offer.Path : documents.SuggestionTitle(offer), documents.Participant(offer.Source) + (offer.Sync ? "  ·  Sync" : "  ·  " + offer.Path),
                    Button("Review", () => Review(offer))));
            }
        }

        private void RenderFilePermissions()
        {
            string role = (string)session.Moderation["role"];
            bool canManage = role == "owner" || role == "admin" || session.Joined && session.State["server"]?["sessionId"] is JValue id &&
                JToken.DeepEquals(id, session.Settings["activeHost"]?["sessionId"]);
            filePermissions.Children.Clear();
            if (session.SessionScriptRules == null) filePermissions.Children.Add(MutedNote("This host does not publish session script permissions."));
            else
            {
                string[] keys = { "write", "draw", "highlight", "ping", "suggest" };
                string[] labels = { "Live Coding", "Drawing", "Highlighting", "Pinging", "Suggestions" };
                for (int i = 0; i < keys.Length; i++)
                {
                    string key = keys[i];
                    AddPermission(filePermissions, labels[i], documents.SessionAllows(key), enabled => documents.ChangeSessionRule(key, enabled));
                }
            }
            projectPermissions.Children.Clear();
            uint[] projects = session.ProjectScopes.Where(documents.HasProjectAccess).ToArray();
            if (projects.Length == 0)
            {
                projectPermissions.Children.Add(Label("A project grant on a Code Together host is required."));
                projectPermissions.Children.Add(Button("Project Access Help", () => throw new ScriptAccessException("Set up a project grant to share scripts.")));
                return;
            }
            if (!projects.Contains(permissionProject)) permissionProject = projects.Contains(documents.Scope) ? documents.Scope : projects[0];
            if (projects.Length > 1)
            {
                selectingPermissionProject = true;
                permissionProjects.ItemsSource = projects;
                permissionProjects.SelectedItem = permissionProject;
                AddField(projectPermissions, "Project Scope ID", permissionProjects);
                selectingPermissionProject = false;
            }
            uint scope = permissionProject;
            AddPermission(projectPermissions, "Read / View", documents.Allowed("read", scope), enabled => documents.ChangeRight("read", enabled, scope));
            AddPermission(projectPermissions, "Offer and Apply File Sync", documents.Allowed("sync", scope), enabled => documents.ChangeRight("sync", enabled, scope));
            if (session.SessionScriptRules == null)
            {
                AddPermission(projectPermissions, "Live Coding", documents.Allowed("write", scope), enabled => documents.ChangeRight("write", enabled, scope));
                AddPermission(projectPermissions, "Suggestions", documents.Allowed("suggest", scope), enabled => documents.ChangeRight("suggest", enabled, scope));
            }

            void AddPermission(StackPanel parent, string label, bool value, Func<bool, Task> change)
            {
                var toggle = new CheckBox { Content = label, IsChecked = value, IsEnabled = canManage };
                if (!canManage) System.Windows.Controls.ToolTipService.SetShowOnDisabled(toggle, true);
                toggle.ToolTip = canManage ? null : "Only the host, owner, or an admin can change session rules.";
                toggle.Click += async (_, __) =>
                {
                    bool enabled = toggle.IsChecked == true;
                    toggle.IsChecked = !enabled;
                    await Run(() => change(enabled));
                };
                AddSwitch(parent, toggle);
            }
        }

        private void BuildLocalScriptPermissions(StackPanel page, bool includeProjectAccess = false)
        {
            var card = Card(page, "My Script Permissions", out Expander permissions);
            card.Children.Add(MutedNote("Control what teammates can do in your script context. Session rules and script locks still apply."));
            var inspection = new CheckBox { Content = "Allow Remote Script Inspection", IsChecked = EditorPreferences.ShareScriptChanges,
                ToolTip = "Teammates with project read access can request your new or modified scripts and compare them with their own." };
            void RefreshInspection() => inspection.IsChecked = EditorPreferences.ShareScriptChanges;
            inspection.Loaded += (_, __) => { EditorPreferences.Changed += RefreshInspection; RefreshInspection(); };
            inspection.Unloaded += (_, __) => EditorPreferences.Changed -= RefreshInspection;
            inspection.Click += async (_, __) => await Run(() =>
            {
                try { EditorPreferences.Set("shareScriptChanges", inspection.IsChecked == true); }
                finally { RefreshInspection(); }
                return Task.CompletedTask;
            });
            AddSwitch(card, inspection);
            string[] keys = { "write", "draw", "highlight", "ping", "suggest" };
            string[] labels = { "Allow Live Coding", "Allow Drawing", "Allow Highlighting", "Allow Pinging", "Allow Suggestions" };
            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i];
                var toggle = new CheckBox { Content = labels[i], IsChecked = EditorPreferences.ScriptPermission(key) };
                void Refresh() => toggle.IsChecked = EditorPreferences.ScriptPermission(key);
                toggle.Loaded += (_, __) => { EditorPreferences.Changed += Refresh; Refresh(); };
                toggle.Unloaded += (_, __) => EditorPreferences.Changed -= Refresh;
                toggle.Click += async (_, __) => await Run(() =>
                {
                    try
                    {
                        EditorPreferences.Set("scriptPermission." + key, toggle.IsChecked == true);
                        documents.ScriptPermissionsChanged();
                    }
                    finally { Refresh(); }
                    return Task.CompletedTask;
                });
                AddSwitch(card, toggle);
            }
            if (includeProjectAccess)
            {
                localPermissionSettings = permissions;
                BuildGrant(card);
            }
        }

        private string LocalFile(string path)
        {
            if (!DocumentRevision.IsRelative(path) || string.IsNullOrWhiteSpace(documents.Root)) return null;
            string candidate = Path.Combine(documents.Root, path.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(candidate) ? candidate : null;
        }

        private void OpenLocal(string path)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            documents.StopFollowing();
            documents.CancelFollow();
            string file = documents.Local(path)?.FilePath ?? LocalFile(path);
            if (file == null) throw new InvalidOperationException("There is no local version of this script.");

            try
            {
                VsShellUtilities.OpenDocument(Microsoft.VisualStudio.Shell.ServiceProvider.GlobalProvider, file, Guid.Empty, out _, out _, out IVsWindowFrame frame, out _);
                frame?.Show();
            }
            finally { selectedPath = null; RenderDocuments(); }
        }

        private Task RefreshVersion()
        {
            if (!session.ProjectScopes.Any(documents.HasProjectAccess))
                throw new ScriptAccessException("A project grant is required to view shared script versions.");
            if (displayed == null) throw new InvalidOperationException("Follow a teammate first.");
            return documents.Follow(displayed.Source, displayed.Path);
        }

        private async Task OfferSync()
        {
            if (!session.ProjectScopes.Any(documents.HasProjectAccess))
                throw new ScriptAccessException("A project grant is required to offer file sync.");
            if (displayed == null) throw new InvalidOperationException("Follow the teammate version you want to update.");
            if (displayed.Scope != documents.Scope) throw new InvalidOperationException("File sync requires the same project.");
            var local = documents.Local(displayed.Path);
            if (local == null) throw new InvalidOperationException("Open the local version before offering a sync.");
            if (local.IsDirty) throw new InvalidOperationException("Save your local version before offering a sync.");
            await documents.Propose(displayed, 0, displayed.Text.Length, local.TextBuffer.CurrentSnapshot.GetText(), true);
            documentStatus.Text = "Sync offered for " + displayed.Path;
        }

        private Task Review(PendingEdit edit)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var content = new StackPanel { Margin = new Thickness(12) };
            content.Children.Add(Label(edit.Path + "  ·  " + edit.Revision.Substring(0, 8) + "  ·  Character " + edit.Start));
            content.Children.Add(Label("− Current Range"));
            var current = ScriptCodeEditor.Create(ComponentModel, edit.Path, edit.Before, editable: false);
            content.Children.Add(RangeEditor(current));
            content.Children.Add(Label("+ Proposed Range"));
            var proposed = ScriptCodeEditor.Create(ComponentModel, edit.Path, edit.After, editable: false);
            content.Children.Add(RangeEditor(proposed));
            var feedback = Label("");
            content.Children.Add(feedback);
            var dialog = new Microsoft.VisualStudio.PlatformUI.DialogWindow
            {
                Title = edit.Sync ? "Review File Sync" : documents.SuggestionTitle(edit), Width = 680, Height = 530,
                MinWidth = 400, MinHeight = 280, Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
            };
            dialog.Resources.MergedDictionaries.Add(Resources);
            content.SetResourceReference(Panel.BackgroundProperty, "CtSurface");
            content.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "CtText");
            content.Children.Add(Actions(Button("Accept", async () =>
            {
                var registry = ComponentModel.GetService<ITextUndoHistoryRegistry>();
                string result = await documents.Accept(edit, registry);
                if (result == null) dialog.Close();
                else feedback.Text = result;
            }), Button("Reject", () => { documents.Reject(edit); dialog.Close(); return Task.CompletedTask; })));
            try { dialog.ShowModal(); }
            finally { current.Close(); proposed.Close(); }
            return Task.CompletedTask;
        }

        private static FrameworkElement RangeEditor(IWpfTextViewHost host)
        {
            host.HostControl.Height = Math.Max(75, Math.Min(175, host.TextView.TextSnapshot.LineCount * host.TextView.LineHeight + 8));
            return host.HostControl;
        }

        private sealed class VersionChoice
        {
            internal int Client { get; }
            public string Label { get; }
            internal VersionChoice(int client, string label) { Client = client; Label = label; }
        }
    }
}






