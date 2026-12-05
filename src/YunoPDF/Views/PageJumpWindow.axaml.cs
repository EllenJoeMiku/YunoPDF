using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using YunoPDF.ViewModels;

namespace YunoPDF.Views;

/// <summary>
/// 数字键盘跳页（屏幕左下/右下角的页码芯片点击后弹出）。
///
/// 为什么不用 TextBox + 系统软键盘：
///  • Windows 平板软键盘会顶起整个窗口，把阅读区挤变形；
///  • 数字键盘只需要 10 个键，自绘更快、更符合"触控优先"；
///  • 键位 56×56，拇指可达，且避开系统键盘的焦点问题。
/// </summary>
public partial class PageJumpWindow : Window
{
    private readonly MainViewModel _vm;
    private string _buffer = string.Empty;

    public PageJumpWindow()
    {
        InitializeComponent();
        _vm = null!;
    }

    public PageJumpWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;

        TotalText.Text = vm.PageCount.ToString();
        BuildKeypad();
        Refresh();

        CloseButton.Click += (_, _) => Close();
        GoButton.Click += (_, _) => Commit();
        PrevToggle.Click += (_, _) => TogglePrev();

        KeyDown += OnKeyDown;
        PopupChrome.Attach(this);
    }

    private void BuildKeypad()
    {
        // 1..9，最后一行：清除 / 0 / 退格
        for (int i = 1; i <= 9; i++)
        {
            int digit = i;
            Keypad.Children.Add(MakeKey(digit.ToString(), () => Append(digit.ToString())));
        }

        Keypad.Children.Add(MakeKey("C", Clear, "key"));
        Keypad.Children.Add(MakeKey("0", () => Append("0")));
        Keypad.Children.Add(MakeKey("\uE894", Backspace, "key"));
    }

    private Button MakeKey(string label, Action action, string extraClass = "key")
    {
        var isGlyph = label.Length == 1 && label[0] >= '\uE000';

        var content = new TextBlock
        {
            Text = label,
            FontSize = isGlyph ? 15 : 21,
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (isGlyph)
        {
            content.Classes.Add("glyph");
            content.FontSize = 15;
        }

        var button = new Button
        {
            Content = content,
            Margin = new Avalonia.Thickness(4),
            MinHeight = 56,
            MinWidth = 56,
            CornerRadius = new Avalonia.CornerRadius(14),
            Background = this.FindResource("HoverFillBrush") as Avalonia.Media.IBrush,
            BorderBrush = this.FindResource("ToolbarStrokeBrush") as Avalonia.Media.IBrush,
            BorderThickness = new Avalonia.Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };

        button.Classes.Add(extraClass);
        button.Click += (_, _) => action();
        return button;
    }

    private void Append(string digit)
    {
        if (_buffer.Length >= 5) return;
        if (_buffer == "0") _buffer = string.Empty;
        _buffer += digit;
        Refresh();
    }

    private void Backspace()
    {
        if (_buffer.Length > 0) _buffer = _buffer[..^1];
        Refresh();
    }

    private void Clear()
    {
        _buffer = string.Empty;
        Refresh();
    }

    private void Refresh()
    {
        InputText.Text = string.IsNullOrEmpty(_buffer) ? _vm.PageNumber.ToString() : _buffer;
        GoButton.IsEnabled = _vm.PageCount > 0;
    }

    private void TogglePrev() => _vm.PageNumber = Math.Max(1, _vm.PageNumber - 1);

    private void Commit()
    {
        int target = int.TryParse(string.IsNullOrEmpty(_buffer) ? InputText.Text : _buffer, out var v)
            ? v
            : _vm.PageNumber;

        _vm.PageNumber = Math.Clamp(target, 1, Math.Max(1, _vm.PageCount));
        Close();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.D0 or Key.NumPad0: Append("0"); e.Handled = true; break;
            case Key.D1 or Key.NumPad1: Append("1"); e.Handled = true; break;
            case Key.D2 or Key.NumPad2: Append("2"); e.Handled = true; break;
            case Key.D3 or Key.NumPad3: Append("3"); e.Handled = true; break;
            case Key.D4 or Key.NumPad4: Append("4"); e.Handled = true; break;
            case Key.D5 or Key.NumPad5: Append("5"); e.Handled = true; break;
            case Key.D6 or Key.NumPad6: Append("6"); e.Handled = true; break;
            case Key.D7 or Key.NumPad7: Append("7"); e.Handled = true; break;
            case Key.D8 or Key.NumPad8: Append("8"); e.Handled = true; break;
            case Key.D9 or Key.NumPad9: Append("9"); e.Handled = true; break;
            case Key.Back: Backspace(); e.Handled = true; break;
            case Key.Escape: Close(); e.Handled = true; break;
            case Key.Enter: Commit(); e.Handled = true; break;
        }
    }
}