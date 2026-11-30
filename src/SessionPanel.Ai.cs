using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class SessionPanel
    {
        private static readonly string[] AiProviders = { "ChatGPT", "Codex", "Claude", "Claude Code", "Gemini", "Grok", "Ollama", "Compatible API" };
        private const string AiEvent = "code-together.ai";
        private const string AiModelsKey = "code-together.ai.models";
        private readonly TextBlock aiStatus = MutedNote(""), aiResponse = Label(""), attachedApps = MutedNote(""), aiFeedback = MutedNote("");
        private string connectorState = "Disconnected";
        private readonly StackPanel agentRows = new StackPanel();
        private readonly CheckBox shareAi = new CheckBox { Content = "Share Workspace with Session" };
        private readonly CheckBox useLocalAi = new CheckBox { Content = "Use Local Workspace" };
        private JObject localAi, sharedAi;
        private string localPrimary, sharedPrimary;
        private string pendingSharedRequest;
        private string lastDiscoveryProject;
        private TaskCompletionSource<string> pendingSharedReply;
        private int aiClient;
        private bool aiBusy, aiAsking, preferLocalAi;
        private DateTime nextAiCheck;
        private Button connectorAction, joinAi, disconnectAi, resyncAi, loadOpenAiModels;
        private FrameworkElement keyCard, addAgentCard;
        private Action configureNewAgent;
        private bool UsesSharedAi => sharedAi != null && session.Joined && (!preferLocalAi || localAi == null) && (bool?)localAi?["sharing"] != true;
        private JObject CurrentAi => UsesSharedAi ? sharedAi : localAi;
        private bool UsesLocalProfiles => !UsesSharedAi && (localAi == null || (bool?)localAi["unityProfiles"] == true);
        private bool CanEditAi => UsesLocalProfiles || !UsesSharedAi && (bool?)localAi?["editable"] == true;
        private AiAgent primaryAi;
        private bool AiRequestAvailable => primaryAi?.Ready == true;

        private void BuildAi(StackPanel page)
        {
            var request = Card(page, "AI Request");
            aiRequestCard = (FrameworkElement)page.Children[page.Children.Count - 1];
            aiPanels = new ChatRequestPanel(this, request, ChatPanel(aiChatLog), CreateAiComposer(), requestFirst: true);

            var workspace = Card(page, "AI Workspace");
            workspace.Children.Add(aiStatus);
            workspace.Children.Add(attachedApps);
            AddRightActions(workspace, resyncAi = Button("Resync Workspace", ResyncAi),
                joinAi = Button("Join Existing Workspace", JoinAiWorkspace),
                connectorAction = Button("Start Local Workspace", () => CanStopConnector
                    ? StopLocalAi() : StartLocalAi(), primary: true));
            resyncAi.ToolTip = "Reconnect to the saved workspace or refresh its current agents.";
            joinAi.ToolTip = "Find a running workspace on this computer. If none can be selected automatically, enter its URL and token.";
            connectorAction.ToolTip = "Start a connector for the open project, or stop a workspace owned by your local user.";
            var configureAgent = Button("Configure Agent", () =>
            {
                if (addAgentCard is Expander add)
                {
                    add.IsExpanded = true;
                    add.Dispatcher.BeginInvoke(new Action(add.BringIntoView));
                    configureNewAgent?.Invoke();
                }
                return Task.CompletedTask;
            }, primary: true);
            AddRightActions(workspace, configureAgent);
            AddRightActions(workspace, Button("Copy Setup Request for Work", CopyAiSetup));
            workspace.Children.Add(aiFeedback);
            var manual = AiFoldout(workspace, "Manual Setup", out _);
            AddRightActions(manual, Button("Check Codex Sign-in", CheckCodexSignIn));
            disconnectAi = Button("Disconnect Workspace", () => ChangeAi("aiStop"));
            AddRightActions(manual, disconnectAi);
            BuildProviderSetup(manual);
            AddSwitch(workspace, shareAi);
            shareAi.Click += async (_, __) =>
            {
                bool enabled = shareAi.IsChecked == true;
                shareAi.IsChecked = !enabled;
                await ChangeAi("aiShare", new JObject { ["enabled"] = enabled });
            };
            AddSwitch(workspace, useLocalAi);
            useLocalAi.Click += (_, __) => { preferLocalAi = useLocalAi.IsChecked == true; RenderAi(); };
            var rule = new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6) };
            rule.SetResourceReference(Border.BackgroundProperty, "CtEdge");
            workspace.Children.Add(rule);
            var editorRequest = new CheckBox { Content = "Show AI Request in Editor", IsChecked = EditorPreferences.ShowEditorAi };
            AddSwitch(workspace, editorRequest);
            editorRequest.Click += async (_, __) => await Run(() =>
            {
                EditorPreferences.Set("editorAi", editorRequest.IsChecked == true);
                return Task.CompletedTask;
            });
            AddSwitch(workspace, showAi);
            showAi.Click += async (_, __) => await SetToggle(AiFooterPref, showAi);

            var agents = Card(page, "AI Agents");
            agents.Children.Add(agentRows);
            var add = AiFoldout(agents, "Add Agent", out var addFoldout);
            addAgentCard = addFoldout;
            configureAgent.SetBinding(VisibilityProperty, new Binding(nameof(Visibility)) { Source = addFoldout });
            BuildAgentSettings(add, null);
            BuildModelLibrary(AiFoldout(agents, "Model Library", out _));

            BuildAiGuide(Card(page, "Manual Setup Guide", expanded: false));
            RenderAi();
        }

        private void BuildProviderSetup(StackPanel parent)
        {
            var keys = AiFoldout(parent, "Provider API Keys", out var keyFoldout);
            keyCard = keyFoldout;
            var provider = new ComboBox { ItemsSource = new[] { "ChatGPT", "Claude", "Gemini", "Grok" }, SelectedIndex = 0 };
            var key = new PasswordBox();
            AddField(keys, "Provider", provider);
            AddField(keys, "API Key", key);
            AddRightActions(keys, Button("Apply Key for This Workspace", async () =>
            {
                if (key.Password.Trim().Length == 0) return;
                if (await ChangeAi("aiKey", new JObject { ["provider"] = (string)provider.SelectedItem, ["key"] = key.Password.Trim() })) key.Clear();
            }));
            keys.Children.Add(MutedNote("Keys entered here are kept in the running workspace. Use provider environment variables for future launches."));
        }

        private static StackPanel AiFoldout(Panel parent, string title, out Expander foldout)
        {
            var body = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            foldout = new Expander { Header = Label(title), Content = body, Margin = new Thickness(0, 5, 0, 3) };
            parent.Children.Add(foldout);
            return body;
        }

        private void BuildAiGuide(StackPanel guide)
        {
            var tabs = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
            var provider = new ComboBox();
            var instructions = MutedNote("");
            var coding = new[] { "Codex", "Claude Code" };
            var chat = AiProviders.Where(item => !coding.Contains(item)).ToArray();
            Button codingTab = null, chatTab = null;
            codingTab = Button("Coding Agent", () => Show(coding), primary: true);
            chatTab = Button("Chat Provider", () => Show(chat));
            codingTab.HorizontalAlignment = chatTab.HorizontalAlignment = HorizontalAlignment.Stretch;
            tabs.Children.Add(codingTab);
            tabs.Children.Add(chatTab);
            guide.Children.Add(tabs);
            AddSettingsField(guide, "Provider", provider);
            guide.Children.Add(instructions);
            provider.SelectionChanged += (_, __) =>
            {
                instructions.Text = (string)provider.SelectedItem switch
                {
                    "Codex" => "1. Install Codex CLI and sign in with your ChatGPT account.\n2. Add a Codex agent and choose Provider Default or enter a model ID.\n3. Enable project edits only if you want the agent to change files.\n4. Save the agent and select Start.",
                    "Claude Code" => "1. Install Claude Code and configure the Claude API key.\n2. Add a Claude Code agent with Provider Default or a model ID.\n3. Save the agent and select Start.",
                    "Ollama" => "1. Start Ollama and download a model.\n2. Add an Ollama agent with that model ID.\n3. Save the agent and select Start.",
                    "Compatible API" => "1. Enter the full chat completions URL and an optional CODE_TOGETHER_AGENT_KEY_ environment variable.\n2. Add an agent with the endpoint's model ID.\n3. Save the agent and select Start.",
                    _ => "1. Create an API key for the selected provider.\n2. Open Manual Setup and apply the key in Provider API Keys.\n3. Add an agent with a model ID, save it, and select Start."
                };
            };
            Show(coding);
            Task Show(string[] choices)
            {
                provider.ItemsSource = choices;
                provider.SelectedIndex = 0;
                codingTab.SetResourceReference(Control.BackgroundProperty, choices == coding ? "CtSelected" : "CtButton");
                chatTab.SetResourceReference(Control.BackgroundProperty, choices == chat ? "CtSelected" : "CtButton");
                return Task.CompletedTask;
            }
        }

        private async Task JoinAiWorkspace()
        {
            if (aiBusy) return;
            string project = AiProject();
            string script = FindAiConnector(project, browse: false);
            if (script != null &&
                await ChangeAi("aiAutoAttach", new JObject { ["script"] = script, ["project"] = project }) && localAi != null) return;
            await OpenAiAttachment();
        }

        private Task OpenAiAttachment()
        {
            var fields = new StackPanel { Margin = new Thickness(12) };
            var address = Field("Workspace URL");
            address.Text = Environment.GetEnvironmentVariable("CODE_TOGETHER_AGENT_URL") ?? "http://127.0.0.1:47621";
            var token = new PasswordBox { Password = Environment.GetEnvironmentVariable("CODE_TOGETHER_AGENT_TOKEN") ?? "" };
            AddSettingsField(fields, "Workspace URL", address);
            AddSettingsField(fields, "Attachment Token", token);
            var status = MutedNote("");
            fields.Children.Add(status);
            var dialog = new Microsoft.VisualStudio.PlatformUI.DialogWindow { Title = "Join Existing Workspace", Width = 460, SizeToContent = SizeToContent.Height, Content = fields };
            dialog.Resources.MergedDictionaries.Add(Resources);
            Button attach = null;
            attach = Button("Join", async () =>
            {
                attach.IsEnabled = false;
                try
                {
                    if (await ChangeAi("aiAttach", new JObject { ["url"] = address.Text.Trim(), ["token"] = token.Password.Trim(), ["project"] = AiProject() }))
                    {
                        token.Clear();
                        dialog.Close();
                    }
                    else status.Text = aiFeedback.Text;
                }
                finally { attach.IsEnabled = true; }
            }, primary: true);
            AddRightActions(fields, Button("Cancel", () => { dialog.Close(); return Task.CompletedTask; }), attach);
            dialog.ShowModal();
            return Task.CompletedTask;
        }

        private Task CopyModelChange(AiAgent agent, string model)
        {
            Clipboard.SetText("Update my Code Together " + agent.Provider + " agent named " + agent.Name +
                " to model " + model + " in the Visual Studio workspace for " + (AiProject() ?? "my open solution") +
                ". Preserve its mode, budget and edit permissions. Verify the configuration without sending a model request.");
            aiFeedback.Text = "Model change request copied.";
            return Task.CompletedTask;
        }

        private void BuildAgentSettings(StackPanel card, AiAgent agent)
        {
            var provider = new ComboBox { ItemsSource = AiProviders, SelectedItem = agent?.Provider ?? "ChatGPT", IsEnabled = agent == null };
            var model = new ComboBox { IsEditable = true, DisplayMemberPath = nameof(SavedAiModel.Label) };
            string modelText = agent?.Model == "Default" ? "Provider Default" : agent?.Model ?? "gpt-4.1-mini";
            var nickname = Field("Nickname", 64);
            nickname.Text = agent?.Name ?? "";
            var mode = new ComboBox { ItemsSource = new[] { "Off", "On Request" }, SelectedIndex = agent?.Off == true ? 0 : 1 };
            var edits = new CheckBox { Content = "Allow Codex to edit this project", IsChecked = agent?.AllowEdits == true };
            var compatible = new StackPanel();
            var endpoint = Field("Endpoint");
            endpoint.Text = (string)agent?.Data["endpoint"] ?? "";
            var keyVariable = Field("Key Variable");
            keyVariable.Text = (string)agent?.Data["keyEnvironment"] ?? "";
            var requests = Field("Requests per Day", 9);
            requests.Text = (string)agent?.Data["dailyRequests"] ?? "0";
            var tokens = Field("Output Tokens per Day", 9);
            tokens.Text = (string)agent?.Data["dailyOutputTokens"] ?? "0";
            if (agent == null) AddSettingsField(card, "Provider", provider);
            AddSettingsField(card, "Nickname", nickname);
            AddSettingsField(card, "Model", model);
            AddSettingsField(card, "Mode", mode);
            AddSettingsField(card, "Requests per Day", requests);
            var tokenFields = new StackPanel();
            AddSettingsField(tokenFields, "Output Tokens per Day", tokens);
            card.Children.Add(tokenFields);
            requests.ToolTip = tokens.ToolTip = "Enter 0 for no daily limit.";
            AddSwitch(card, edits);
            AddSettingsField(compatible, "Endpoint", endpoint);
            AddSettingsField(compatible, "Key Variable", keyVariable);
            card.Children.Add(compatible);
            void UpdateProvider()
            {
                string name = (string)provider.SelectedItem;
                edits.Visibility = name == "Codex" ? Visibility.Visible : Visibility.Collapsed;
                compatible.Visibility = name == "Compatible API" ? Visibility.Visible : Visibility.Collapsed;
                tokens.IsEnabled = name == "ChatGPT" || name == "Claude";
                tokenFields.Visibility = tokens.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
                model.ItemsSource = ReadArrayPreference(AiModelsKey).Where(entry => (string)entry["provider"] == name)
                    .Select(entry => new SavedAiModel((string)entry["id"], (string)entry["label"]))
                    .Prepend(new SavedAiModel(name == "Codex" || name == "Claude Code" ? "Provider Default" : name == "ChatGPT" ? "gpt-4.1-mini" : "",
                        null)).Where(item => !string.IsNullOrEmpty(item.Id)).GroupBy(item => item.Id).Select(group => group.First()).ToArray();
            }
            TextSearch.SetTextPath(model, "Id");
            model.DropDownOpened += (_, __) =>
            {
                string entered = model.Text;
                UpdateProvider();
                model.Text = entered;
            };
            provider.SelectionChanged += (_, __) =>
            {
                string name = (string)provider.SelectedItem;
                UpdateProvider();
                model.Text = name == "ChatGPT" ? "gpt-4.1-mini" : name == "Codex" || name == "Claude Code" ? "Provider Default" : "";
                edits.IsChecked = false;
            };
            UpdateProvider();
            model.Text = modelText;
            bool startAfterSave = false;
            Button save = null;
            save = Button(agent == null ? "Save Agent" : "Save Settings", async () =>
            {
                int dailyTokens = 0;
                if (!LocalAiProfiles.TryReadBudget(requests.Text, out int dailyRequests) ||
                    tokens.IsEnabled && !LocalAiProfiles.TryReadBudget(tokens.Text, out dailyTokens))
                    throw new InvalidOperationException("Enter a whole number from 0 to 100,000,000 for each daily limit.");
                await SaveAgent(agent?.Id, new JObject
                {
                    ["id"] = agent == null ? Guid.NewGuid().ToString("N") : agent.Id,
                    ["provider"] = (string)provider.SelectedItem,
                    ["nickname"] = string.IsNullOrWhiteSpace(nickname.Text) ? (string)provider.SelectedItem : nickname.Text.Trim(),
                    ["model"] = model.Text.Trim() == "Provider Default" ? "Default" : model.Text.Trim(), ["mode"] = mode.SelectedIndex == 0 ? "off" : "on-request",
                    ["allowEdits"] = edits.IsChecked == true, ["endpoint"] = endpoint.Text.Trim(), ["keyEnvironment"] = keyVariable.Text.Trim(),
                    ["dailyRequests"] = dailyRequests, ["dailyOutputTokens"] = dailyTokens
                });
                if (startAfterSave)
                {
                    startAfterSave = false;
                    save.Content = "Save Agent";
                    if (addAgentCard is Expander add) ((TextBlock)add.Header).Text = "Add Agent";
                    if (localAi == null) await StartLocalAi();
                }
            }, primary: true);
            if (agent == null)
            {
                configureNewAgent = () =>
                {
                    startAfterSave = true;
                    provider.SelectedItem = "Codex";
                    model.Text = "Provider Default";
                    nickname.Clear();
                    mode.SelectedIndex = 1;
                    save.Content = "Save and Start";
                    if (addAgentCard is Expander add) ((TextBlock)add.Header).Text = "Configure Agent";
                    provider.Focus();
                };
                AddRightActions(card, save);
            }
            else
            {
                var change = Button("Copy Model Change Request", () => CopyModelChange(agent, model.Text.Trim()));
                var remove = Button("Remove Agent", () => MessageBox.Show("Remove " + agent.Name + " from this workspace?", "Code Together",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes ?
                    SaveAgent(agent.Id, null) : Task.CompletedTask);
                AddRightActions(card, save, change, remove);
            }
        }

        private async Task SaveAgent(string id, JObject data)
        {
            if (!UsesLocalProfiles)
            {
                await ChangeAi(data == null ? "aiRemove" : "aiSave", data ?? new JObject { ["id"] = id });
                return;
            }
            if (data != null)
            {
                string nickname = (string)data["nickname"];
                string model = (string)data["model"];
                if (string.IsNullOrWhiteSpace(nickname) || nickname.Length > 64 || nickname.IndexOf('"') >= 0 ||
                    nickname.Any(char.IsControl) || nickname.Equals("AI", StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(model) || model.Length > 64 || model.IndexOf('"') >= 0 || model.Any(char.IsControl))
                    throw new InvalidOperationException("Enter a unique nickname and a model ID of up to 64 characters.");
                if ((string)data["provider"] == "Compatible API" &&
                    (!Uri.TryCreate((string)data["endpoint"], UriKind.Absolute, out Uri endpoint) || endpoint.UserInfo.Length > 0 ||
                    endpoint.Fragment.Length > 0 || endpoint.Scheme != "https" && !(endpoint.IsLoopback && endpoint.Scheme == "http") ||
                    !Regex.IsMatch((string)data["keyEnvironment"] ?? "", @"^(?:CODE_TOGETHER_AGENT_KEY_[A-Z0-9_]+)?$")))
                    throw new InvalidOperationException("Enter a valid compatible API endpoint and optional key variable.");
            }
            JArray profiles = ReadArrayPreference(LocalAiProfiles.Key);
            LocalAiProfiles.Save(profiles, id, data);
            SharedFiles.SetPreference(LocalAiProfiles.Key, profiles);
            if ((bool?)localAi?["unityProfiles"] == true)
            {
                string script = FindAiConnector(AiProject(), browse: false);
                if (script != null && await ChangeAi("aiSyncProfiles", new JObject { ["script"] = script, ["profiles"] = profiles }))
                    aiFeedback.Text = "Agent settings synced.";
                else if (script == null) aiFeedback.Text = "Settings saved. Locate the Code Together connector to apply them.";
                else aiFeedback.Text = "Settings saved. " + aiFeedback.Text;
            }
            else aiFeedback.Text = "Agent settings saved.";
            RenderAi();
        }

        private readonly ListBox aiChatLog = new ListBox { MinHeight = 85, MaxHeight = 180 };

        private StackPanel CreateAiComposer()
        {
            var panel = new StackPanel();
            var prompt = Field("AI Prompt", 4000);
            ConfigureComposer(prompt, true);
            prompt.ToolTip = "AI request. Enter to send, Shift+Enter for a new line.";
            var includeContext = new CheckBox { Content = "Include current script and annotations" };
            bool sending = false;
            async Task Send()
            {
                if (sending || !AiRequestAvailable || string.IsNullOrWhiteSpace(prompt.Text)) return;
                sending = true;
                try { await AskAi(null, prompt.Text, includeContext.IsChecked == true); prompt.Clear(); }
                finally { sending = false; }
            }
            var send = Button("Send", Send, primary: true);
            send.IsEnabled = false;
            prompt.TextChanged += (_, __) => send.IsEnabled = !string.IsNullOrWhiteSpace(prompt.Text);
            prompt.PreviewKeyDown += async (_, args) =>
            {
                if (args.Key != Key.Enter || (Keyboard.Modifiers & ModifierKeys.Shift) != 0) return;
                args.Handled = true;
                await Run(Send);
            };
            panel.Children.Add(prompt);
            panel.Children.Add(includeContext);
            AddRightActions(panel, send);
            var reply = Label("");
            reply.SetBinding(TextBlock.TextProperty, new Binding("Text") { Source = aiResponse });
            panel.Children.Add(reply);
            return panel;
        }

        private void BuildModelLibrary(StackPanel parent)
        {
            var provider = new ComboBox { ItemsSource = AiProviders, SelectedIndex = 0 };
            var id = Field("Model ID", 64);
            var label = Field("Display Name", 64);
            var list = new StackPanel();
            AddSettingsField(parent, "Provider", provider);
            AddSettingsField(parent, "Model ID", id);
            AddSettingsField(parent, "Display Name", label);
            AddRightActions(parent, Button("Add Model", () =>
            {
                string modelId = id.Text.Trim();
                if (modelId.Length == 0) throw new InvalidOperationException("Enter a model ID.");
                JArray entries = ReadArrayPreference(AiModelsKey);
                string selected = (string)provider.SelectedItem;
                JToken old = entries.FirstOrDefault(entry => (string)entry["provider"] == selected && (string)entry["id"] == modelId);
                old?.Remove();
                entries.Add(new JObject { ["provider"] = selected, ["id"] = modelId, ["label"] = label.Text.Trim() });
                SharedFiles.SetPreference(AiModelsKey, entries);
                Render();
                return Task.CompletedTask;
            }));
            loadOpenAiModels = Button("Load OpenAI Models", async () =>
            {
                var response = await AiOperation("aiModels");
                var models = response["models"] as JArray ?? new JArray();
                JArray entries = ReadArrayPreference(AiModelsKey);
                var known = new System.Collections.Generic.HashSet<string>(entries.Where(entry => (string)entry["provider"] == "ChatGPT").Select(entry => (string)entry["id"]));
                for (int i = 0; i < models.Count; i++)
                {
                    string modelId = (string)models[i];
                    if (!string.IsNullOrWhiteSpace(modelId) && known.Add(modelId))
                        entries.Add(new JObject { ["provider"] = "ChatGPT", ["id"] = modelId });
                }
                SharedFiles.SetPreference(AiModelsKey, entries);
                Render();
            });
            loadOpenAiModels.IsEnabled = false;
            AddRightActions(parent, loadOpenAiModels);
            parent.Children.Add(list);
            parent.Loaded += (_, __) => Render();
            void Render()
            {
                list.Children.Clear();
                JArray entries = ReadArrayPreference(AiModelsKey);
                for (int i = 0; i < entries.Count; i++)
                    list.Children.Add(Label((string)entries[i]["provider"] + " \u00b7 " + (string)entries[i]["id"]));
            }
        }

        private static JArray ReadArrayPreference(string key) => SharedFiles.Preference(key) as JArray ?? new JArray();

        private string AiProject()
        {
            Microsoft.VisualStudio.Shell.ThreadHelper.ThrowIfNotOnUIThread();
            RefreshRoot();
            return documents.Root;
        }

        private Task CopyAiSetup()
        {
            string project = AiProject() ?? "the solution I have open";
            Clipboard.SetText("Set up Code Together AI for my Visual Studio project at " + project +
                ". Ask which adapters I want to connect, and whether I want API chat, local chat, or a coding agent. Ask for providers, model IDs, nicknames, mode, and whether Codex may edit project files. " +
                "Use cli/agent-connector.mjs and help start or attach the workspace. Keep credentials out of chat and source control. Verify agent readiness without sending a model request. Ask before sharing the workspace with a session.");
            aiFeedback.Text = "Setup request copied. Paste it into ChatGPT Work with this project open.";
            return Task.CompletedTask;
        }

        private Task StartLocalAi()
        {
            string project = AiProject();
            if (!Directory.Exists(project)) throw new InvalidOperationException("Open a solution or select a local project folder first.");
            string script = FindAiConnector(project);
            return script == null ? Task.CompletedTask : ChangeAi("aiStart", new JObject
                { ["script"] = script, ["project"] = project, ["profiles"] = ReadArrayPreference(LocalAiProfiles.Key) });
        }

        private bool CanStopConnector => (bool?)localAi?["canStop"] == true || connectorState == "Running locally";

        private Task StopLocalAi() => ChangeAi("aiStopConnector",
            new JObject { ["script"] = FindAiConnector(AiProject(), browse: false) });

        private static string FindAiConnector(string project, bool browse = true)
        {
            if (SessionController.Instance.IsPreview) return null;
            string cli = Environment.GetEnvironmentVariable("CODE_TOGETHER_CLI_PATH");
            string script = string.IsNullOrWhiteSpace(cli) ? null : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(cli)), "agent-connector.mjs");
            if (!File.Exists(script))
            {
                for (var dir = string.IsNullOrEmpty(project) ? null : new DirectoryInfo(project); dir != null; dir = dir.Parent)
                {
                    string candidate = Path.Combine(dir.FullName, "code-together", "cli", "agent-connector.mjs");
                    if (File.Exists(candidate)) { script = candidate; break; }
                }
            }
            if (!File.Exists(script))
            {
                for (var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(SessionPanel).Assembly.Location)); dir != null; dir = dir.Parent)
                {
                    string candidate = Path.Combine(dir.FullName, "code-together", "cli", "agent-connector.mjs");
                    if (File.Exists(candidate)) { script = candidate; break; }
                }
            }
            if (!File.Exists(script))
            {
                if (!browse) return null;
                var picker = new Microsoft.Win32.OpenFileDialog { Title = "Locate agent-connector.mjs", Filter = "Code Together connector (agent-connector.mjs)|agent-connector.mjs" };
                if (picker.ShowDialog() != true) return null;
                script = picker.FileName;
            }
            return script;
        }

        private async Task CheckCodexSignIn()
        {
            string project = AiProject();
            if (!Directory.Exists(project)) throw new InvalidOperationException("Open a solution or select a local project folder first.");
            string script = FindAiConnector(project);
            if (script == null) return;
            string cli = Path.Combine(Path.GetDirectoryName(script), "code-together.mjs");
            if (!File.Exists(cli)) throw new FileNotFoundException("Locate the Code Together CLI next to agent-connector.mjs.");
            aiFeedback.Text = "Checking Codex sign-in...";
            var settings = new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("CODE_TOGETHER_NODE") ?? "node.exe",
                SharedFiles.Quote(cli) + " agent verify-codex " + SharedFiles.Quote(project))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
            };
            using (var process = System.Diagnostics.Process.Start(settings))
            {
                if (process == null) throw new InvalidOperationException("Could not start Node.js.");
                var text = process.StandardOutput.ReadToEndAsync();
                if (await Task.WhenAny(text, Task.Delay(12000)) != text)
                    throw new TimeoutException("The Codex sign-in check did not finish.");
                aiFeedback.Text = (string)JObject.Parse(await text)["message"] ?? "Check Codex sign-in from the terminal.";
            }
        }

        private Task<JToken> AiOperation(string operation, JObject options = null, int timeoutMilliseconds = 8000) =>
            session.Request(new JObject { ["op"] = operation, ["options"] = options }, timeoutMilliseconds);

        private async Task<bool> ChangeAi(string operation, JObject options = null)
        {
            if (aiBusy) return false;
            aiBusy = true;
            aiFeedback.Text = "Updating workspace...";
            RenderAi();
            try
            {
                if (!session.Ready)
                {
                    if (string.IsNullOrWhiteSpace(session.RuntimeFolder))
                        throw new InvalidOperationException("Locate Shared Perspective under Connection > Shared Perspective, then try again.");
                    session.Start();
                    for (int i = 0; i < 60 && !session.Ready; i++) await Task.Delay(100);
                    if (!session.Ready) throw new InvalidOperationException(session.Problem ?? "Shared Perspective is still starting. Try again shortly.");
                }
                var result = await AiOperation(operation, options);
                if (operation == "aiShare")
                {
                    if (localAi != null) localAi["sharing"] = (bool)result;
                    preferLocalAi = (bool)result;
                    aiFeedback.Text = (bool)result ? "Workspace shared with this session." : "Workspace sharing stopped.";
                }
                else
                {
                    SetLocalAi(result as JObject);
                    if (operation == "aiStart" || operation == "aiAttach" || operation == "aiAutoAttach" && localAi != null) preferLocalAi = true;
                    aiFeedback.Text = operation == "aiStopConnector" ? "Connector stopped." : "";
                }
                return true;
            }
            catch (Exception failure) { aiFeedback.Text = failure.Message; return false; }
            finally { aiBusy = false; RenderAi(); }
        }

        private async Task ResyncAi()
        {
            bool unity = (bool?)localAi?["unityProfiles"] == true;
            string script = unity ? FindAiConnector(AiProject(), browse: false) : null;
            if (await (script == null ? ChangeAi("aiResync", new JObject { ["profiles"] = ReadArrayPreference(LocalAiProfiles.Key) }) : ChangeAi("aiSyncProfiles",
                new JObject { ["script"] = script, ["profiles"] = ReadArrayPreference(LocalAiProfiles.Key) })))
            {
                if (session.Joined && session.SupportsSessionAi)
                    await session.Send(AiEvent, "server", new JObject { ["state"] = "list" });
                aiFeedback.Text = localAi == null ? "The saved workspace is still offline. Start a local workspace or join another." :
                    (bool?)localAi["sharing"] == true ? "Workspace refreshed for the session." : "Workspace refreshed.";
            }
        }

        private async Task RefreshAiReadiness()
        {
            if (aiClient != session.ClientId || !session.Joined && sharedAi != null)
            {
                aiClient = session.ClientId;
                sharedAi = null;
                sharedPrimary = null;
                pendingSharedReply?.TrySetException(new InvalidOperationException("The current session changed."));
                nextAiCheck = DateTime.MinValue;
                RenderAi();
            }
            if (aiBusy || DateTime.UtcNow < nextAiCheck) return;
            nextAiCheck = DateTime.UtcNow.AddSeconds(5);
            if (!session.Ready)
            {
                SetLocalAi(null);
                RenderAi();
                return;
            }
            aiBusy = true;
            try
            {
                if (session.Joined && session.SupportsSessionAi)
                    await session.Send(AiEvent, "server", new JObject { ["state"] = "list", ["refresh"] = true });
                string project = AiProject();
                string script = FindAiConnector(project, browse: false);
                var options = new JObject { ["project"] = project, ["script"] = script, ["profiles"] = ReadArrayPreference(LocalAiProfiles.Key) };
                SetLocalAi(await AiOperation("aiStatus", options) as JObject);
                string discoveryProject = project ?? "";
                if (script != null && discoveryProject != lastDiscoveryProject)
                {
                    lastDiscoveryProject = discoveryProject;
                    if (localAi == null && connectorState == "Disconnected")
                        SetLocalAi(await AiOperation("aiAutoAttach", options) as JObject);
                }
            }
            catch (Exception)
            {
                if (!session.Ready) SetLocalAi(null);
            }
            finally { aiBusy = false; RenderAi(); }
        }

        private void SetLocalAi(JObject workspace)
        {
            connectorState = (string)workspace?["connectorState"] ?? "Disconnected";
            localAi = (bool?)workspace?["connected"] == true ? workspace : null;
        }

        private void ReceiveAi(JObject message)
        {
            if (!session.Joined || (string)message["type"] != AiEvent ||
                ((int?)message["sourceClientId"] ?? 0) != 0 || ((int?)message["sourceUserId"] ?? 0) != 0 ||
                !(message["data"] is JObject data)) return;
            string state = (string)data["state"];
            if (state == "workspace")
            {
                var workspace = data["workspace"] as JObject;
                if ((bool?)workspace?["connected"] != true)
                    pendingSharedReply?.TrySetException(new InvalidOperationException("The host stopped sharing the workspace."));
                sharedAi = (bool?)workspace?["connected"] == true ? workspace : null;
                RenderAi();
            }
            else if (pendingSharedReply != null && (string)data["request"] == pendingSharedRequest)
            {
                if (state == "reply") pendingSharedReply.TrySetResult((string)data["reply"] ?? "");
                else if (state == "error") pendingSharedReply.TrySetException(new InvalidOperationException((string)data["reason"] ?? "The shared request failed."));
            }
        }

        private JToken renderedAgents;
        private bool renderedEditable;
        private string renderedPrimary;
        private JArray VisibleAiAgents()
        {
            var connected = CurrentAi?["agents"] as JArray;
            if (!UsesLocalProfiles) return connected;
            return LocalAiProfiles.Display(ReadArrayPreference(LocalAiProfiles.Key), connected);
        }

        private void RenderAi()
        {
            JObject workspace = CurrentAi;
            var entries = VisibleAiAgents();
            string selected = UsesSharedAi ? sharedPrimary : localPrimary;
            var available = entries?.OfType<JObject>().Select(row => new AiAgent(row)).ToArray() ?? Array.Empty<AiAgent>();
            bool wasReady = AiRequestAvailable;
            primaryAi = available.FirstOrDefault(agent => agent.Id == selected) ?? available.FirstOrDefault(agent => agent.Ready) ?? available.FirstOrDefault();
            if (wasReady != AiRequestAvailable) documents.UpdateEditorAi();
            aiStatus.Text = workspace == null
                ? !session.Joined ? "Connector: " + connectorState :
                    session.SupportsSessionAi ? "Ask the session host to turn on Share Workspace with Session."
                    : "This host has no session AI support. Restart the session on an updated host."
                : (string)workspace["name"] + (UsesSharedAi ? " \u00b7 Shared by the session host" : "");
            aiStatus.Visibility = string.IsNullOrEmpty(aiStatus.Text) ? Visibility.Collapsed : Visibility.Visible;
            attachedApps.Text = !UsesSharedAi && workspace?["applications"] is JArray apps && apps.Count > 0 ? "Attached Apps\n" + string.Join(", ",
                apps.Select(app => ((string)app["label"] ?? (string)app["id"]) + ((bool?)app["active"] == true ? " (online)" : " (offline)"))) : "";
            attachedApps.Visibility = string.IsNullOrEmpty(attachedApps.Text) ? Visibility.Collapsed : Visibility.Visible;
            bool canStart = localAi == null;
            bool canStop = CanStopConnector;
            joinAi.IsEnabled = !aiBusy && canStart;
            joinAi.Visibility = canStart ? Visibility.Visible : Visibility.Collapsed;
            connectorAction.Content = canStop ? "Stop Connector" : "Start Local Workspace";
            connectorAction.IsEnabled = !aiBusy;
            connectorAction.Visibility = canStart || canStop ? Visibility.Visible : Visibility.Collapsed;
            disconnectAi.IsEnabled = !aiBusy && (localAi != null || connectorState == "Offline");
            disconnectAi.Visibility = localAi != null ? Visibility.Visible : Visibility.Collapsed;
            resyncAi.IsEnabled = !aiBusy && (localAi != null || connectorState == "Offline");
            resyncAi.Visibility = localAi != null ? Visibility.Visible : Visibility.Collapsed;
            keyCard.Visibility = (bool?)localAi?["editable"] == true && !UsesSharedAi ? Visibility.Visible : Visibility.Collapsed;
            addAgentCard.Visibility = CanEditAi ? Visibility.Visible : Visibility.Collapsed;
            addAgentCard.IsEnabled = CanEditAi && !aiBusy;
            keyCard.IsEnabled = loadOpenAiModels.IsEnabled = (bool?)localAi?["editable"] == true && !UsesSharedAi && !aiBusy;
            bool hosting = session.Joined && session.State["server"]?["sessionId"] is JValue sessionId &&
                JToken.DeepEquals(sessionId, session.Settings["activeHost"]?["sessionId"]);
            shareAi.Visibility = hosting && localAi != null ? Visibility.Visible : Visibility.Collapsed;
            shareAi.IsChecked = (bool?)localAi?["sharing"] == true;
            shareAi.IsEnabled = !aiBusy;
            useLocalAi.Visibility = localAi != null && sharedAi != null && shareAi.IsChecked != true ? Visibility.Visible : Visibility.Collapsed;
            useLocalAi.IsChecked = !UsesSharedAi;
            agentRows.IsEnabled = !aiBusy;
            if (!JToken.DeepEquals(renderedAgents, entries) || renderedEditable != CanEditAi || renderedPrimary != primaryAi?.Id || agentRows.Children.Count == 0)
            {
                renderedAgents = entries;
                renderedEditable = CanEditAi;
                renderedPrimary = primaryAi?.Id;
                agentRows.Children.Clear();
                if (available.Length == 0) agentRows.Children.Add(MutedNote("No agents added."));
                for (int i = 0; i < available.Length; i++) AddAgentRow(available[i]);
            }
            RenderFooter();
        }

        private void AddAgentRow(AiAgent agent)
        {
            var card = new StackPanel();
            var row = Frame(card, "CtChip");
            row.Padding = new Thickness(7, 3, 7, 3);
            agentRows.Children.Add(row);
            bool isPrimary = agent.Id == primaryAi?.Id;
            var primary = Button(agent.Name + " \u00b7 " + agent.Provider + " \u00b7 " +
                (agent.Off ? "Off" : agent.Ready ? "Ready" : "Needs setup") + (isPrimary ? " \u00b7 Primary" : ""), () =>
            {
                if (UsesSharedAi) sharedPrimary = agent.Id;
                else localPrimary = agent.Id;
                RenderAi();
                return Task.CompletedTask;
            }, isPrimary);
            primary.HorizontalAlignment = HorizontalAlignment.Stretch;
            primary.HorizontalContentAlignment = HorizontalAlignment.Left;
            var header = new DockPanel();
            if (CanEditAi)
            {
                var mode = Button(agent.Off ? "Start" : "Stop", async () =>
                {
                    var data = (JObject)agent.Data.DeepClone();
                    data["mode"] = agent.Off ? "on-request" : "off";
                    await SaveAgent(agent.Id, data);
                    if (agent.Off && localAi == null && session.Ready)
                    {
                        string project = AiProject();
                        string script = FindAiConnector(project, browse: false);
                        if (script == null) return;
                        if (await ChangeAi("aiAutoAttach", new JObject { ["script"] = script, ["project"] = project }) && localAi != null)
                        {
                            if ((bool?)localAi["unityProfiles"] == true) await ResyncAi();
                        }
                        else if (Directory.Exists(project)) await StartLocalAi();
                    }
                });
                DockPanel.SetDock(mode, Dock.Right);
                header.Children.Add(mode);
            }
            header.Children.Add(primary);
            card.Children.Add(header);
            if (CanEditAi) BuildAgentSettings(AiFoldout(card, "Settings", out _), agent);
        }

        private Task SendAiCommand(string command)
        {
            var match = Regex.Match(command, "^/(?:\"([^\"]+)\"|([^ ]+))\\s+(.+)$", RegexOptions.Singleline);
            if (!match.Success) throw new InvalidOperationException("Use /AI followed by a prompt or / followed by the agent nickname and prompt.");
            string nickname = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            return AskAi(nickname.Equals("AI", StringComparison.OrdinalIgnoreCase) ? null : nickname, match.Groups[3].Value.Trim().Trim('"'));
        }

        private async Task AskAi(string nickname, string prompt, bool includeContext = false)
        {
            bool shared = UsesSharedAi || session.Joined && (bool?)localAi?["sharing"] == true;
            var agent = nickname == null ? primaryAi : VisibleAiAgents()?.OfType<JObject>().Select(item => new AiAgent(item))
                .FirstOrDefault(item => string.Equals(item.Name, nickname, StringComparison.OrdinalIgnoreCase));
            if (agent?.Ready != true) throw new InvalidOperationException("Choose a ready agent from this workspace.");
            if (aiAsking) throw new InvalidOperationException("An AI request is already running.");
            int limit = shared ? 3500 : 4000;
            prompt = prompt.Trim();
            if (prompt.Length == 0 || prompt.Length > limit) throw new InvalidOperationException("Enter a request of up to " + limit + " characters.");
            if (includeContext)
            {
                string context = documents.AiContext();
                const string header = "\n\nEditor context:\n";
                int remaining = limit - prompt.Length - header.Length;
                if (!string.IsNullOrEmpty(context) && remaining > 0) prompt += header + context.Substring(0, Math.Min(context.Length, remaining));
            }
            aiAsking = true;
            try
            {
                string reply;
                if (shared)
                {
                    pendingSharedRequest = Guid.NewGuid().ToString("N");
                    pendingSharedReply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var data = new JObject { ["state"] = "ask", ["agent"] = agent.Id, ["prompt"] = prompt, ["request"] = pendingSharedRequest };
                    await session.Send(AiEvent, "server", data);
                    using (var timeout = new System.Threading.CancellationTokenSource())
                    {
                        if (await Task.WhenAny(pendingSharedReply.Task, Task.Delay(255000, timeout.Token)) != pendingSharedReply.Task)
                            throw new TimeoutException("The session host did not reply.");
                        timeout.Cancel();
                    }
                    reply = await pendingSharedReply.Task;
                }
                else reply = (string)(await AiOperation("aiAsk", new JObject { ["agent"] = agent.Id, ["prompt"] = prompt }, 255000))["reply"];
                aiResponse.Text = reply ?? "";
                if (!string.IsNullOrWhiteSpace(reply)) session.AddChat(agent.Name, reply);
            }
            finally { pendingSharedReply = null; pendingSharedRequest = null; aiAsking = false; }
        }

        private sealed class SavedAiModel
        {
            public string Id { get; }
            public string Label { get; }
            internal SavedAiModel(string id, string label) { Id = id; Label = string.IsNullOrWhiteSpace(label) ? id : label; }
        }

        private sealed class AiAgent
        {
            internal readonly JObject Data;
            internal AiAgent(JObject data) { Data = data; }
            internal string Id => (string)Data["id"];
            internal string Name => (string)Data["nickname"];
            internal string Model => (string)Data["model"];
            internal string Provider => (string)Data["provider"];
            internal bool Off => (string)Data["mode"] == "off";
            internal bool Ready => !Off && (bool?)Data["ready"] == true;
            internal bool AllowEdits => (bool?)Data["allowEdits"] == true;
        }
    }
}
