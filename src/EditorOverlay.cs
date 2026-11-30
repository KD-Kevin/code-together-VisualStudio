using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Formatting;
using Microsoft.VisualStudio.Utilities;

namespace CodeTogether.VisualStudio
{
    [Export(typeof(IWpfTextViewCreationListener))]
    [ContentType("text")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    internal sealed class EditorOverlayProvider : IWpfTextViewCreationListener
    {
#pragma warning disable CS0169
        [Export(typeof(AdornmentLayerDefinition))]
        [Name(EditorOverlay.LayerName)]
        [Order(After = PredefinedAdornmentLayers.Text)]
        private AdornmentLayerDefinition layer;
#pragma warning restore CS0169

        [Import] internal ITextDocumentFactoryService Documents { get; set; }

        public void TextViewCreated(IWpfTextView view)
        {
            bool remote = view.TextBuffer.Properties.TryGetProperty(typeof(RemoteDocument), out RemoteDocument version);
            if (!remote && !Documents.TryGetTextDocument(view.TextBuffer, out _)) return;
            Documents.TryGetTextDocument(view.TextBuffer, out ITextDocument document);
            view.Properties.GetOrCreateSingletonProperty(() => new EditorOverlay(view, document, version));
        }
    }

    internal sealed partial class EditorOverlay
    {
        internal const string LayerName = "CodeTogetherEditor";
        private const int MaxText = 131072;
        private readonly EditorCollaboration collaboration = EditorCollaboration.Instance;
        private readonly IAdornmentLayer layer;
        private readonly MarkSurface surface;
        private readonly Border toolbar;
        private readonly ToggleButton[] toggles;
        private readonly Button scriptLock;
        private readonly Button undoMark, redoMark;
        private readonly List<OverlayPoint> stroke = new List<OverlayPoint>(64);
        private readonly RemoteDocument version;
        private string tool;
        private string strokeRevision;
        private string strokePath;
        private ITextSnapshot revisionSnapshot;
        private string revision;
        private bool pressing;
        private Point? brushPosition;
        private string previewCursorTool;
        private int hoveredCursor;

        internal IWpfTextView View { get; }
        internal ITextDocument Document { get; }
        internal bool IsRemote => version != null;
        internal RemoteDocument SharedVersion => version;
        private int AnnotationOwner => version?.Source ?? 0;
        private uint ContextScope => version?.Scope ?? collaboration.Scope;
        internal string Path => version?.Path ?? collaboration.Identity(Document);
        internal string Revision
        {
            get
            {
                var snapshot = View.TextSnapshot;
                if (revisionSnapshot != snapshot)
                {
                    revisionSnapshot = snapshot;
                    revision = snapshot.Length <= MaxText ? DocumentRevision.Hash(snapshot.GetText()) : null;
                }
                return revision;
            }
        }

        internal EditorOverlay(IWpfTextView view, ITextDocument document, RemoteDocument remote)
        {
            View = view;
            Document = document;
            version = remote;
            layer = view.GetAdornmentLayer(LayerName);
            surface = new MarkSurface(this) { IsHitTestVisible = false };
            var tools = new RightAlignedWrapPanel();
            var mouse = new Button { Content = "Mouse", Margin = new Thickness(1), Padding = new Thickness(4, 1, 4, 1), ToolTip = "Return to the normal cursor" };
            mouse.Click += (_, __) => SelectTool(null);
            tools.Children.Add(mouse);
            string[] names = { "Draw", "Highlight", "Ping", "Eraser", "Suggest" };
            toggles = new ToggleButton[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                string title = names[i];
                var toggle = new ToggleButton { Content = title, Margin = new Thickness(1), Padding = new Thickness(4, 1, 4, 1) };
                AutomationProperties.SetName(toggle, "Code Together " + title);
                toggle.Click += (_, __) =>
                {
                    if (title == "Draw" || title == "Eraser") ShowToolMenu(toggle, title);
                    else SelectTool(toggle.IsChecked == true ? title : null);
                };
                toggles[i] = toggle;
                tools.Children.Add(toggle);
            }
            undoMark = HistoryButton("Undo", redo: false);
            redoMark = HistoryButton("Redo", redo: true);
            // Retain the button for a future toolbar presentation.
            scriptLock = new Button { Content = "Unlocked", Margin = new Thickness(2, 1, 1, 1), Padding = new Thickness(4, 1, 4, 1) };
            scriptLock.Click += (_, __) =>
            {
                try { collaboration.ToggleLock(Path); }
                catch (Exception error) when (error is System.IO.IOException || error is UnauthorizedAccessException) { scriptLock.ToolTip = error.Message; }
            };
            if (!IsRemote) tools.Children.Add(scriptLock);
            else tools.Children.Add(BuildAuthority());
            toolbar = new Border { Child = tools, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(2) };
            toolbar.SizeChanged += (_, __) => AnchorToolbar();
            toolbar.Resources.MergedDictionaries.Add(SessionPanel.PanelStyles.Value);
            toolbar.SetResourceReference(Border.BackgroundProperty, "CtCard");
            toolbar.SetResourceReference(Border.BorderBrushProperty, "CtEdge");
            for (int i = 0; i < toggles.Length; i++) toggles[i].SetResourceReference(FrameworkElement.StyleProperty, "CtToolToggle");
            SessionPanel.ApplyPalette(toolbar.Resources);
            Microsoft.VisualStudio.PlatformUI.VSColorTheme.ThemeChanged += ThemeChanged;
            layer.AddAdornment(AdornmentPositioningBehavior.OwnerControlled, null, surface, surface, null);
            layer.AddAdornment(AdornmentPositioningBehavior.OwnerControlled, null, toolbar, toolbar, null);
            collaboration.Register(this);
            BuildContextBar();
            collaboration.Redraw += Refresh;
            collaboration.Updated += UpdateToolButtons;
            View.Closed += Closed;
            View.LayoutChanged += LayoutChanged;
            View.ViewportWidthChanged += ContextViewportChanged;
            View.ViewportHeightChanged += ContextViewportChanged;
            View.ViewportLeftChanged += ContextViewportChanged;
            View.GotAggregateFocus += GotFocus;
            View.Caret.PositionChanged += CaretChanged;
            View.TextBuffer.Changed += HighlightTextChanged;
            View.VisualElement.PreviewMouseDown += PingMouseDown;
            View.VisualElement.PreviewMouseLeftButtonDown += Down;
            View.VisualElement.PreviewMouseRightButtonDown += CancelPlacement;
            View.VisualElement.PreviewMouseMove += Move;
            View.VisualElement.AddHandler(Mouse.QueryCursorEvent, new QueryCursorEventHandler(QueryToolCursor), true);
            View.VisualElement.MouseLeave += MouseLeftEditor;
            View.VisualElement.PreviewMouseLeftButtonUp += Up;
            View.VisualElement.LostMouseCapture += LostCapture;
            View.VisualElement.PreviewKeyDown += KeyDown;
            if (view.HasAggregateFocus) collaboration.SetActive(this);
            UpdateToolButtons();
            Refresh();
        }

        private Button HistoryButton(string label, bool redo)
        {
            var button = new Button { Content = label, Padding = new Thickness(4, 1, 4, 1), Margin = new Thickness(1),
                ToolTip = redo ? "Redo annotation edit (Ctrl+Y)" : "Undo annotation edit (Ctrl+Z)" };
            button.Click += (_, __) =>
            {
                collaboration.UndoMark(ContextScope, Path, Revision, redo, AnnotationOwner);
                View.VisualElement.Focus();
            };
            return button;
        }

        private void SelectTool(string value)
        {
            if (pressing || splineControls.Count > 0) Cancel();
            if (value != "Suggest") CloseSuggestion();
            tool = value;
            previewCursorTool = null;
            hoveredCursor = 0;
            brushPosition = null;
            UpdateToolButtons();
            View.VisualElement.Focus();
            if (RefreshToolCursor() && View.VisualElement.IsMouseOver) Mouse.UpdateCursor();
            surface.InvalidateVisual();
        }

        private void GotFocus(object sender, EventArgs args)
        {
            collaboration.SetActive(this);
            _ = Publish();
        }

        private void CaretChanged(object sender, CaretPositionChangedEventArgs args) => _ = Publish();
        private async System.Threading.Tasks.Task Publish()
        {
            try { await collaboration.PublishEditor(); }
            catch (Exception error) when (error is System.IO.IOException || error is InvalidOperationException || error is TimeoutException)
            { System.Diagnostics.Debug.WriteLine(error.Message); }
        }

        private void LayoutChanged(object sender, TextViewLayoutChangedEventArgs args)
        {
            if (splineControls.Count > 0 && strokePath == Path && strokeRevision == Revision) BuildSpline(splineCursor);
            Refresh();
        }
        private void ThemeChanged(Microsoft.VisualStudio.PlatformUI.ThemeChangedEventArgs args) =>
            toolbar.Dispatcher.BeginInvoke(new Action(() =>
            {
                SessionPanel.ApplyPalette(toolbar.Resources);
                SessionPanel.ApplyPalette(contextBar.Resources);
                if (editorChat != null) SessionPanel.ApplyPalette(editorChat.Resources);
            }));

        private void Refresh()
        {
            if (View.IsClosed) return;
            toolbar.Visibility = Path == null ? Visibility.Collapsed : Visibility.Visible;
            if (RefreshToolCursor() && View.VisualElement.IsMouseOver) Mouse.UpdateCursor();
            if (toolbar.Visibility == Visibility.Visible)
            {
                if (!IsRemote)
                {
                    scriptLock.Content = collaboration.IsLocked(Path) ? "Locked" : "Unlocked";
                    scriptLock.ToolTip = "Toggle the local file lock for suggestions and sync.";
                }
                AnchorToolbar();
            }
            Canvas.SetLeft(surface, View.ViewportLeft);
            Canvas.SetTop(surface, View.ViewportTop);
            surface.Width = Math.Max(0, View.ViewportWidth);
            surface.Height = Math.Max(0, View.ViewportHeight);
            PlaceContextBar();
            PlaceSuggestion();
            if (splineControls.Count > 0 && (strokePath != Path || strokeRevision != Revision)) Cancel();
            surface.InvalidateVisual();
        }

        private void AnchorToolbar()
        {
            if (View.IsClosed || toolbar.Visibility != Visibility.Visible) return;
            const double inset = 4;
            double width = Math.Max(0, View.ViewportWidth - 2 * inset);
            toolbar.MaxWidth = width;
            toolbar.Measure(new Size(width, double.PositiveInfinity));
            Canvas.SetLeft(toolbar, View.ViewportRight - inset - toolbar.DesiredSize.Width);
            Canvas.SetTop(toolbar, View.ViewportTop + inset);
        }

        private OverlayPoint? OverlayPosition(Point point)
        {
            var lines = View.TextViewLines;
            if (lines == null || lines.Count == 0) return null;
            double y = point.Y + View.ViewportTop;
            ITextViewLine line = lines.GetTextViewLineContainingYCoordinate(y);
            if (line == null) line = y < lines[0].Top ? lines[0] : lines[lines.Count - 1];
            double x = point.X + View.ViewportLeft - line.Left;
            return new OverlayPoint(line.Start.Position, (int)Math.Round(x * OverlayPoint.UnitsPerDip), (int)Math.Round((y - line.Top) * OverlayPoint.UnitsPerDip));
        }

        private Point? Project(OverlayPoint point)
        {
            if (point.Anchor > View.TextSnapshot.Length) return null;
            var line = View.TextViewLines.GetTextViewLineContainingBufferPosition(new SnapshotPoint(View.TextSnapshot, point.Anchor));
            return line == null ? (Point?)null : new Point(line.Left + point.X / OverlayPoint.UnitsPerDip - View.ViewportLeft,
                line.Top + point.Y / OverlayPoint.UnitsPerDip - View.ViewportTop);
        }

        private bool FromToolbar(MouseEventArgs args)
        {
            DependencyObject element = args.OriginalSource as DependencyObject;
            while (element != null)
            {
                if (element == toolbar || element == suggestionFrame || element == contextBar || element == editorChat) return true;
                if (element is Visual) element = VisualTreeHelper.GetParent(element);
                else if (element is FrameworkContentElement content) element = content.Parent;
                else break;
            }
            return false;
        }

        private void Down(object sender, MouseButtonEventArgs args)
        {
            if (tool == null && !FromToolbar(args) && ClickSuggestion(args.GetPosition(View.VisualElement)))
            {
                args.Handled = true;
                return;
            }
            if (tool == null || FromToolbar(args) || Path == null || Revision == null || (IsRemote && !collaboration.CanRead(version))) return;
            Point cursor = args.GetPosition(View.VisualElement);
            args.Handled = true;
            if (tool == "Suggest") { OpenSuggestion(cursor); return; }
            OverlayPoint? position = OverlayPosition(cursor);
            if (IsEraserTool)
            {
                drawingsBeforeErase = collaboration.CaptureDrawings(ContextScope, Path, Revision, AnnotationOwner);
                eraseGeneration = collaboration.AnnotationGeneration;
                BeginStroke();
                EraseAt(cursor);
                if (!pressing) FinishEraserGesture();
                return;
            }
            if (tool == "Highlight")
            {
                if (!StartHighlight(cursor)) return;
                BeginStroke();
                return;
            }
            if (!position.HasValue) return;
            if (tool == "Spline") { AddSplinePoint(position.Value, cursor, args.ClickCount); return; }
            if (tool == "Ping")
            {
                Ping(position.Value);
                return;
            }
            stroke.Clear();
            shapeOrigin = position.Value;
            stroke.Add(position.Value);
            BeginStroke();
            surface.InvalidateVisual();
        }

        private void BeginStroke()
        {
            strokePath = Path;
            strokeRevision = Revision;
            pressing = View.VisualElement.CaptureMouse();
        }

        private void Move(object sender, MouseEventArgs args)
        {
            if (previewCursorTool != null) SetPreviewCursor(null);
            if (tool == null && EditorPreferences.ShowLiveCursors)
                HoverCursor(FromToolbar(args) ? (Point?)null : args.GetPosition(View.VisualElement));
            if (IsEraserTool)
            {
                brushPosition = FromToolbar(args) ? (Point?)null : args.GetPosition(View.VisualElement);
                surface.InvalidateVisual();
            }
            if (tool == "Spline" && splineControls.Count > 0 && !FromToolbar(args))
            {
                splineCursor = args.GetPosition(View.VisualElement);
                BuildSpline(splineCursor);
                surface.InvalidateVisual();
                return;
            }
            if (!pressing) return;
            if (strokePath != Path || strokeRevision != Revision) { Cancel(); return; }
            Point cursor = args.GetPosition(View.VisualElement);
            args.Handled = true;
            if (tool == "Brush" || tool == "Delete") { EraseAt(cursor); return; }
            if (tool == "Highlight")
            {
                MoveHighlight(cursor);
                surface.InvalidateVisual();
                return;
            }
            if (tool != "Pencil") { PreviewShape(cursor); surface.InvalidateVisual(); return; }
            OverlayPoint? sample = OverlayPosition(cursor);
            if (!sample.HasValue) return;
            OverlayPoint point = sample.Value, previous = stroke[stroke.Count - 1];
            if (point.Anchor == previous.Anchor && Math.Abs(point.X - previous.X) + Math.Abs(point.Y - previous.Y) < 16) return;
            if (stroke.Count == 256)
            {
                for (int i = 1; i < 128; i++) stroke[i] = stroke[i * 2];
                stroke.RemoveRange(128, 128);
            }
            stroke.Add(point);
            surface.InvalidateVisual();
        }

        private void Up(object sender, MouseButtonEventArgs args)
        {
            if (!pressing) return;
            Move(sender, args);
            if (!pressing) return;
            if (tool == "Highlight") CommitHighlight();
            else if (stroke.Count > 0) CommitStroke(stroke.ToArray());
            Cancel();
            args.Handled = true;
        }

        private void CommitStroke(OverlayPoint[] points)
        {
            var anchors = new int[points.Length];
            for (int i = 0; i < anchors.Length; i++) anchors[i] = points[i].Anchor;
            collaboration.CommitMark(new EditorMark(SessionController.Instance.ClientId, Path, Revision, "Draw", Guid.NewGuid().ToString("N"), anchors, points,
                scope: ContextScope, contextOwner: version?.Source ?? 0));
        }

        private void Cancel()
        {
            pressing = false;
            FinishEraserGesture();
            splineControls.Clear();
            splineCursor = null;
            stroke.Clear();
            highlightLine = null;
            if (View.VisualElement.IsMouseCaptured) View.VisualElement.ReleaseMouseCapture();
            surface.InvalidateVisual();
        }

        private void LostCapture(object sender, MouseEventArgs args) { if (pressing) Cancel(); }

        private void MouseLeftEditor(object sender, MouseEventArgs args)
        {
            if (splineControls.Count > 0)
            {
                splineCursor = null;
                BuildSpline(null);
                surface.InvalidateVisual();
            }
            HoverCursor(null);
            if (!brushPosition.HasValue) return;
            brushPosition = null;
            surface.InvalidateVisual();
        }

        private void KeyDown(object sender, KeyEventArgs args)
        {
            if (suggestionFrame?.IsKeyboardFocusWithin == true || editorChat?.IsKeyboardFocusWithin == true) return;
            if (TryPingKey(args)) { args.Handled = true; return; }
            if (tool == "Spline" && splineControls.Count > 0 && args.Key == Key.Enter)
            {
                args.Handled = true;
                FinishSpline();
                return;
            }
            ModifierKeys modifiers = Keyboard.Modifiers;
            if (!pressing && CanUndoTool &&
                (modifiers == ModifierKeys.Control || modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) &&
                (args.Key == Key.Z || args.Key == Key.Y))
            {
                args.Handled = true;
                collaboration.UndoMark(ContextScope, Path, Revision, args.Key == Key.Y || (modifiers & ModifierKeys.Shift) != 0, AnnotationOwner);
                return;
            }
            if (args.Key != Key.Escape || tool == null) return;
            args.Handled = true;
            SelectTool(null);
        }

        private void Closed(object sender, EventArgs args)
        {
            collaboration.Unregister(this);
            collaboration.Updated -= UpdateContextBar;
            EditorPreferences.Changed -= UpdateEditorChat;
            collaboration.EditorAiChanged -= UpdateEditorChat;
            View.VisualElement.IsVisibleChanged -= ContextVisibilityChanged;
            collaboration.Redraw -= Refresh;
            collaboration.Updated -= UpdateToolButtons;
            View.LayoutChanged -= LayoutChanged;
            View.ViewportWidthChanged -= ContextViewportChanged;
            View.ViewportHeightChanged -= ContextViewportChanged;
            View.ViewportLeftChanged -= ContextViewportChanged;
            View.GotAggregateFocus -= GotFocus;
            View.Caret.PositionChanged -= CaretChanged;
            View.TextBuffer.Changed -= HighlightTextChanged;
            View.VisualElement.PreviewMouseDown -= PingMouseDown;
            View.VisualElement.PreviewMouseLeftButtonDown -= Down;
            View.VisualElement.PreviewMouseRightButtonDown -= CancelPlacement;
            View.VisualElement.PreviewMouseMove -= Move;
            View.VisualElement.RemoveHandler(Mouse.QueryCursorEvent, new QueryCursorEventHandler(QueryToolCursor));
            View.VisualElement.MouseLeave -= MouseLeftEditor;
            View.VisualElement.PreviewMouseLeftButtonUp -= Up;
            View.VisualElement.LostMouseCapture -= LostCapture;
            View.VisualElement.PreviewKeyDown -= KeyDown;
            View.Closed -= Closed;
            FinishEraserGesture();
            CloseSuggestion();
            toolCursor?.Dispose();
            Microsoft.VisualStudio.PlatformUI.VSColorTheme.ThemeChanged -= ThemeChanged;
            layer.RemoveAllAdornments();
        }

        private Rect? Bounds(int offset)
        {
            if (offset < 0 || offset > View.TextSnapshot.Length) return null;
            var point = new SnapshotPoint(View.TextSnapshot, offset);
            var line = View.TextViewLines.GetTextViewLineContainingBufferPosition(point);
            if (line == null) return null;
            var bounds = line.GetCharacterBounds(point);
            return new Rect(bounds.Left - View.ViewportLeft, bounds.TextTop - View.ViewportTop, Math.Max(1, bounds.Width), bounds.TextHeight);
        }

        private void Paint(DrawingContext context)
        {
            string path = Path, versionId = Revision;
            if (View.IsClosed || path == null || versionId == null || View.TextViewLines == null) return;
            highlightsToPaint.Clear();
            DateTime now = DateTime.UtcNow;
            using (var entries = collaboration.Marks.GetEnumerator())
                while (entries.MoveNext())
                {
                    EditorMark mark = entries.Current;
                    if (!mark.Matches(ContextScope, path, versionId) || mark.ExpiresAt <= now ||
                        !collaboration.CanShowMark(mark, version)) continue;
                    if (mark.IsHighlight) { highlightsToPaint.Add(mark); continue; }
                    string color = collaboration.Color(mark.Source);
                    if (mark.Kind == "Ping" && PingFlash.IsTinted((now - mark.ReceivedAt).TotalSeconds, mark.FlashSeconds, EditorPreferences.ReducedMotion))
                        color = PingFlash.Tint(color);
                    if (mark.Points != null) PaintStroke(context, mark.Kind, mark.Points, color);
                    else PaintMark(context, mark.Kind, mark.Positions, color);
                }
            bool preview = (pressing || splineControls.Count > 0) && strokeRevision == versionId && strokePath == path;
            PaintHighlights(context, preview && tool == "Highlight" && highlightLine.HasValue);
            if (preview && tool != "Highlight")
            {
                string color = collaboration.Color(SessionController.Instance.ClientId);
                PaintStroke(context, tool, stroke, color);
            }
            if (!IsRemote) PaintSuggestionMarkers(context, path, versionId);
            Point? stagedCursor = PreviewCursorPosition();
            Point? brush = brushPosition ?? (previewCursorTool == "Brush" ? stagedCursor : null);
            if (brush.HasValue) PaintEraserRadius(context, brush.Value, EditorPreferences.EraserRadius);
            if (stagedCursor.HasValue)
                PaintPreviewToolCursor(context, previewCursorTool, collaboration.Color(SessionController.Instance.ClientId), stagedCursor.Value);
            if (!EditorPreferences.ShowLiveCursors) return;
            using (var cursors = collaboration.Cursors.GetEnumerator())
                while (cursors.MoveNext())
                {
                    RemoteCursor cursor = cursors.Current;
                    if (cursor.Scope != ContextScope || cursor.Path != path || cursor.Revision != versionId) continue;
                    Rect? rect = Bounds(cursor.Position);
                    if (!rect.HasValue) continue;
                    Rect caret = rect.Value;
                    string color = collaboration.Color(cursor.Source);
                    Brush participantBrush = SessionPanel.ColorBrush(color);
                    if (!EditorSprites.Draw(context, EditorSprite.LiveCursor, color, caret.TopLeft, 24))
                        context.DrawRectangle(participantBrush, null, new Rect(caret.TopLeft, new Size(2, caret.Height)));
                    if (cursor.Source != hoveredCursor) continue;
                    var text = new FormattedText(collaboration.Participant(cursor.Source), System.Globalization.CultureInfo.CurrentUICulture,
                        FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, SystemColors.WindowTextBrush, VisualTreeHelper.GetDpi(surface).PixelsPerDip);
                    context.DrawRectangle(SystemColors.WindowBrush, new Pen(participantBrush, 1), new Rect(caret.Right, caret.Top - text.Height, text.Width + 6, text.Height + 2));
                    context.DrawText(text, new Point(caret.Right + 3, caret.Top - text.Height + 1));
                }
        }

        internal static void PaintEraserRadius(DrawingContext drawing, Point center, double radius)
        {
            drawing.DrawEllipse(null, BrushShadow, center, radius, radius);
            drawing.DrawEllipse(null, BrushOutline, center, radius, radius);
        }

        internal static void PaintPreviewToolCursor(DrawingContext drawing, string mode, string color, Point position) =>
            EditorSprites.Draw(drawing, mode == "Brush" ? EditorSprite.Eraser : EditorSprite.PingFlag, color, position, 32);

        private void PaintStroke(DrawingContext context, string kind, IReadOnlyList<OverlayPoint> points, string color)
        {
            if (points.Count == 0) return;
            bool highlight = kind == "Highlight", ping = kind == "Ping";
            Brush brush = SessionPanel.ColorBrush(color);
            var pen = new Pen(brush, highlight ? 14 : EditorPreferences.StrokeWidth) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            Point? previous = null;
            if (highlight) context.PushOpacity(0.32);
            var geometry = new StreamGeometry();
            using (StreamGeometryContext path = geometry.Open())
            {
                for (int i = 0; i < points.Count; i++)
                {
                    Point? next = Project(points[i]);
                    if (next.HasValue)
                    {
                        if (points.Count == 1)
                        {
                            double radius = ping ? 7 * EditorPreferences.PingSize : pen.Thickness / 2;
                            if (!ping || !EditorSprites.Draw(context, EditorSprite.PingFlag, color, next.Value, 28 * EditorPreferences.PingSize))
                                context.DrawEllipse(ping ? null : brush, ping ? pen : null, next.Value, radius, radius);
                        }
                        else if (previous.HasValue) path.LineTo(next.Value, true, true);
                        else path.BeginFigure(next.Value, false, false);
                    }
                    previous = next;
                }
            }
            if (points.Count > 1) context.DrawGeometry(null, pen, geometry);
            if (highlight) context.Pop();
        }

        private bool HitMark(EditorMark mark, Point cursor)
        {
            Point? previous = null;
            double radius = EditorPreferences.EraserRadius;
            if (mark.IsHighlight)
            {
                var geometry = HighlightGeometry(mark.Range);
                if (geometry == null) return false;
                var center = new Point(cursor.X + View.ViewportLeft, cursor.Y + View.ViewportTop);
                return geometry.FillContainsWithDetail(new EllipseGeometry(center, radius, radius)) != IntersectionDetail.Empty;
            }
            if (mark.Kind == "Ping") radius += 14 * EditorPreferences.PingSize;
            for (int i = 0; i < (mark.Points?.Length ?? mark.Positions.Length); i++)
            {
                Point? point;
                if (mark.Points != null) point = Project(mark.Points[i]);
                else
                {
                    Rect? bounds = Bounds(mark.Positions[i]);
                    point = bounds.HasValue ? new Point(bounds.Value.Left + bounds.Value.Width / 2, bounds.Value.Top + bounds.Value.Height / 2) : (Point?)null;
                }
                if (point.HasValue)
                {
                    Point start = previous ?? point.Value;
                    Vector segment = point.Value - start;
                    double progress = segment.LengthSquared == 0 ? 0 : Math.Max(0, Math.Min(1, Vector.Multiply(cursor - start, segment) / segment.LengthSquared));
                    if ((cursor - (start + segment * progress)).LengthSquared <= radius * radius) return true;
                }
                previous = point;
            }
            return false;
        }

        private void PaintMark(DrawingContext context, string kind, IReadOnlyList<int> positions, string color)
        {
            Brush brush = SessionPanel.ColorBrush(color);
            Point? previous = null;
            var pen = new Pen(brush, 2);
            for (int i = 0; i < positions.Count; i++)
            {
                Rect? bounds = Bounds(positions[i]);
                if (!bounds.HasValue) { previous = null; continue; }
                Rect rect = bounds.Value;
                var point = new Point(rect.Left + rect.Width * 0.5, rect.Top + rect.Height * 0.5);
                if (previous.HasValue) context.DrawLine(pen, previous.Value, point);
                else
                {
                    double radius = kind == "Ping" ? 7 * EditorPreferences.PingSize : 1;
                    context.DrawEllipse(kind == "Ping" ? null : brush, pen, point, radius, radius);
                }
                previous = point;
            }
        }

        private sealed class MarkSurface : FrameworkElement
        {
            private readonly EditorOverlay owner;
            internal MarkSurface(EditorOverlay owner) { this.owner = owner; ClipToBounds = true; }
            protected override void OnRender(DrawingContext drawingContext) => owner.Paint(drawingContext);
        }
    }
}

