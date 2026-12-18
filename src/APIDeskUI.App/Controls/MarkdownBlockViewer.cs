using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using APIDeskUI.Core.Services;

namespace APIDeskUI.App.Controls;

// Merender teks percakapan Markdown (heading, list, blockquote, inline code/bold/italic, dan fenced code block + copy 1-klik)
public sealed partial class MarkdownBlockViewer : StackPanel
{
    private static readonly SolidColorBrush BgCodeBrush = new(Color.Parse("#010409"));
    private static readonly SolidColorBrush BgHeaderBrush = new(Color.Parse("#161b22"));
    private static readonly SolidColorBrush BgInlineCodeBrush = new(Color.Parse("#21262d"));
    private static readonly SolidColorBrush BorderMainBrush = new(Color.Parse("#30363d"));
    private static readonly SolidColorBrush BorderSubtleBrush = new(Color.Parse("#21262d"));
    private static readonly SolidColorBrush TextPrimaryBrush = new(Color.Parse("#e6edf3"));
    private static readonly SolidColorBrush TextSecondaryBrush = new(Color.Parse("#8b949e"));
    private static readonly SolidColorBrush AccentBlueBrush = new(Color.Parse("#58a6ff"));
    private static readonly SolidColorBrush AccentGreenBrush = new(Color.Parse("#3fb950"));

    [GeneratedRegex(@"(`[^`\r\n]+`|\*\*[^*\r\n]+\*\*|\*[^*\r\n]+\*)", RegexOptions.Compiled)]
    private static partial Regex InlineTokenRegex();

    [GeneratedRegex(@"^(\d+)\.\s+(.*)$", RegexOptions.Compiled)]
    private static partial Regex OrderedListRegex();

    public static readonly StyledProperty<string> MarkdownTextProperty =
        AvaloniaProperty.Register<MarkdownBlockViewer, string>(nameof(MarkdownText), defaultValue: string.Empty);

    public static readonly StyledProperty<bool> IsStreamingProperty =
        AvaloniaProperty.Register<MarkdownBlockViewer, bool>(nameof(IsStreaming), defaultValue: false);

    // Mengontrol kelancaran cadence streaming Markdown secara instan saat ForceSmoothAnimations / ReducedMotion diubah
    public static bool SmoothStreamingEnabled { get; set; } = true;

    private DispatcherTimer? _streamDebounceTimer;
    private bool _pendingRebuild;

    public string MarkdownText
    {
        get => GetValue(MarkdownTextProperty);
        set => SetValue(MarkdownTextProperty, value);
    }

    public bool IsStreaming
    {
        get => GetValue(IsStreamingProperty);
        set => SetValue(IsStreamingProperty, value);
    }

    static MarkdownBlockViewer()
    {
        MarkdownTextProperty.Changed.AddClassHandler<MarkdownBlockViewer>((viewer, _) => viewer.ScheduleRebuild());
        IsStreamingProperty.Changed.AddClassHandler<MarkdownBlockViewer>((viewer, e) =>
        {
            if (e.NewValue is false)
            {
                viewer.FlushRebuild();
            }
        });
    }

    public MarkdownBlockViewer()
    {
        Spacing = 8;
        DetachedFromVisualTree += (_, _) =>
        {
            _streamDebounceTimer?.Stop();
            _streamDebounceTimer = null;
        };
    }

    private void ScheduleRebuild()
    {
        if (!IsStreaming)
        {
            FlushRebuild();
            return;
        }

        _pendingRebuild = true;
        var targetInterval = TimeSpan.FromMilliseconds(UiAnimationPolicy.GetStreamDebounceIntervalMs(SmoothStreamingEnabled));
        if (_streamDebounceTimer is null)
        {
            _streamDebounceTimer = new DispatcherTimer { Interval = targetInterval };
            _streamDebounceTimer.Tick += (_, _) =>
            {
                _streamDebounceTimer?.Stop();
                if (_pendingRebuild)
                {
                    _pendingRebuild = false;
                    RebuildBlocks();
                }
            };
        }
        else if (_streamDebounceTimer.Interval != targetInterval)
        {
            _streamDebounceTimer.Interval = targetInterval;
        }

        if (!_streamDebounceTimer.IsEnabled)
        {
            _streamDebounceTimer.Start();
        }
    }

