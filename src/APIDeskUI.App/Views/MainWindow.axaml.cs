using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using APIDeskUI.App.Controls;
using APIDeskUI.App.Services;
using APIDeskUI.App.ViewModels;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Services;

namespace APIDeskUI.App.Views;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _vm = null!;
    private readonly PortableStorageService _storage = null!;
    private readonly WindowsNotificationService _desktopNotifications = new();
    private PixelPoint _lastNormalPosition;
    private Size _lastNormalSize = new(1360, 860);
    private bool _restoreMaximizedOnOpen;
    private bool _isShuttingDown;

    public MainWindow()
    {
        InitializeComponent();
    }

    public MainWindow(MainWindowViewModel viewModel, PortableStorageService storage)
    {
        InitializeComponent();

        _vm = viewModel;
        _storage = storage;
        DataContext = _vm;

        WirePlatformDelegates();
        ApplyAnimationPolicy();
        ApplySavedWindowState();

        PropertyChanged += OnWindowPropertyChanged;
        PositionChanged += OnWindowPositionChanged;
        Opened += OnWindowOpened;
        Activated += OnWindowActivated;
        Closing += OnWindowClosing;
        KeyDown += OnWindowKeyDown;
    }

    private void WirePlatformDelegates()
    {
        _vm.CopyToClipboardAsync = async text =>
        {
            if (Clipboard is not null)
            {
                await Clipboard.SetTextAsync(text);
            }
        };

        _vm.PickFolderDialogAsync = async () =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Select Workspace Folder",
                AllowMultiple = false
            });

            return folders.FirstOrDefault()?.Path.LocalPath;
        };

        _vm.PickContextFilesDialogAsync = async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Attach Context Files",
                AllowMultiple = true,
                FileTypeFilter = [FilePickerFileTypes.All]
            });

            return files
                .Select(static f => f.Path.LocalPath)
                .Where(static p => !string.IsNullOrWhiteSpace(p))
                .ToList();
        };

        _vm.PickImageFilesDialogAsync = async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Attach Images",
                AllowMultiple = true,
                FileTypeFilter =
                [
                    new FilePickerFileType("Images (*.png, *.jpg, *.jpeg, *.webp, *.gif, *.bmp)")
                    {
                        Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.gif", "*.bmp"]
                    },
                    FilePickerFileTypes.All
                ]
            });

            return files
                .Select(static f => f.Path.LocalPath)
                .Where(static p => !string.IsNullOrWhiteSpace(p))
                .ToList();
        };

        _vm.SaveTextFileDialogAsync = async (defaultName, filterLabel, content) =>
        {
            var ext = Path.GetExtension(defaultName).TrimStart('.');
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Conversation",
                SuggestedFileName = defaultName,
                FileTypeChoices =
                [
                    new FilePickerFileType(filterLabel) { Patterns = [string.IsNullOrWhiteSpace(ext) ? "*.*" : $"*.{ext}"] },
                    FilePickerFileTypes.All
                ]
            });

            if (file is null)
            {
                return null;
            }

            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(content);
            return file.Path.LocalPath;
        };

        _vm.NotifyDesktop = (title, message, kind, forceTest) =>
            _desktopNotifications.Notify(this, _vm.CurrentSettings, title, message, kind, forceTest);
        _vm.RequestWindowClose = Close;
        _vm.AnimationPreferencesChanged = ApplyAnimationPolicy;

        // Dengar sinyal aktivasi dari instance kedua agar jendela utama dipulihkan dan muncul toast in-app
        Program.SingleInstance?.StartActivationListener(() =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (WindowState == WindowState.Minimized)
                {
                    WindowState = _vm.IsMaximized ? WindowState.Maximized : WindowState.Normal;
                }

                Topmost = true;
                Topmost = false;
                Activate();
                _vm.ShowToast("Already Running", "APIDeskUI is already open in this portable directory.", ToastKind.Info);
            });
        });
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        ApplyAnimationPolicy();
    }

    private void ApplyAnimationPolicy()
    {
        void Apply()
        {
            var enabled = _vm.EffectiveAnimationsEnabled;
            Classes.Set("smooth-animations", enabled);
            MarkdownBlockViewer.SmoothStreamingEnabled = enabled;
            _vm.Settings.RefreshAnimationStatus();
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Apply();
        }
        else
        {
            Dispatcher.UIThread.Post(Apply);
        }
    }

    private void ApplySavedWindowState()
    {
        var saved = _storage.LoadWindowState();
        var targetScreen = ResolveTargetScreen(saved.X, saved.Y);

        var maxLogicalWidth = 3840.0;
        var maxLogicalHeight = 2160.0;
        if (targetScreen is not null)
        {
            var scaling = targetScreen.Scaling > 0 ? targetScreen.Scaling : 1.0;
            maxLogicalWidth = Math.Min(maxLogicalWidth, Math.Max(MinWidth, targetScreen.WorkingArea.Width / scaling));
            maxLogicalHeight = Math.Min(maxLogicalHeight, Math.Max(MinHeight, targetScreen.WorkingArea.Height / scaling));
        }

        var width = Math.Clamp(saved.Width, MinWidth, maxLogicalWidth);
        var height = Math.Clamp(saved.Height, MinHeight, maxLogicalHeight);
        Width = width;
        Height = height;
        _lastNormalSize = new Size(width, height);

        if (saved.X.HasValue && saved.Y.HasValue && TryClampPositionToScreen(saved.X.Value, saved.Y.Value, out var clampedPos))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = clampedPos;
            _lastNormalPosition = clampedPos;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (saved.IsMaximized)
        {
            _restoreMaximizedOnOpen = true;
            WindowState = WindowState.Maximized;
            _vm.IsMaximized = true;
        }
    }

    private Screen? ResolveTargetScreen(int? savedX, int? savedY)
    {
        try
        {
            var screens = Screens?.All;
            if (screens is null || screens.Count == 0)
            {
                return null;
            }

            if (savedX.HasValue && savedY.HasValue)
            {
                var anchor = new PixelPoint(savedX.Value + 80, savedY.Value + 40);
                var matched = screens.FirstOrDefault(s => s.WorkingArea.Contains(anchor));
                if (matched is not null)
                {
                    return matched;
                }
            }

            return Screens?.Primary ?? screens[0];
        }
        catch
        {
            return null;
        }
    }

    private bool TryClampPositionToScreen(int x, int y, out PixelPoint clamped)
    {
        try
        {
            var screens = Screens?.All;
            if (screens is null || screens.Count == 0)
            {
                if (x > -2000 && y >= 0)
                {
                    clamped = new PixelPoint(x, y);
                    return true;
                }

                clamped = default;
                return false;
            }

            // Validasi dan clamp posisi ke WorkingArea monitor aktif agar titlebar custom tidak terpotong tepi atas
            var anchor = new PixelPoint(x + 80, y + 40);
            var targetScreen = screens.FirstOrDefault(s => s.WorkingArea.Contains(anchor));
            if (targetScreen is null)
            {
                clamped = default;
                return false;
            }

            var area = targetScreen.WorkingArea;
            var maxX = Math.Max(area.X, area.Right - 220);
            var maxY = Math.Max(area.Y, area.Bottom - 120);
            clamped = new PixelPoint(Math.Clamp(x, area.X, maxX), Math.Clamp(y, area.Y, maxY));
            return true;
        }
        catch
        {
            if (x > -2000 && y >= 0)
            {
                clamped = new PixelPoint(x, y);
                return true;
            }

            clamped = default;
            return false;
        }
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        try
        {
            if (_restoreMaximizedOnOpen && WindowState != WindowState.Maximized)
            {
                WindowState = WindowState.Maximized;
                _vm.IsMaximized = true;
            }

            await _vm.InitializeAsync();
        }
        catch
        {
            // Abaikan error tak terduga saat startup agar jendela tetap responsif
        }
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == WindowStateProperty)
        {
            _vm.IsMaximized = WindowState == WindowState.Maximized;
        }
        else if ((e.Property == ClientSizeProperty || e.Property == WidthProperty || e.Property == HeightProperty) &&
                 WindowState == WindowState.Normal &&
                 Width >= MinWidth && Height >= MinHeight)
        {
            _lastNormalSize = new Size(Width, Height);
        }
    }

    private void OnWindowPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (WindowState == WindowState.Normal && !_isShuttingDown)
        {
            if (TryClampPositionToScreen(e.Point.X, e.Point.Y, out var validPos))
            {
                _lastNormalPosition = validPos;
            }
            else
            {
                _lastNormalPosition = new PixelPoint(e.Point.X, Math.Max(0, e.Point.Y));
            }
        }
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_isShuttingDown)
        {
            return;
        }

        SaveCurrentWindowState();
        _desktopNotifications.Dispose();
        Program.ReleaseSingleInstanceLock();
        e.Cancel = true;
        _isShuttingDown = true;

        try
        {
            await _vm.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // Lanjutkan penutupan window meski shutdown melebihi timeout
        }

        Close();
    }

    private void SaveCurrentWindowState()
    {
        var currentY = WindowState == WindowState.Normal ? Math.Max(0, Position.Y) : Math.Max(0, _lastNormalPosition.Y);
        var currentX = WindowState == WindowState.Normal ? Position.X : _lastNormalPosition.X;

        var state = new WindowStateData
        {
            Width = WindowState == WindowState.Normal ? Width : _lastNormalSize.Width,
            Height = WindowState == WindowState.Normal ? Height : _lastNormalSize.Height,
            X = currentX,
            Y = currentY,
            IsMaximized = WindowState == WindowState.Maximized
        };

        _storage.SaveWindowState(state);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.B && e.KeyModifiers.HasFlag(KeyModifiers.Control) && !_vm.HasAnyModalOpen)
        {
            _vm.Chat.ToggleSidebarCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (_vm.HasAnyModalOpen)
            {
                _vm.CloseAllModalsCommand.Execute(null);
                e.Handled = true;
            }
            else if (_vm.Chat.HasAnyComposerPopoverOpen)
            {
                _vm.Chat.CloseComposerPopovers();
                e.Handled = true;
            }
        }
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        // Jangan seret jendela saat klik terjadi pada kontrol interaktif di titlebar
        if (e.Source is Visual sourceVisual &&
            sourceVisual.GetSelfAndVisualAncestors().Any(static v => v is Button or ComboBox or TextBox))
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            ToggleMaximizeRestore();
        }
        else
        {
            BeginMoveDrag(e);
        }
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeRestoreClick(object? sender, RoutedEventArgs e) => ToggleMaximizeRestore();

    private void ToggleMaximizeRestore() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
