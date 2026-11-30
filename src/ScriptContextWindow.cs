using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;

namespace CodeTogether.VisualStudio
{
    [Guid("5D0B4B52-A350-4E09-AB38-FAD495ED93F1")]
    public sealed class ScriptContextWindow : ToolWindowPane
    {
        private readonly EditorCollaboration collaboration = EditorCollaboration.Instance;
        private readonly DockPanel layout = new DockPanel();
        private readonly ContentControl editor = new ContentControl();
        private readonly TextBlock status = new TextBlock { Margin = new Thickness(8, 3, 8, 3), TextWrapping = TextWrapping.Wrap };
        private readonly Button send = new Button { Content = "Send Edits", Margin = new Thickness(4), Padding = new Thickness(8, 3, 8, 3) };
        private readonly Button discard = new Button { Content = "Discard Draft", Margin = new Thickness(4), Padding = new Thickness(8, 3, 8, 3) };
        private IWpfTextViewHost host;
        private ITextBuffer buffer;
        private IReadOnlyRegion readOnly;
        private RemoteDocument version;
        private string baseline;
        private bool sending, retryRequired;
        private readonly DispatcherTimer liveEdits = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };

        public ScriptContextWindow()
        {
            Caption = "Script Context";
            layout.Resources.MergedDictionaries.Add(SessionPanel.PanelStyles.Value);
            ApplyTheme();
            layout.SetResourceReference(Panel.BackgroundProperty, "CtSurface");
            status.SetResourceReference(TextBlock.ForegroundProperty, "CtText");
            var header = new ConnectionActionRow();
            var actions = new RightAlignedWrapPanel();
            actions.Children.Add(send);
            actions.Children.Add(discard);
            header.Children.Add(status);
            header.Children.Add(actions);
            DockPanel.SetDock(header, Dock.Top);
            layout.Children.Add(header);
            layout.Children.Add(editor);
            editor.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            editor.VerticalContentAlignment = VerticalAlignment.Stretch;
            layout.PreviewKeyDown += (_, args) =>
            {
                if (args.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
                {
                    args.Handled = true;
                    status.Text = "The script owner can save it from their editor.";
                }
            };
            send.Click += Send;
            liveEdits.Tick += async (_, __) =>
            {
                liveEdits.Stop();
                if (!retryRequired) await SendDraft();
            };
            discard.Click += (_, __) =>
            {
                if (HasDraft && MessageBox.Show("Discard your unsent edits?", "Code Together", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                {
                    SetReadOnly(false);
                    buffer.Replace(new Span(0, buffer.CurrentSnapshot.Length), baseline);
                    retryRequired = false;
                    liveEdits.Stop();
                    Refresh();
                }
            };
            layout.Loaded += (_, __) =>
            {
                collaboration.Updated -= Refresh;
                collaboration.Updated += Refresh;
                Microsoft.VisualStudio.PlatformUI.VSColorTheme.ThemeChanged += ThemeChanged;
                ApplyTheme();
                Refresh();
            };
            layout.Unloaded += (_, __) =>
            {
                collaboration.Updated -= Refresh;
                liveEdits.Stop();
                Microsoft.VisualStudio.PlatformUI.VSColorTheme.ThemeChanged -= ThemeChanged;
            };
            Content = layout;
        }

        private bool HasDraft => buffer != null && buffer.CurrentSnapshot.Version.VersionNumber != baselineVersion;
        private int baselineVersion;

        public override void OnToolWindowCreated()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            base.OnToolWindowCreated();
            if (Frame is IVsWindowFrame frame) frame.SetProperty((int)__VSFPROPID.VSFPROPID_FrameMode, (int)VSFRAMEMODE.VSFM_MdiChild);
        }

        internal void Show(RemoteDocument next)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            CheckAccess();
            if (!collaboration.CanRead(next) || !collaboration.IsPresent(next.Source))
                throw new InvalidOperationException("Read access to this script is unavailable.");
            if (next == version) return;
            if (sending || HasDraft) throw new InvalidOperationException("Send or discard your draft before switching script contexts.");
            CloseEditor();
            var components = (IComponentModel)ServiceProvider.GlobalProvider.GetService(typeof(SComponentModel));
            var buffers = components.GetService<ITextBufferFactoryService>();
            var factory = components.GetService<ITextEditorFactoryService>();
            var extensions = components.GetService<IFileExtensionRegistryService>();
            IContentType contentType = extensions.GetContentTypeForExtension(Path.GetExtension(next.Path)) ?? buffers.TextContentType;
            baseline = next.Text;
            buffer = buffers.CreateTextBuffer(baseline, contentType);
            baselineVersion = buffer.CurrentSnapshot.Version.VersionNumber;
            buffer.Properties.AddProperty(typeof(RemoteDocument), next);
            var roles = factory.CreateTextViewRoleSet(PredefinedTextViewRoles.Document, PredefinedTextViewRoles.Interactive, PredefinedTextViewRoles.Zoomable, PredefinedTextViewRoles.Editable);
            host = factory.CreateTextViewHost(factory.CreateTextView(buffer, roles), false);
            editor.Content = host.HostControl;
            buffer.Changed += BufferChanged;
            version = next;
            retryRequired = false;
            Caption = Path.GetFileName(next.Path) + " · " + collaboration.Participant(next.Source);
            Refresh();
        }

        internal void FocusEditor() => host?.TextView.VisualElement.Focus();

        internal void CheckAccess()
        {
            if (version != null && (!collaboration.CanRead(version) || !collaboration.IsPresent(version.Source))) CloseEditor();
        }

        private void BufferChanged(object sender, TextContentChangedEventArgs args)
        {
            if (args.After.Length == baseline.Length && args.After.GetText() == baseline) baselineVersion = args.After.Version.VersionNumber;
            UpdateButtons();
            ScheduleLiveEdit();
        }

        private void Refresh()
        {
            CheckAccess();
            bool canWrite = collaboration.CanEdit(version);
            SetReadOnly(!canWrite);
            if (!canWrite) liveEdits.Stop();
            if (!canWrite || !retryRequired) status.Text = version == null ? "This script context is unavailable." : canWrite
                ? "Live Coding is on. Changes are sent as you type."
                : collaboration.RemoteLocked(version) ? "The owner locked this script." : "Live Coding is disabled by script or session permissions.";
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            send.Visibility = discard.Visibility = version != null ? Visibility.Visible : Visibility.Collapsed;
            send.IsEnabled = HasDraft && !sending && collaboration.CanEdit(version);
            discard.IsEnabled = HasDraft && !sending;
        }

        private void SetReadOnly(bool value)
        {
            if (buffer == null || value == (readOnly != null)) return;
            using (var regions = buffer.CreateReadOnlyRegionEdit())
            {
                if (value) readOnly = regions.CreateReadOnlyRegion(new Span(0, buffer.CurrentSnapshot.Length), SpanTrackingMode.EdgeInclusive, EdgeInsertionMode.Deny);
                else
                {
                    regions.RemoveReadOnlyRegion(readOnly);
                    readOnly = null;
                }
                regions.Apply();
            }
        }

        private void ScheduleLiveEdit()
        {
            liveEdits.Stop();
            if (!retryRequired && !sending && HasDraft && collaboration.CanEdit(version)) liveEdits.Start();
        }

        private async void Send(object sender, RoutedEventArgs args) => await SendDraft();

        private async Task SendDraft()
        {
            if (sending || !HasDraft || !collaboration.CanEdit(version)) return;
            var target = version;
            var snapshot = buffer.CurrentSnapshot;
            string draft = snapshot.GetText(), problem = null;
            sending = true;
            liveEdits.Stop();
            UpdateButtons();
            try
            {
                await collaboration.SendDraft(version, baseline, draft);
                if (version != target) return;
                baseline = draft;
                var current = buffer.CurrentSnapshot;
                baselineVersion = current.Length == baseline.Length && current.GetText() == baseline ? current.Version.VersionNumber : snapshot.Version.VersionNumber;
            }
            catch (Exception error) when (error is InvalidOperationException || error is TimeoutException || error is IOException)
            { problem = error.Message; }
            finally
            {
                sending = false;
                retryRequired = version == target && problem != null;
                Refresh();
                if (retryRequired) status.Text = problem;
                ScheduleLiveEdit();
            }
        }

        protected override void OnClose()
        {
            CloseEditor();
            base.OnClose();
        }

        private void CloseEditor()
        {
            liveEdits.Stop();
            retryRequired = false;
            if (host == null) return;
            var previous = host;
            host = null;
            buffer.Changed -= BufferChanged;
            buffer = null;
            readOnly = null;
            version = null;
            editor.Content = null;
            previous.Close();
        }

        private void ThemeChanged(Microsoft.VisualStudio.PlatformUI.ThemeChangedEventArgs args) => layout.Dispatcher.BeginInvoke(new Action(ApplyTheme));
        private void ApplyTheme() => SessionPanel.ApplyPalette(layout.Resources);
    }
}
