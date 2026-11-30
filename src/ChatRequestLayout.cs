namespace CodeTogether.VisualStudio
{
    internal readonly struct ChatRequestLayout
    {
        internal readonly bool ChatPage, FooterChat, FooterRequest, AiPageChat, AiPageRequest;

        internal ChatRequestLayout(bool active, bool chatAtBottom, bool aiAtBottom, bool requestReady, bool chatTab, bool aiTab)
        {
            FooterRequest = aiAtBottom && !aiTab && requestReady;
            bool combinedOnChat = chatTab && active && chatAtBottom && FooterRequest;
            ChatPage = active && !combinedOnChat;
            FooterChat = active && chatAtBottom && (!chatTab && (!aiTab || !requestReady) || combinedOnChat);
            AiPageRequest = requestReady;
            AiPageChat = requestReady && active && chatAtBottom;
        }
    }
}
