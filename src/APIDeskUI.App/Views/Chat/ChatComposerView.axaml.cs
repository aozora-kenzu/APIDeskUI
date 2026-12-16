using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using APIDeskUI.App.ViewModels;
using APIDeskUI.Core.Services;

namespace APIDeskUI.App.Views.Chat;

public partial class ChatComposerView : UserControl
{
    private static readonly SolidColorBrush NormalBorderBrush = new(Color.Parse("#30363d"));
    private static readonly SolidColorBrush DragOverBorderBrush = new(Color.Parse("#58a6ff"));

    public ChatComposerView()
    {
        InitializeComponent();

        if (PromptInputBox is not null)
        {
            PromptInputBox.AddHandler(InputElement.KeyDownEvent, OnPromptKeyDown, RoutingStrategies.Tunnel);
        }

        if (ComposerDropCard is not null)
        {
            ComposerDropCard.AddHandler(DragDrop.DragOverEvent, OnComposerDragOver);
            ComposerDropCard.AddHandler(DragDrop.DragLeaveEvent, OnComposerDragLeave);
            ComposerDropCard.AddHandler(DragDrop.DropEvent, OnComposerDrop);
        }
    }

    private ChatViewModel? Vm => DataContext as ChatViewModel;

    private void OnPromptKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Return))
        {
            return;
        }

        var hasShift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var hasCtrlOrAlt = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (hasCtrlOrAlt)
        {
            return;
        }

        // Shift+Enter: lanjutkan daftar bernomor / bullet otomatis atau baris baru biasa
        if (hasShift)
        {
            if (PromptInputBox is not null &&
                ChatListHelper.TryContinueList(
                    PromptInputBox.Text,
                    PromptInputBox.CaretIndex,
                    out var updatedText,
                    out var updatedCaret))
            {
                e.Handled = true;
                PromptInputBox.Text = updatedText;
                PromptInputBox.CaretIndex = updatedCaret;
            }
            return;
        }

        e.Handled = true;
        if (Vm is { IsGenerating: false } && Vm.SendPromptCommand.CanExecute(null))
        {
            Vm.SendPromptCommand.Execute(null);
        }
    }

    private void OnComposerDragOver(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.Copy;
            if (Vm is not null) Vm.IsDragOver = true;
            if (ComposerDropCard is not null) ComposerDropCard.BorderBrush = DragOverBorderBrush;
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void OnComposerDragLeave(object? sender, DragEventArgs e) => ResetDragVisual();

    private void OnComposerDrop(object? sender, DragEventArgs e)
    {
        ResetDragVisual();
        var paths = e.DataTransfer.TryGetFiles()?
            .Select(static item => item.Path.LocalPath)
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        if (paths is { Count: > 0 })
        {
            Vm?.AddAttachedPaths(paths);
        }

        e.Handled = true;
    }

    private void ResetDragVisual()
    {
        if (Vm is not null) Vm.IsDragOver = false;
        if (ComposerDropCard is not null) ComposerDropCard.BorderBrush = NormalBorderBrush;
    }
}