    private void FlushRebuild()
    {
        _streamDebounceTimer?.Stop();
        _pendingRebuild = false;
        RebuildBlocks();
    }

    private void RebuildBlocks()
    {
        Children.Clear();

        var text = MarkdownText ?? string.Empty;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var segments = ParseSegments(text);
        foreach (var seg in segments)
        {
            if (seg.IsCodeBlock)
            {
                Children.Add(CreateCodeBlockCard(seg.Language, seg.Content));
            }
            else if (!string.IsNullOrWhiteSpace(seg.Content))
            {
                AddProseBlocks(seg.Content);
            }
        }
    }

    private void AddProseBlocks(string prose)
    {
        var lines = prose.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var paragraphBuffer = new StringBuilder();

        void FlushParagraph()
        {
            if (paragraphBuffer.Length == 0)
            {
                return;
            }

            var text = paragraphBuffer.ToString().Trim();
            paragraphBuffer.Clear();
            if (!string.IsNullOrEmpty(text))
            {
                Children.Add(CreateInlineTextBlock(text, 12.5, 20, TextPrimaryBrush, FontWeight.Normal));
            }
        }

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();

            if (string.IsNullOrEmpty(trimmed))
            {
                FlushParagraph();
                continue;
            }

            if (TryParseHeading(trimmed, out var level, out var headingText))
            {
                FlushParagraph();
                Children.Add(CreateHeadingControl(level, headingText));
                continue;
            }

            if (trimmed is "---" or "***" or "___")
            {
                FlushParagraph();
                Children.Add(new Border
                {
                    Height = 1,
                    Background = BorderSubtleBrush,
                    Margin = new Thickness(0, 4)
                });
                continue;
            }

            if (trimmed.StartsWith("> ", StringComparison.Ordinal) || trimmed == ">")
            {
                FlushParagraph();
                var quoteText = trimmed.Length > 2 ? trimmed[2..].Trim() : string.Empty;
                Children.Add(CreateBlockquoteControl(quoteText));
                continue;
            }

            var leadingSpaces = rawLine.Length - rawLine.TrimStart(' ').Length;
            if ((trimmed.StartsWith("- ", StringComparison.Ordinal) ||
                 trimmed.StartsWith("* ", StringComparison.Ordinal) ||
                 trimmed.StartsWith("+ ", StringComparison.Ordinal)) &&
                trimmed.Length > 2)
            {
                FlushParagraph();
                var indent = Math.Min(leadingSpaces / 2, 4) * 14;
                Children.Add(CreateListItemControl("•", trimmed[2..].Trim(), indent, AccentBlueBrush));
                continue;
            }

            var orderedMatch = OrderedListRegex().Match(trimmed);
            if (orderedMatch.Success)
            {
                FlushParagraph();
                var indent = Math.Min(leadingSpaces / 2, 4) * 14;
                Children.Add(CreateListItemControl(
                    $"{orderedMatch.Groups[1].Value}.",
                    orderedMatch.Groups[2].Value.Trim(),
                    indent,
                    TextSecondaryBrush));
                continue;
            }

            if (paragraphBuffer.Length > 0)
            {
                paragraphBuffer.Append('\n');
            }
            paragraphBuffer.Append(rawLine);
        }

