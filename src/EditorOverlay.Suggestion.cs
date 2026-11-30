using System;
using System.ComponentModel.Composition;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Formatting;
using Microsoft.VisualStudio.Utilities;

namespace CodeTogether.VisualStudio
{
    [Export(typeof(ILineTransformSourceProvider))]
    [ContentType("text")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    [Name("Code Together inline suggestion space")]
    internal sealed class SuggestionLineTransformProvider : ILineTransformSourceProvider
    {
        public ILineTransformSource Create(IWpfTextView view) => new SuggestionLineTransform(view);

        private sealed class SuggestionLineTransform : ILineTransformSource
        {
            private readonly IWpfTextView view;
            internal SuggestionLineTransform(IWpfTextView view) { this.view = view; }

            public LineTransform GetLineTransform(ITextViewLine line, double yPosition, ViewRelativePosition placement) =>
                view.Properties.TryGetProperty(typeof(EditorOverlay), out EditorOverlay editor) ?
                    new LineTransform(0, editor.SuggestionSpace(line.Start.Position), 1) : new LineTransform(0, 0, 1);
        }
    }

    internal sealed partial class EditorOverlay
    {
        private Border suggestionFrame;
        private IWpfTextViewHost suggestionEditor;
        private int suggestionLineStart = -1;
        private double suggestionHeight;
        private bool suggestionLayoutPending;

        internal double SuggestionSpace(int start) => start == suggestionLineStart ? suggestionHeight : 0;

        private void OpenSuggestion(Point cursor)
        {
            if (!IsRemote || !collaboration.CanSuggest(version) || version.Revision != Revision) return;
            if (suggestionEditor != null)
            {
                suggestionEditor.TextView.VisualElement.Focus();
                return;
            }
            var line = View.TextViewLines?.GetTextViewLineContainingYCoordinate(cursor.Y + View.ViewportTop);
            if (line == null) return;
            var selection = View.Selection.StreamSelectionSpan.SnapshotSpan;
            int offset = line.GetBufferPositionFromXCoordinate(cursor.X + View.ViewportLeft, true)?.Position ?? line.End.Position;
            bool replace = selection.Length > 0 && offset >= selection.Start.Position && offset <= selection.End.Position;
            int start = replace ? selection.Start.Position : offset, length = replace ? selection.Length : 0;
            suggestionLineStart = (replace ? View.TextViewLines.GetTextViewLineContainingBufferPosition(selection.Start) : line)?.Start.Position ?? line.Start.Position;

            var components = (IComponentModel)ServiceProvider.GlobalProvider.GetService(typeof(SComponentModel));
            var editor = ScriptCodeEditor.Create(components, version.Path, "", editable: true);
            var input = editor.TextView;
            suggestionEditor = editor;
            var draft = input.TextBuffer;
            System.Windows.Automation.AutomationProperties.SetName(input.VisualElement, "Inline suggestion code");

            void ResizeDraft() => editor.HostControl.Height = Math.Min(draft.CurrentSnapshot.LineCount, 10) * Math.Max(17, input.LineHeight) + 6;
            ResizeDraft();
            suggestionFrame = BuildSuggestionFrame(editor.HostControl, collaboration.LocalSuggestionTitle, out var name, out var status, out var send, out var cancel);

            SessionPanel.ApplyPalette(suggestionFrame.Resources);

            async System.Threading.Tasks.Task Submit()
            {
                if (!send.IsEnabled) return;
                send.IsEnabled = false;
                input.Options.SetOptionValue(DefaultTextViewOptions.ViewProhibitUserInputId, true);
                name.IsReadOnly = true;
                try
                {
                    await collaboration.Propose(version, start, length, draft.CurrentSnapshot.GetText(), false, name.Text);
                    if (suggestionEditor == editor) CloseSuggestion(restoreFocus: true);
                }
                catch (ScriptAccessException error)
                {
                    MessageBox.Show(error.Help, "Script Collaboration", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception error)
                {
                    if (suggestionEditor != editor) return;
                    status.Text = error.Message;
                    status.Visibility = Visibility.Visible;
                }
                finally
                {
                    if (suggestionEditor == editor)
                    {
                        input.Options.SetOptionValue(DefaultTextViewOptions.ViewProhibitUserInputId, false);
                        name.IsReadOnly = false;
                        send.IsEnabled = draft.CurrentSnapshot.Length > 0;
                        MeasureSuggestion();
                    }
                }
            }

            send.Click += async (_, __) => await Submit();
            cancel.Click += (_, __) => CloseSuggestion(restoreFocus: true);
            draft.Changed += (_, __) =>
            {
                send.IsEnabled = !name.IsReadOnly && draft.CurrentSnapshot.Length > 0;
                ResizeDraft();
                MeasureSuggestion();
            };
            suggestionFrame.PreviewKeyDown += async (_, args) =>
            {
                if (args.Key == Key.Escape || input.VisualElement.IsKeyboardFocusWithin &&
                    (args.Key == Key.Back || args.Key == Key.Delete) && draft.CurrentSnapshot.Length == 0 && !name.IsReadOnly)
                {
                    args.Handled = true;
                    CloseSuggestion(restoreFocus: true);
                }
                else if (args.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    args.Handled = true;
                    await Submit();
                }
            };
            layer.AddAdornment(AdornmentPositioningBehavior.OwnerControlled, null, suggestionFrame, suggestionFrame, null);
            MeasureSuggestion();
            PlaceSuggestion();
            input.VisualElement.Focus();
        }

        internal static Border BuildSuggestionFrame(FrameworkElement code, string defaultTitle, out TextBox name, out TextBlock status, out Button send, out Button cancel)
        {
            name = new TextBox { Text = defaultTitle,
                MaxLength = EditorCollaboration.SuggestionTitleLimit, Margin = new Thickness(0, 2, 0, 4), ToolTip = "Brief description of the proposed change" };
            System.Windows.Automation.AutomationProperties.SetName(name, "Suggestion name");
            status = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            status.SetResourceReference(TextBlock.ForegroundProperty, "CtText");
            send = new Button { Content = "Send", Padding = new Thickness(7, 2, 7, 2), MinHeight = 24, IsEnabled = false, ToolTip = "Send suggestion (Ctrl+Enter)" };
            cancel = new Button { Content = "Close", Padding = new Thickness(7, 2, 7, 2), MinHeight = 24, Margin = new Thickness(4, 0, 0, 0), ToolTip = "Discard suggestion (Esc)" };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 2, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            actions.Children.Add(send);
            actions.Children.Add(cancel);
            var row = new DockPanel();
            DockPanel.SetDock(actions, Dock.Right);
            row.Children.Add(actions);
            row.Children.Add(code);
            var panel = new StackPanel();
            var nameRow = new DockPanel();
            var nameLabel = new TextBlock { Text = "Suggestion name", Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            nameLabel.SetResourceReference(TextBlock.ForegroundProperty, "CtMuted");
            DockPanel.SetDock(nameLabel, Dock.Left);
            nameRow.Children.Add(nameLabel);
            nameRow.Children.Add(name);
            panel.Children.Add(nameRow);
            panel.Children.Add(row);
            panel.Children.Add(status);
            var frame = new Border { Child = panel, BorderThickness = new Thickness(2, 1, 1, 1), Padding = new Thickness(5, 2, 5, 2) };
            frame.Resources.MergedDictionaries.Add(SessionPanel.PanelStyles.Value);
            frame.SetResourceReference(Border.BackgroundProperty, "CtPresence");
            frame.SetResourceReference(Border.BorderBrushProperty, "CtFocus");
            return frame;
        }

        private void MeasureSuggestion()
        {
            if (suggestionFrame == null) return;
            double width = Math.Max(1, View.ViewportWidth - 14);
            if (Math.Abs(suggestionFrame.Width - width) > 0.5 || double.IsNaN(suggestionFrame.Width)) suggestionFrame.Width = width;
            suggestionFrame.Measure(new Size(width, double.PositiveInfinity));
            double height = Math.Ceiling(suggestionFrame.DesiredSize.Height) + 4;
            if (Math.Abs(suggestionHeight - height) < 1) return;
            suggestionHeight = height;
            QueueSuggestionLayout();
        }

        private void PlaceSuggestion()
        {
            if (suggestionFrame == null || View.TextViewLines == null) return;
            if (!collaboration.CanSuggest(version) || version.Revision != Revision) { CloseSuggestion(); return; }
            var line = View.TextViewLines.GetTextViewLineContainingBufferPosition(new SnapshotPoint(View.TextSnapshot, suggestionLineStart));
            if (line == null) { suggestionFrame.Visibility = Visibility.Hidden; return; }
            if (line.Start.Position != suggestionLineStart)
            {
                suggestionLineStart = line.Start.Position;
                QueueSuggestionLayout();
            }
            suggestionFrame.Visibility = Visibility.Visible;
            Canvas.SetLeft(suggestionFrame, View.ViewportLeft + 7);
            Canvas.SetTop(suggestionFrame, line.TextBottom + 2);
            MeasureSuggestion();
        }

        private void CloseSuggestion(bool restoreFocus = false)
        {
            if (suggestionFrame == null) return;
            layer.RemoveAdornment(suggestionFrame);
            suggestionFrame = null;
            suggestionEditor.Close();
            suggestionEditor = null;
            suggestionLineStart = -1;
            suggestionHeight = 0;
            if (View.IsClosed) return;
            QueueSuggestionLayout();
            if (restoreFocus) View.VisualElement.Focus();
        }

        private void QueueSuggestionLayout()
        {
            if (suggestionLayoutPending) return;
            suggestionLayoutPending = true;
            View.VisualElement.Dispatcher.BeginInvoke(new Action(() =>
            {
                suggestionLayoutPending = false;
                if (View.IsClosed) return;
                var lines = View.TextViewLines;
                if (lines == null || lines.Count == 0) return;
                var top = lines.FirstVisibleLine;
                View.DisplayTextLineContainingBufferPosition(top.Start, top.Top - View.ViewportTop, ViewRelativePosition.Top);
            }), DispatcherPriority.Background);
        }
    }
}
