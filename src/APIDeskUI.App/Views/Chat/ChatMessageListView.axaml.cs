using Avalonia.Controls;
using Avalonia.Threading;

namespace APIDeskUI.App.Views.Chat;

public partial class ChatMessageListView : UserControl
{
    public ChatMessageListView()
    {
        InitializeComponent();
    }

    public void ScrollToBottom()
    {
        Dispatcher.UIThread.Post(() =>
        {
            MessagesScroller?.ScrollToEnd();
        }, DispatcherPriority.Background);
    }
}