        FlushParagraph();
    }

    private static bool TryParseHeading(string trimmedLine, out int level, out string headingText)
    {
        level = 0;
        headingText = string.Empty;

        var count = 0;
        while (count < trimmedLine.Length && count < 4 && trimmedLine[count] == '#')
        {
            count++;
        }

        if (count > 0 && count < trimmedLine.Length && trimmedLine[count] == ' ')
        {
            level = count;
            headingText = trimmedLine[(count + 1)..].Trim();
            return !string.IsNullOrEmpty(headingText);
        }

        return false;
    }

    private static Control CreateHeadingControl(int level, string text)
    {
        var fontSize = level switch
        {
            1 => 16.0,
            2 => 14.5,
            3 => 13.5,
            _ => 12.5
        };

        var tb = CreateInlineTextBlock(text, fontSize, fontSize + 7, TextPrimaryBrush, FontWeight.Bold);

        if (level <= 2)
        {
            return new Border
            {
                BorderBrush = BorderSubtleBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 2, 0, 5),
                Margin = new Thickness(0, 2, 0, 0),
                Child = tb
            };
        }

        tb.Margin = new Thickness(0, 2, 0, 0);
        return tb;
    }

    private static Control CreateListItemControl(string marker, string text, double leftIndent, IBrush markerBrush)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 8,
            Margin = new Thickness(leftIndent + 4, 0, 0, 0)
        };

        var markerBlock = new TextBlock
        {
            Text = marker,
            FontSize = 12.5,
            LineHeight = 20,
            FontWeight = FontWeight.SemiBold,
            Foreground = markerBrush,
            VerticalAlignment = VerticalAlignment.Top
        };

        var contentBlock = CreateInlineTextBlock(text, 12.5, 20, TextPrimaryBrush, FontWeight.Normal);

        Grid.SetColumn(markerBlock, 0);
        Grid.SetColumn(contentBlock, 1);
        grid.Children.Add(markerBlock);
        grid.Children.Add(contentBlock);
        return grid;
    }

    private static Control CreateBlockquoteControl(string text)
    {
        return new Border
        {
            BorderBrush = BorderMainBrush,
            BorderThickness = new Thickness(3, 0, 0, 0),
            Padding = new Thickness(10, 3, 4, 3),
            Child = CreateInlineTextBlock(text, 12.0, 19, TextSecondaryBrush, FontWeight.Normal)
        };
    }

    private static SelectableTextBlock CreateInlineTextBlock(
        string content,
        double fontSize,
        double lineHeight,
        IBrush defaultBrush,
        FontWeight defaultWeight)
    {
        var tb = new SelectableTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            LineHeight = lineHeight,
            FontSize = fontSize,
            FontWeight = defaultWeight,
            Foreground = defaultBrush
        };

        var inlines = tb.Inlines;
        if (inlines is null)
        {
            tb.Text = content;
            return tb;
        }

        var lastIndex = 0;
        foreach (Match match in InlineTokenRegex().Matches(content))
        {
            if (match.Index > lastIndex)
            {
                inlines.Add(new Run(content[lastIndex..match.Index]));
            }

            var token = match.Value;
            if (token.Length >= 2 && token[0] == '`' && token[^1] == '`')
            {
                inlines.Add(new Run($" {token[1..^1]} ")
                {
                    Background = BgInlineCodeBrush,
                    Foreground = AccentBlueBrush,
                    FontSize = Math.Max(11.0, fontSize - 0.5)
                });
            }
            else if (token.Length >= 4 && token.StartsWith("**", StringComparison.Ordinal) && token.EndsWith("**", StringComparison.Ordinal))
            {
                inlines.Add(new Run(token[2..^2])
                {
                    FontWeight = FontWeight.Bold,
                    Foreground = TextPrimaryBrush
                });
            }
            else if (token.Length >= 2 && token[0] == '*' && token[^1] == '*')
            {
                inlines.Add(new Run(token[1..^1])
                {
                    FontStyle = FontStyle.Italic
                });
            }
            else
            {
                inlines.Add(new Run(token));
            }

            lastIndex = match.Index + match.Length;
        }

        if (lastIndex < content.Length)
        {
            inlines.Add(new Run(content[lastIndex..]));
        }

        return tb;
    }

    private Border CreateCodeBlockCard(string language, string code)
    {
        var headerText = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(language) ? "code" : language.Trim(),
            FontSize = 11,
            Foreground = TextSecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center
        };

        var copyLabel = new TextBlock
        {
            Text = "Copy",
            FontSize = 11,
            Foreground = TextPrimaryBrush
        };

        var copyIcon = new SvgIcon
        {
            IconName = "copy",
            Width = 12,
            Height = 12,
            Foreground = TextSecondaryBrush
        };

        var copyContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            Children = { copyIcon, copyLabel }
        };

        var copyBtn = new Button
        {
            Content = copyContent,
            Padding = new Thickness(8, 3),
            Height = 24,
            CornerRadius = new CornerRadius(4),
            Background = BgInlineCodeBrush,
            BorderBrush = BorderMainBrush,
            BorderThickness = new Thickness(1)
        };

        copyBtn.Click += async (_, _) =>
        {
            try
            {
                var topLevel = TopLevel.GetTopLevel(this);
                if (topLevel?.Clipboard is not null)
                {
                    await topLevel.Clipboard.SetTextAsync(code);
                    copyLabel.Text = "Copied";
                    copyIcon.IconName = "check";
                    copyIcon.Foreground = AccentGreenBrush;
                    await Task.Delay(1500);
                    copyLabel.Text = "Copy";
                    copyIcon.IconName = "copy";
                    copyIcon.Foreground = TextSecondaryBrush;
                }
            }
            catch
            {
                // Abaikan error akses clipboard
            }
        };

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto")
        };
        Grid.SetColumn(headerText, 0);
        Grid.SetColumn(copyBtn, 1);
        headerGrid.Children.Add(headerText);
        headerGrid.Children.Add(copyBtn);

        var headerBorder = new Border
        {
            Background = BgHeaderBrush,
            BorderBrush = BorderMainBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 5),
            Child = headerGrid
        };

        var codeViewer = new SelectableTextBlock
        {
            Text = code,
            FontSize = 12,
            LineHeight = 19,
            TextWrapping = TextWrapping.NoWrap,
            Foreground = TextPrimaryBrush
        };

        var codeScroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Padding = new Thickness(12, 10),
            Content = codeViewer
        };

        var stack = new StackPanel();
        stack.Children.Add(headerBorder);
        stack.Children.Add(codeScroller);

        return new Border
        {
            Background = BgCodeBrush,
            BorderBrush = BorderMainBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Child = stack
        };
    }

    private readonly record struct MarkdownSegment(bool IsCodeBlock, string Language, string Content);

    private static List<MarkdownSegment> ParseSegments(string text)
    {
        var result = new List<MarkdownSegment>();
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        var proseBuffer = new StringBuilder();
        var codeBuffer = new StringBuilder();
        var inCode = false;
        var currentLang = string.Empty;

        foreach (var line in lines)
        {
            var trimmedStart = line.TrimStart();
            if (trimmedStart.StartsWith("```", StringComparison.Ordinal))
            {
                if (!inCode)
                {
                    if (proseBuffer.Length > 0)
                    {
                        result.Add(new MarkdownSegment(false, string.Empty, proseBuffer.ToString()));
                        proseBuffer.Clear();
                    }

                    inCode = true;
                    currentLang = trimmedStart[3..].Trim();
                }
                else
                {
                    result.Add(new MarkdownSegment(true, currentLang, codeBuffer.ToString().TrimEnd('\n')));
                    codeBuffer.Clear();
                    inCode = false;
                    currentLang = string.Empty;
                }

                continue;
            }

            if (inCode)
            {
                if (codeBuffer.Length > 0)
                {
                    codeBuffer.Append('\n');
                }
                codeBuffer.Append(line);
            }
            else
            {
                if (proseBuffer.Length > 0)
                {
                    proseBuffer.Append('\n');
                }
                proseBuffer.Append(line);
            }
        }

        if (inCode && codeBuffer.Length > 0)
        {
            result.Add(new MarkdownSegment(true, currentLang, codeBuffer.ToString()));
        }
        else if (proseBuffer.Length > 0)
        {
            result.Add(new MarkdownSegment(false, string.Empty, proseBuffer.ToString()));
        }

        return result;
    }
}
