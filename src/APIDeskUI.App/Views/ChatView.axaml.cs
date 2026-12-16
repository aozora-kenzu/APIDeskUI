using Avalonia.Controls;
using Avalonia.Input;
using APIDeskUI.App.ViewModels;

namespace APIDeskUI.App.Views;

public partial class ChatView : UserControl
{
    private ChatViewModel? _boundVm;

    public ChatView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundVm is not null)
        {
            _boundVm.ScrollToBottomRequested -= OnScrollToBottomRequested;
        }

        _boundVm = DataContext as ChatViewModel;
        if (_boundVm is not null)
        {
            _boundVm.ScrollToBottomRequested += OnScrollToBottomRequested;
        }
    }

    private void OnScrollToBottomRequested() => MessageListControl?.ScrollToBottom();

    private void OnPopoverBackdropPressed(object? sender, PointerPressedEventArgs e) =>
        _boundVm?.CloseComposerPopovers();

    private void OnRenameKeyDown(object? sender, KeyEventArgs e)
    {
        if (_boundVm is null) return;
        if (e.Key is Key.Enter or Key.Return)
        {
            e.Handled = true;
            _boundVm.CommitRenameTitleCommand.Execute(null);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _boundVm.CancelRenameTitleCommand.Execute(null);
        }
    }
}
