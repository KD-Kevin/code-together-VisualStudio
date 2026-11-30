using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Differencing;
using Microsoft.VisualStudio.Utilities;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class SessionPanel
    {
        private async Task InspectScripts(int client, string developer)
        {
            uint scope = documents.Scope;
            string root = documents.Root;
            var response = await documents.Inspect(client);
            var layout = new DockPanel { Margin = new Thickness(12) };
            layout.SetResourceReference(Panel.BackgroundProperty, "CtSurface");
            layout.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "CtText");
            var controls = new StackPanel();
            DockPanel.SetDock(controls, Dock.Top);
            layout.Children.Add(controls);
            var list = new ComboBox { MinWidth = 200 };
            var status = MutedNote("");
            var view = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
            layout.Children.Add(view);
            IWpfDifferenceViewer comparison = null;
            bool closed = false;
            var previous = Button("Previous Change", () => { comparison?.ScrollToPreviousChange(false); return Task.CompletedTask; });
            var next = Button("Next Change", () => { comparison?.ScrollToNextChange(false); return Task.CompletedTask; });
            previous.IsEnabled = next.IsEnabled = false;
            controls.Children.Add(status);
            AddField(controls, "Changed Script", list);
            if (response["scripts"] is JArray scripts)
            {
                for (int i = 0; i < scripts.Count && i < ScriptChanges.MaxFiles; i++)
                {
                    if (!(scripts[i] is JObject script)) continue;
                    string path = (string)script["path"], change = (string)script["change"];
                    if (ScriptChanges.IsScript(path) && (change == "New" || change == "Modified" || change == "Unsaved"))
                        list.Items.Add(new ComboBoxItem { Content = change + " · " + path, Tag = path });
                }
            }

            var compare = Button("Compare", async () =>
            {
                if (!(list.SelectedItem is ComboBoxItem item) || !(item.Tag is string path)) return;
                status.Text = "Requesting " + path + "…";
                try
                {
                    if (scope != documents.Scope || root != documents.Root) throw new InvalidOperationException("Your shared project changed.");
                    var selected = await documents.Inspect(client, path);
                    if (closed) return;
                    string remoteText = (string)selected["text"];
                    if ((string)selected["path"] != path || remoteText == null || remoteText.Length > ScriptChanges.MaxText)
                        throw new InvalidOperationException("The teammate returned an invalid script.");

                    string local = documents.LocalInspectionText(root, path);
                    var buffers = ComponentModel.GetService<ITextBufferFactoryService>();
                    var contentType = ComponentModel.GetService<IFileExtensionRegistryService>().GetContentTypeForExtension(Path.GetExtension(path)) ?? buffers.TextContentType;
                    var difference = ComponentModel.GetService<IDifferenceBufferFactoryService>().CreateDifferenceBuffer(
                        buffers.CreateTextBuffer(local ?? "", contentType), buffers.CreateTextBuffer(remoteText, contentType),
                        new StringDifferenceOptions { DifferenceType = StringDifferenceTypes.Line | StringDifferenceTypes.Word },
                        disableEditing: true, wrapLeftBuffer: true, wrapRightBuffer: true);
                    comparison?.Close();
                    comparison = ComponentModel.GetService<IWpfDifferenceViewerFactoryService>().CreateDifferenceView(difference, null);
                    comparison.ViewMode = DifferenceViewMode.SideBySide;
                    view.Content = comparison.VisualElement;
                    previous.IsEnabled = next.IsEnabled = local != remoteText;
                    status.Text = local == null ? "Showing the teammate's script against an empty local pane." : local == remoteText
                        ? "The two versions are identical." : "My Workspace on the left · " + (developer ?? "Teammate") + " on the right";
                }
                catch (Exception failure) when (failure is IOException || failure is InvalidOperationException || failure is TimeoutException)
                {
                    status.Text = failure.Message;
                }
            });
            compare.IsEnabled = list.Items.Count != 0;
            if (list.Items.Count == 0) status.Text = "No new, modified, or unsaved scripts are available.";
            else list.SelectedIndex = 0;
            controls.Children.Add(Actions(compare, previous, next));
            var dialog = new Microsoft.VisualStudio.PlatformUI.DialogWindow { Title = "Inspect Scripts · " + developer,
                Width = 940, Height = 560, MinWidth = 460, MinHeight = 330, Content = layout };
            dialog.Resources.MergedDictionaries.Add(Resources);
            void CheckAccess()
            {
                if (scope != documents.Scope || !documents.Allowed("read", scope) || !documents.IsPresent(client)) dialog.Close();
            }
            documents.Updated += CheckAccess;
            try { dialog.ShowModal(); }
            finally { closed = true; documents.Updated -= CheckAccess; comparison?.Close(); }
        }
    }
}
