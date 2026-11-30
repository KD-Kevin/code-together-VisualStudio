using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class SessionPanel
    {
        private sealed class ChatRequestPanel
        {
            private readonly FrameworkElement chat, request;
            private readonly WrapPanel tabs;
            private readonly Button chatTab, requestTab;
            private bool showChat, showRequest, requestSelected;

            internal ChatRequestPanel(SessionPanel owner, Panel parent, FrameworkElement chat, FrameworkElement request, bool requestFirst = false)
            {
                this.chat = chat;
                this.request = request;
                requestSelected = requestFirst;
                chatTab = owner.Button("Chat", () => Select(false));
                requestTab = owner.Button("Request", () => Select(true));
                tabs = requestFirst ? Actions(requestTab, chatTab) : Actions(chatTab, requestTab);
                tabs.Margin = new Thickness(0, 0, 0, 3);
                parent.Children.Add(tabs);
                parent.Children.Add(chat);
                parent.Children.Add(request);
                Show(false, false);
            }

            private Task Select(bool selectRequest)
            {
                requestSelected = selectRequest;
                Render();
                return Task.CompletedTask;
            }

            internal void Show(bool chatEnabled, bool requestEnabled)
            {
                showChat = chatEnabled;
                showRequest = requestEnabled;
                Render();
            }

            private void Render()
            {
                tabs.Visibility = showChat && showRequest ? Visibility.Visible : Visibility.Collapsed;
                bool displayRequest = showRequest && (!showChat || requestSelected);
                chat.Visibility = showChat && !displayRequest ? Visibility.Visible : Visibility.Collapsed;
                request.Visibility = displayRequest ? Visibility.Visible : Visibility.Collapsed;
                SetSelected(chatTab, !displayRequest);
                SetSelected(requestTab, displayRequest);
            }

            private static void SetSelected(Button button, bool selected)
            {
                if (button.Tag is bool previous && previous == selected) return;
                button.Tag = selected;
                button.SetResourceReference(Control.BackgroundProperty, selected ? "CtSelected" : "CtButton");
                button.SetResourceReference(Control.ForegroundProperty, selected ? "CtSelectedText" : "CtText");
            }
        }
    }
}
