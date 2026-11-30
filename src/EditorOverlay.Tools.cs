using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.VisualStudio.Text;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class EditorOverlay
    {
        private OverlayPoint shapeOrigin;
        private SnapshotSpan? highlightLine;
        private readonly int[] highlight = new int[2];
        private readonly List<EditorMark> highlightsToPaint = new List<EditorMark>();
        private readonly List<HighlightRange> visibleHighlightRanges = new List<HighlightRange>();
        private static readonly Pen BrushShadow = new Pen(Brushes.Black, 3);
        private static readonly Pen BrushOutline = new Pen(Brushes.White, 1);
        private bool IsDrawTool => tool == "Pencil" || tool == "Line" || tool == "Spline" || tool == "Oval" || tool == "Rectangle";
        private bool IsEraserTool => tool == "Brush" || tool == "Delete";
        private bool CanUndoTool => IsDrawTool || IsEraserTool || tool == "Highlight";
        private EditorMark[] drawingsBeforeErase;
        private int eraseGeneration;
        private Point? lastErasePoint;
        private readonly List<(Rect Bounds, PendingEdit Edit)> suggestionMarkers = new List<(Rect, PendingEdit)>();

        private void UpdateToolButtons()
        {
            toggles[0].IsChecked = IsDrawTool;
            toggles[1].IsChecked = tool == "Highlight";
            toggles[2].IsChecked = tool == "Ping";
            toggles[3].IsChecked = IsEraserTool;
            toggles[4].IsChecked = tool == "Suggest";
            undoMark.IsEnabled = redoMark.IsEnabled = CanUndoTool;
            toggles[0].ToolTip = toggles[0].IsChecked == true ? tool : "Drawing tools";
            toggles[3].ToolTip = toggles[3].IsChecked == true ? tool : "Erasing tools";
            SetToolAvailability(0, collaboration.CanUseAnnotation(version, "Draw"));
            SetToolAvailability(1, collaboration.CanUseAnnotation(version, "Highlight"));
            SetToolAvailability(2, collaboration.CanUseAnnotation(version, "Ping"));
            SetToolAvailability(3, !IsRemote || collaboration.CanRead(version));
            SetToolAvailability(4, collaboration.CanSuggest(version));
            if (tool != null && !(IsDrawTool ? toggles[0] : IsEraserTool ? toggles[3] :
                tool == "Highlight" ? toggles[1] : tool == "Ping" ? toggles[2] : toggles[4]).IsEnabled)
            {
                tool = null;
                Cancel();
                CloseSuggestion();
                UpdateToolButtons();
            }
        }

        private void SetToolAvailability(int index, bool enabled)
        {
            ToggleButton button = toggles[index];
            button.IsEnabled = enabled;
            ToolTipService.SetShowOnDisabled(button, true);
            if (!enabled) button.ToolTip = index == 4 && !IsRemote ? "Open a teammate's script to suggest changes." :
                "Disabled by script or session permissions.";
            else if (index == 1 || index == 2 || index == 4) button.ToolTip = null;
        }

        private void ShowToolMenu(ToggleButton button, string group)
        {
            UpdateToolButtons();
            var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
            menu.Background = (Brush)toolbar.Resources["CtCard"];
            menu.Foreground = (Brush)toolbar.Resources["CtText"];
            menu.BorderBrush = (Brush)toolbar.Resources["CtEdge"];
            if (group == "Draw")
            {
                Add("Pencil", "Pencil");
                Add("Line", "Line");
                Add("Spline", "Spline");
                Add("Oval", "Oval");
                Add("Rectangle", "Rectangle");
            }
            else
            {
                Add("Eraser (Brush)", "Brush");
                Add("Delete", "Delete");
                var clear = new MenuItem { Header = "Delete All", Foreground = menu.Foreground };
                clear.Click += (_, __) =>
                {
                    if (!IsEraserTool) SelectTool("Delete");
                    if (Path != null && Revision != null) collaboration.DeleteDrawings(ContextScope, Path, Revision, AnnotationOwner);
                };
                menu.Items.Add(clear);
            }
            menu.IsOpen = true;

            void Add(string label, string key)
            {
                var choice = new MenuItem { Header = label, Foreground = menu.Foreground, IsCheckable = true, IsChecked = tool == key };
                choice.Click += (_, __) => SelectTool(tool == key ? null : key);
                menu.Items.Add(choice);
            }
        }

        private void PreviewShape(Point end)
        {
            Point? origin = Project(shapeOrigin);
            if (!origin.HasValue) return;
            Point start = origin.Value;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && (tool == "Oval" || tool == "Rectangle"))
            {
                double size = Math.Max(Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y));
                end = new Point(start.X + (end.X < start.X ? -size : size), start.Y + (end.Y < start.Y ? -size : size));
            }
            stroke.Clear();
            if (tool == "Line") Segment(start, end, 190);
            else if (tool == "Rectangle")
            {
                var topRight = new Point(end.X, start.Y);
                var bottomLeft = new Point(start.X, end.Y);
                Segment(start, topRight, 60);
                Segment(topRight, end, 60);
                Segment(end, bottomLeft, 60);
                Segment(bottomLeft, start, 60);
            }
            else
            {
                var center = new Point((start.X + end.X) / 2, (start.Y + end.Y) / 2);
                double rx = Math.Abs(end.X - start.X) / 2, ry = Math.Abs(end.Y - start.Y) / 2;
                int count = Math.Max(24, Math.Min(192, (int)Math.Ceiling(Math.PI * Math.Max(rx, ry) / 2)));
                for (int i = 0; i <= count; i++)
                {
                    double angle = i * Math.PI * 2 / count;
                    Add(new Point(center.X + rx * Math.Cos(angle), center.Y + ry * Math.Sin(angle)));
                }
            }

            void Add(Point point)
            {
                OverlayPoint? sample = OverlayPosition(point);
                if (sample.HasValue) stroke.Add(sample.Value);
            }

            void Segment(Point a, Point b, int max)
            {
                Vector direction = b - a;
                int steps = Math.Max(1, Math.Min(max, (int)Math.Ceiling(direction.Length / 4)));
                if (stroke.Count == 0) Add(a);
                for (int i = 1; i <= steps; i++) Add(a + direction * ((double)i / steps));
            }
        }

        private void EraseAt(Point cursor)
        {
            if (lastErasePoint.HasValue && (lastErasePoint.Value - cursor).LengthSquared < 1) return;
            lastErasePoint = cursor;
            if (tool == "Delete") collaboration.Erase(ContextScope, Path, Revision, mark => HitMark(mark, cursor), AnnotationOwner);
            else if (!collaboration.Erase(ContextScope, Path, Revision, mark => mark.Kind != "Draw" && HitMark(mark, cursor), AnnotationOwner))
                collaboration.CutDrawing(ContextScope, Path, Revision, (from, to) =>
            {
                Point? end = Project(to);
                if (!end.HasValue) return false;
                Point start = Project(from) ?? end.Value;
                Vector segment = end.Value - start;
                double progress = segment.LengthSquared == 0 ? 0 : Math.Max(0, Math.Min(1, Vector.Multiply(cursor - start, segment) / segment.LengthSquared));
                double radius = EditorPreferences.EraserRadius;
                return (cursor - (start + segment * progress)).LengthSquared <= radius * radius;
            }, AnnotationOwner);
        }

        private void FinishEraserGesture()
        {
            if (drawingsBeforeErase == null) return;
            collaboration.FinishErasure(ContextScope, strokePath, strokeRevision, eraseGeneration, drawingsBeforeErase, AnnotationOwner);
            drawingsBeforeErase = null;
            lastErasePoint = null;
        }

        private bool StartHighlight(Point cursor)
        {
            var line = View.TextViewLines?.GetTextViewLineContainingYCoordinate(cursor.Y + View.ViewportTop);
            double x = cursor.X + View.ViewportLeft;
            if (line == null || x < line.TextLeft || x > line.TextRight || line.Start == line.End) return false;
            highlightLine = new SnapshotSpan(line.Start, line.End);
            highlight[0] = highlight[1] = line.GetBufferPositionFromXCoordinate(x, true)?.Position ?? line.End.Position;
            return true;
        }

        private void MoveHighlight(Point cursor)
        {
            if (!highlightLine.HasValue) return;
            var line = View.TextViewLines.GetTextViewLineContainingBufferPosition(highlightLine.Value.Start);
            if (line == null) return;
            double x = cursor.X + View.ViewportLeft;
            highlight[1] = x <= line.TextLeft ? line.Start.Position : x >= line.TextRight ? line.End.Position :
                line.GetBufferPositionFromXCoordinate(x, true)?.Position ?? line.End.Position;
        }

        private void CommitHighlight()
        {
            if (highlight[0] == highlight[1]) return;
            collaboration.CommitMark(new EditorMark(SessionController.Instance.ClientId, Path, Revision, "Highlight",
                Guid.NewGuid().ToString("N"), new[] { highlight[0], highlight[1] }, scope: ContextScope, contextOwner: version?.Source ?? 0));
        }

        private void HighlightTextChanged(object sender, TextContentChangedEventArgs args) =>
            collaboration.MoveHighlights(ContextScope, Path, args);

        private static int CompareHighlights(EditorMark first, EditorMark second)
        {
            int order = first.CreatedAt.CompareTo(second.CreatedAt);
            if (order != 0) return order;
            order = first.Source.CompareTo(second.Source);
            return order != 0 ? order : string.CompareOrdinal(first.Id, second.Id);
        }

        private void PaintHighlights(DrawingContext drawing, bool preview)
        {
            highlightsToPaint.Sort(CompareHighlights);
            for (int i = 0; i < highlightsToPaint.Count; i++)
            {
                EditorMark mark = highlightsToPaint[i];
                PaintUncovered(mark.Range, i, collaboration.Color(mark.Source));
            }
            if (preview)
                PaintUncovered(new HighlightRange(highlight[0], highlight[1]), highlightsToPaint.Count, collaboration.Color(SessionController.Instance.ClientId));

            void PaintUncovered(HighlightRange range, int priorCount, string color)
            {
                if (range.Start == range.End) return;
                visibleHighlightRanges.Clear();
                visibleHighlightRanges.Add(range);
                for (int j = 0; j < priorCount && visibleHighlightRanges.Count != 0; j++)
                    HighlightRange.Subtract(visibleHighlightRanges, highlightsToPaint[j].Range);
                for (int j = 0; j < visibleHighlightRanges.Count; j++)
                {
                    var visible = visibleHighlightRanges[j];
                    PaintHighlight(drawing, visible, color);
                }
            }
        }

        private Geometry HighlightGeometry(HighlightRange range)
        {
            if (range.Start == range.End || range.End > View.TextSnapshot.Length || View.TextViewLines == null) return null;
            return View.TextViewLines.GetMarkerGeometry(new SnapshotSpan(View.TextSnapshot, Span.FromBounds(range.Start, range.End)));
        }

        private void PaintHighlight(DrawingContext drawing, HighlightRange range, string color)
        {
            Geometry geometry = HighlightGeometry(range);
            if (geometry == null) return;
            drawing.PushOpacity(1 - EditorPreferences.HighlightTransparency / 100d);
            drawing.PushTransform(new TranslateTransform(-View.ViewportLeft, -View.ViewportTop));
            drawing.DrawGeometry(SessionPanel.ColorBrush(color), null, geometry);
            drawing.Pop();
            drawing.Pop();
        }

        private void PaintSuggestionMarkers(DrawingContext drawing, string path, string revision)
        {
            suggestionMarkers.Clear();
            if (IsRemote) return;
            IReadOnlyList<PendingEdit> edits = collaboration.Pending;
            for (int i = 0; i < edits.Count; i++)
            {
                PendingEdit edit = edits[i];
                if (edit.Sync || edit.Path != path || edit.Revision != revision) continue;
                Rect? location = Bounds(edit.Start);
                if (!location.HasValue) continue;
                var label = new FormattedText("Review suggestion", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 11, Brushes.White, VisualTreeHelper.GetDpi(surface).PixelsPerDip);
                var badge = new Rect(Math.Max(0, View.ViewportWidth - label.Width - 18), location.Value.Bottom, label.Width + 12, label.Height + 4);
                drawing.DrawRoundedRectangle(SessionPanel.ColorBrush("#2B548A"), null, badge, 3, 3);
                drawing.DrawText(label, new Point(badge.Left + 6, badge.Top + 2));
                suggestionMarkers.Add((badge, edit));
            }
        }

        private bool ClickSuggestion(Point point)
        {
            for (int i = suggestionMarkers.Count - 1; i >= 0; i--)
                if (suggestionMarkers[i].Bounds.Contains(point)) return collaboration.Review(suggestionMarkers[i].Edit);
            return false;
        }
    }
}
