using System;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class EditorOverlay
    {
        private Cursor toolCursor;
        private EditorSprite? cursorSprite;
        private string cursorColor;

        internal void SetPreviewCursor(string mode)
        {
            if (mode != null && !SessionController.Instance.IsPreview) return;
            if (mode != null) SelectTool(mode);
            previewCursorTool = mode;
            surface.InvalidateVisual();
        }

        private Point? PreviewCursorPosition() => previewCursorTool == null || !SessionController.Instance.IsPreview ? (Point?)null :
            new Point(Math.Max(20, View.ViewportWidth * .46), Math.Max(30, View.ViewportHeight * .43));

        private void HoverCursor(Point? pointer)
        {
            int source = 0;
            double distance = 24 * 24;
            if (pointer.HasValue && Path is string path && Revision is string revision)
            {
                using (var cursors = collaboration.Cursors.GetEnumerator())
                    while (cursors.MoveNext())
                    {
                        var cursor = cursors.Current;
                        if (cursor.Scope != ContextScope || cursor.Path != path || cursor.Revision != revision || Bounds(cursor.Position) is not Rect bounds) continue;
                        double delta = (pointer.Value - bounds.TopLeft).LengthSquared;
                        if (delta >= distance) continue;
                        distance = delta;
                        source = cursor.Source;
                    }
            }
            if (source == hoveredCursor) return;
            hoveredCursor = source;
            surface.InvalidateVisual();
        }

        private void QueryToolCursor(object sender, QueryCursorEventArgs args)
        {
            if (FromToolbar(args)) return;
            RefreshToolCursor();
            if (toolCursor == null) return;
            args.Cursor = toolCursor;
            args.Handled = true;
        }

        private bool RefreshToolCursor()
        {
            EditorSprite? sprite = null;
            if (toolbar.Visibility == Visibility.Visible && (!IsRemote || collaboration.Allowed("read")))
            {
                if (IsDrawTool) sprite = EditorSprite.Pencil;
                else if (IsEraserTool) sprite = EditorSprite.Eraser;
                else if (tool == "Highlight") sprite = EditorSprite.Highlighter;
                else if (tool == "Ping") sprite = EditorSprite.PingFlag;
            }
            string color = sprite.HasValue ? collaboration.Color(SessionController.Instance.ClientId) : null;
            if (sprite == cursorSprite && color == cursorColor) return false;
            cursorSprite = sprite;
            cursorColor = color;
            toolCursor?.Dispose();
            toolCursor = null;
            if (sprite.HasValue)
            {
                try { toolCursor = EditorSprites.CreateCursor(sprite.Value, color); }
                catch (Exception error) when (error is IOException || error is ArgumentException || error is InvalidOperationException)
                { System.Diagnostics.Debug.WriteLine(error.Message); }
            }
            return true;
        }
    }
}
