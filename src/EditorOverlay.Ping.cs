using System;
using System.Windows;
using System.Windows.Input;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class EditorOverlay
    {
        private void Ping(OverlayPoint position)
        {
            collaboration.CommitMark(new EditorMark(SessionController.Instance.ClientId, Path, Revision, "Ping",
                Guid.NewGuid().ToString("N"), new[] { position.Anchor }, new[] { position }, ContextScope, contextOwner: version?.Source ?? 0));
        }

        private bool CanPlacePing() => Path != null && Revision != null && collaboration.CanUseAnnotation(version, "Ping");

        private static bool PingModifierMatches()
        {
            ModifierKeys wanted = EditorPreferences.PingModifier switch
            {
                "Shift" => ModifierKeys.Shift,
                "Control" => ModifierKeys.Control,
                "Alt" => ModifierKeys.Alt,
                _ => ModifierKeys.None
            };
            return Keyboard.Modifiers == wanted;
        }

        private void PingMouseDown(object sender, MouseButtonEventArgs args)
        {
            if (args.Handled || FromToolbar(args) || !PingModifierMatches()) return;
            string binding = args.ChangedButton switch
            {
                MouseButton.Left => "Left Click",
                MouseButton.Right => "Right Click",
                MouseButton.Middle => "Middle Click",
                MouseButton.XButton1 => "Mouse Back",
                MouseButton.XButton2 => "Mouse Forward",
                _ => ""
            };
            if (binding != EditorPreferences.PingBinding || !CanPlacePing()) return;
            OverlayPoint? position = OverlayPosition(args.GetPosition(View.VisualElement));
            if (!position.HasValue) return;
            args.Handled = true;
            Ping(position.Value);
        }

        private bool TryPingKey(KeyEventArgs args)
        {
            if (args.IsRepeat || !PingModifierMatches() || !View.VisualElement.IsMouseOver ||
                contextBar.IsKeyboardFocusWithin || toolbar.IsKeyboardFocusWithin) return false;
            Key key = args.Key == Key.System ? args.SystemKey : args.Key;
            if (!string.Equals(key.ToString(), EditorPreferences.PingBinding, StringComparison.Ordinal) || !CanPlacePing()) return false;
            Point cursor = Mouse.GetPosition(View.VisualElement);
            OverlayPoint? position = OverlayPosition(cursor);
            if (!position.HasValue) return false;
            Ping(position.Value);
            return true;
        }
    }
}
