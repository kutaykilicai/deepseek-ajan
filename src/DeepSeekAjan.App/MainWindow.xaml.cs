using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DeepSeekAjan.Core;

namespace DeepSeekAjan.App;

public partial class MainWindow : Window, IAgentEvents, IToolHost
{
    const string AttachmentMarker = "\n\n[Ek dosya: ";

    readonly ConversationStore _store = new(Path.Combine(ConversationStore.DefaultRoot, "chats"));
    readonly ObservableCollection<Conversation> _chats = new();
    readonly List<string> _attachments = new();
    readonly DispatcherTimer _renderTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    readonly Dictionary<string, (Expander Row, TextBlock Header)> _toolRows = new();

    AppSettings _settings = AppSettings.Load();
    string _apiKey = AppSettings.LoadKey();
    Conversation _current = new();
    CancellationTokenSource? _run;

    // The assistant block being streamed into.
    MarkdownView? _liveView;
    readonly StringBuilder _liveText = new();
    TextBlock? _liveReasoning;
    bool _dirty;

    public MainWindow()
    {
        InitializeComponent();
        ChatList.ItemsSource = _chats;
        foreach (var c in _store.LoadAll()) _chats.Add(c);
        (_settings.Reasoning ? ThinkMode : FastMode).IsChecked = true;
        _renderTimer.Tick += (_, _) => FlushLive();
        Drop += OnDrop;
        DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        StateChanged += (_, _) => Root.Margin = WindowState == WindowState.Maximized ? new Thickness(8) : new Thickness(0);
        InputBindings.Add(new KeyBinding(new RelayCommand(() => NewChat_Click(this, new RoutedEventArgs())), Key.N, ModifierKeys.Control));
        Loaded += (_, _) =>
        {
            Input.Focus();
            if (_apiKey.Length == 0) ShowSettings();
            else _ = new ChatClient(CurrentModel()).WarmUpAsync();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyBackdrop();
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!.AddHook(WndProc);
    }

    void ApplyBackdrop()
    {
        if (Theme.ApplyBackdrop(this)) Background = Brushes.Transparent;
        else SetResourceReference(BackgroundProperty, "WindowFallback");
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_SETTINGCHANGE = 0x001A;
        if (msg == WM_SETTINGCHANGE && lParam != IntPtr.Zero && System.Runtime.InteropServices.Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet")
        {
            Theme.Apply();
            ApplyBackdrop();
        }
        return IntPtr.Zero;
    }

    ModelSettings CurrentModel() => new(_settings.BaseUrl, _settings.Model, _apiKey);

    // ---------------- Sending ----------------

    async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (_run != null) { _run.Cancel(); return; }
        await SendAsync();
    }

    void Input_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            if (_run == null) _ = SendAsync();
        }
    }

    void Input_TextChanged(object sender, TextChangedEventArgs e) => Placeholder.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    async Task SendAsync()
    {
        var text = Input.Text.Trim();
        if (text.Length == 0 && _attachments.Count == 0) return;
        if (_apiKey.Length == 0) { ShowSettings(); return; }

        var content = new StringBuilder(text.Length > 0 ? text : "Ekteki dosyalara bak.");
        foreach (var a in _attachments) content.Append("\n\n").Append(a);
        Input.Clear();
        _attachments.Clear();
        AttachmentPanel.Children.Clear();
        AttachmentPanel.Visibility = Visibility.Collapsed;

        if (_current.Messages.Count == 0)
        {
            _current.Title = ConversationStore.TitleFrom(text.Length > 0 ? text : "Dosya");
            _chats.Insert(0, _current);
            ChatList.SelectedItem = _current;
            ChatTitle.Text = _current.Title;
        }
        var user = ChatMessage.User(content.ToString());
        _current.Messages.Add(user);
        AddUserBubble(user.Content!);
        Save();

        _run = new CancellationTokenSource();
        SetRunning(true);
        var tools = new Tools(this);
        var agent = new Agent(new ChatClient(CurrentModel()), tools);
        try
        {
            await agent.RunAsync(_current, this, ThinkMode.IsChecked == true, _run.Token);
        }
        catch (OperationCanceledException) { AddNote("Durduruldu."); }
        catch (Exception ex) { AddNote(ex is System.Net.Http.HttpRequestException ? ex.Message : "Hata: " + ex.Message); }
        finally
        {
            FlushLive();
            _renderTimer.Stop();
            _liveView = null;
            _liveReasoning = null;
            _run.Dispose();
            _run = null;
            SetRunning(false);
            Save();
            Input.Focus();
        }
    }

    void SetRunning(bool running)
    {
        SendGlyph.Text = running ? "\uE71A" : "\uE74A";
        SendButton.ToolTip = running ? "Durdur" : "Gönder (Enter)";
        NewChatButton.IsEnabled = ChatList.IsEnabled = !running;
    }

    void Save()
    {
        if (_current.Messages.Count == 0) return;
        _store.Save(_current);
        var i = _chats.IndexOf(_current);
        if (i > 0) { _chats.Move(i, 0); }
    }

    // ---------------- IAgentEvents ----------------

    public void OnAssistantStart() { _liveView = null; _liveReasoning = null; _liveText.Clear(); }

    public void OnContent(string delta)
    {
        if (_liveView == null)
        {
            _liveText.Clear();
            _liveView = new MarkdownView { Margin = new Thickness(0, 4, 0, 6) };
            AddAnimated(_liveView);
            _renderTimer.Start();
        }
        _liveText.Append(delta);
        _dirty = true;
    }

    public void OnReasoning(string delta)
    {
        if (_liveReasoning == null)
        {
            var (row, body) = ReasoningRow("");
            _liveReasoning = body;
            AddAnimated(row);
        }
        _liveReasoning.Text += delta;
    }

    public void OnToolStart(ToolCall call)
    {
        FlushLive();
        _liveView = null;
        _liveReasoning = null;
        var (row, header) = ToolRow(call, null);
        _toolRows[call.Id] = (row, header);
        AddAnimated(row);
    }

    public void OnToolEnd(ToolCall call, string result)
    {
        if (!_toolRows.TryGetValue(call.Id, out var t)) return;
        header(t.Header, call, result);
        t.Row.Content = ResultBox(result);
        static void header(TextBlock h, ToolCall c, string r) => h.Text = ToolSummary(c) + (r.StartsWith("Hata") || r.StartsWith("Kullanıcı") ? "  ·  " + FirstLine(r) : "");
    }

    void FlushLive()
    {
        if (!_dirty || _liveView == null) return;
        _dirty = false;
        bool atBottom = Scroller.VerticalOffset >= Scroller.ScrollableHeight - 40;
        _liveView.SetMarkdown(_liveText.ToString());
        if (atBottom) Scroller.ScrollToEnd();
    }

    // ---------------- IToolHost ----------------

    public Task<bool> ConfirmAsync(ConfirmRequest request, CancellationToken ct)
    {
        FlushLive();
        _liveView = null;
        var tcs = new TaskCompletionSource<bool>();
        var card = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(14), Margin = new Thickness(0, 6, 0, 8) };
        card.SetResourceReference(Border.BackgroundProperty, "Surface");
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = request.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        panel.Children.Add(request.Kind == ConfirmKind.WriteFile ? DiffView(request.Detail) : CodeBox(request.Detail));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var no = new Button { Content = "Reddet", Margin = new Thickness(0, 0, 8, 0), Style = (Style)FindResource("Ghost") };
        var yes = new Button { Content = request.Kind == ConfirmKind.WriteFile ? "Yaz" : "Çalıştır", Style = (Style)FindResource("Strong") };
        var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        void Done(bool ok)
        {
            buttons.Children.Clear();
            status.Text = ok ? "Onaylandı" : "Reddedildi";
            buttons.Children.Add(status);
            tcs.TrySetResult(ok);
        }
        no.Click += (_, _) => Done(false);
        yes.Click += (_, _) => Done(true);
        buttons.Children.Add(no);
        buttons.Children.Add(yes);
        panel.Children.Add(buttons);
        card.Child = panel;
        AddAnimated(card);
        Scroller.ScrollToEnd();
        ct.Register(() => Dispatcher.BeginInvoke(() => { if (!tcs.Task.IsCompleted) Done(false); }));
        Activate();
        return tcs.Task;
    }

    public void OpenWithShell(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    // ---------------- Message views ----------------

    void AddAnimated(FrameworkElement el)
    {
        EmptyState.Visibility = Visibility.Collapsed;
        el.Opacity = 0;
        var move = new TranslateTransform(0, 8);
        el.RenderTransform = move;
        Messages.Children.Add(el);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        Scroller.ScrollToEnd();
    }

    void AddUserBubble(string content)
    {
        var cut = content.IndexOf(AttachmentMarker, StringComparison.Ordinal);
        var text = cut >= 0 ? content[..cut] : content;
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(80, 10, 0, 6) };
        if (cut >= 0)
        {
            var chips = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 4) };
            foreach (var part in content[cut..].Split(AttachmentMarker, StringSplitOptions.RemoveEmptyEntries))
                chips.Children.Add(Chip(Path.GetFileName(part[..Math.Max(0, part.IndexOf(']'))]), null));
            stack.Children.Add(chips);
        }
        var bubble = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 12, 8), HorizontalAlignment = HorizontalAlignment.Right };
        bubble.SetResourceReference(Border.BackgroundProperty, "Surface");
        bubble.Child = new TextBox
        {
            Text = text, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, TextWrapping = TextWrapping.Wrap,
            FontSize = 14.5, Padding = new Thickness(0),
        };
        ((TextBox)bubble.Child).SetResourceReference(ForegroundProperty, "Text");
        stack.Children.Add(bubble);
        AddAnimated(stack);
    }

    void AddNote(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(0, 4, 0, 6) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        AddAnimated(t);
    }

    (Expander Row, TextBlock Body) ReasoningRow(string text)
    {
        var body = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        body.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        var row = new Expander { Header = new TextBlock { Text = "Düşünce", FontSize = 12.5 }, Content = body, Style = (Style)FindResource("Row"), Margin = new Thickness(-6, 2, 0, 2) };
        return (row, body);
    }

    (Expander Row, TextBlock Header) ToolRow(ToolCall call, string? result)
    {
        var header = new TextBlock { Text = ToolSummary(call) + (result == null ? "  …" : ""), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 700 };
        var row = new Expander
        {
            Header = header, Style = (Style)FindResource("Row"), Margin = new Thickness(-6, 1, 0, 1),
            Content = result == null ? null : ResultBox(result),
        };
        return (row, header);
    }

    static string ToolSummary(ToolCall c)
    {
        string arg = "";
        try
        {
            using var d = System.Text.Json.JsonDocument.Parse(c.Function.Arguments);
            var first = d.RootElement.EnumerateObject().FirstOrDefault();
            if (first.Value.ValueKind != System.Text.Json.JsonValueKind.Undefined) arg = first.Value.ToString();
        }
        catch (System.Text.Json.JsonException) { }
        var label = c.Function.Name switch
        {
            "read_file" => "Dosya okundu", "write_file" => "Dosya yazma", "list_dir" => "Klasör listelendi",
            "search_files" => "Dosya arandı", "open_file" => "Açıldı", "web_search" => "Web'de arandı",
            "fetch_url" => "Sayfa okundu", "run_powershell" => "Komut", _ => c.Function.Name,
        };
        arg = arg.Replace('\n', ' ');
        return arg.Length > 0 ? $"{label} · {(arg.Length > 90 ? arg[..90] + "…" : arg)}" : label;
    }

    static string FirstLine(string s) { var l = s.Split('\n')[0]; return l.Length > 80 ? l[..80] + "…" : l; }

    TextBox ResultBox(string result) => CodeBox(result.Length > 4000 ? result[..4000] + "\n…" : result, 260);

    TextBox CodeBox(string text, double maxHeight = 320)
    {
        var box = new TextBox
        {
            Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), FontSize = 12.5,
            MaxHeight = maxHeight, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10, 8, 10, 8),
        };
        box.SetResourceReference(FontFamilyProperty, "MonoFont");
        box.SetResourceReference(BackgroundProperty, "Surface");
        box.SetResourceReference(ForegroundProperty, "Text");
        box.Template = RoundedTextBoxTemplate();
        return box;
    }

    static ControlTemplate? _roundedTemplate;
    static ControlTemplate RoundedTextBoxTemplate()
    {
        if (_roundedTemplate != null) return _roundedTemplate;
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        border.AppendChild(host);
        return _roundedTemplate = new ControlTemplate(typeof(TextBox)) { VisualTree = border };
    }

    FrameworkElement DiffView(string diff)
    {
        var panel = new StackPanel();
        foreach (var line in diff.Split('\n').Take(1500))
        {
            var t = new TextBlock { Text = line, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(8, 1, 8, 1) };
            t.SetResourceReference(FontFamilyProperty, "MonoFont");
            if (line.StartsWith("+ ")) t.SetResourceReference(TextBlock.BackgroundProperty, "DiffAdd");
            else if (line.StartsWith("- ")) t.SetResourceReference(TextBlock.BackgroundProperty, "DiffDel");
            else t.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            panel.Children.Add(t);
        }
        var sv = new ScrollViewer { Content = panel, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var b = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(0, 6, 0, 6), Child = sv, ClipToBounds = true };
        b.SetResourceReference(Border.BackgroundProperty, "Pane");
        return b;
    }

    Border Chip(string name, Action? remove)
    {
        var chip = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 3, remove == null ? 9 : 4, 3), Margin = new Thickness(0, 0, 6, 4) };
        chip.SetResourceReference(Border.BackgroundProperty, remove == null ? "Surface" : "Pane");
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = "\uE8A5", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), FontFamily = (FontFamily)FindResource("IconFont") });
        sp.Children.Add(new TextBlock { Text = name, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
        if (remove != null)
        {
            var x = new Button { Content = "\uE711", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 9, Padding = new Thickness(5, 3, 5, 3), Margin = new Thickness(4, 0, 0, 0), Style = (Style)FindResource("Ghost") };
            x.Click += (_, _) => remove();
            sp.Children.Add(x);
        }
        chip.Child = sp;
        return chip;
    }

    // Inner scroll areas keep the wheel while they can scroll; everything else scrolls the chat.
    void Scroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null && d != Scroller; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is ScrollViewer inner && inner.ScrollableHeight > 0)
            {
                bool canMove = e.Delta > 0 ? inner.VerticalOffset > 0 : inner.VerticalOffset < inner.ScrollableHeight;
                if (canMove) return;
            }
        }
        Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - e.Delta);
        e.Handled = true;
    }

    // ---------------- Attachments ----------------

    void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        foreach (var f in files)
        {
            var text = File.Exists(f) ? Attachments.Format(f) : null;
            if (text == null) { AddNote($"Eklenemedi (metin dosyası değil ya da çok büyük): {Path.GetFileName(f)}"); continue; }
            _attachments.Add(text);
            Border? chip = null;
            chip = Chip(Path.GetFileName(f), () => { _attachments.Remove(text); AttachmentPanel.Children.Remove(chip); if (_attachments.Count == 0) AttachmentPanel.Visibility = Visibility.Collapsed; });
            AttachmentPanel.Children.Add(chip);
        }
        AttachmentPanel.Visibility = _attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Input.Focus();
    }

    // ---------------- Chats ----------------

    void NewChat_Click(object sender, RoutedEventArgs e)
    {
        if (_run != null) return;
        _current = new Conversation();
        ChatList.SelectedItem = null;
        ShowConversation();
    }

    void ChatList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_run != null || ChatList.SelectedItem is not Conversation c || c == _current) return;
        _current = c;
        ShowConversation();
    }

    void DeleteChat_Click(object sender, RoutedEventArgs e)
    {
        if (_run != null || ChatList.SelectedItem is not Conversation c) return;
        _store.Delete(c.Id);
        _chats.Remove(c);
        if (c == _current) NewChat_Click(sender, e);
    }

    void ShowConversation()
    {
        Messages.Children.Clear();
        _toolRows.Clear();
        ChatTitle.Text = _current.Title;
        EmptyState.Visibility = _current.Messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var results = _current.Messages.Where(m => m.Role == "tool" && m.ToolCallId != null).GroupBy(m => m.ToolCallId!).ToDictionary(g => g.Key, g => g.First().Content ?? "");
        foreach (var m in _current.Messages)
        {
            if (m.Role == "user") AddUserBubble(m.Content ?? "");
            else if (m.Role == "assistant")
            {
                if (!string.IsNullOrEmpty(m.Reasoning)) AddAnimated(ReasoningRow(m.Reasoning).Row);
                if (!string.IsNullOrWhiteSpace(m.Content)) { var v = new MarkdownView { Margin = new Thickness(0, 4, 0, 6) }; v.SetMarkdown(m.Content); AddAnimated(v); }
                foreach (var call in m.ToolCalls ?? new()) AddAnimated(ToolRow(call, results.GetValueOrDefault(call.Id, "")).Row);
            }
        }
        Dispatcher.BeginInvoke(() => Scroller.ScrollToEnd(), DispatcherPriority.Loaded);
        Input.Focus();
    }

    void Mode_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _settings.Reasoning = ThinkMode.IsChecked == true;
        _settings.Save();
    }

    // ---------------- Settings ----------------

    void Settings_Click(object sender, RoutedEventArgs e) => ShowSettings();

    void ShowSettings()
    {
        KeyBox.Password = "";
        KeyHint.Text = _apiKey.Length > 0
            ? "Kayıtlı bir anahtar var. Değiştirmek için yenisini yaz, boş bırakırsan aynısı kalır."
            : "Anahtar Windows'un kendi şifrelemesiyle (DPAPI) bu kullanıcıya özel saklanır.";
        ModelBox.Text = _settings.Model;
        BaseUrlBox.Text = _settings.BaseUrl;
        SettingsOverlay.Visibility = Visibility.Visible;
        SettingsOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
        KeyBox.Focus();
    }

    void SettingsCancel_Click(object sender, RoutedEventArgs e) => SettingsOverlay.Visibility = Visibility.Collapsed;

    void SettingsSave_Click(object sender, RoutedEventArgs e)
    {
        if (KeyBox.Password.Trim().Length > 0)
        {
            AppSettings.SaveKey(KeyBox.Password);
            _apiKey = KeyBox.Password.Trim();
            KeyBox.Password = "";
        }
        _settings.Model = ModelBox.Text.Trim().Length > 0 ? ModelBox.Text.Trim() : ModelSettings.DefaultModel;
        _settings.BaseUrl = BaseUrlBox.Text.Trim().Length > 0 ? BaseUrlBox.Text.Trim() : ModelSettings.DefaultBaseUrl;
        _settings.Save();
        SettingsOverlay.Visibility = Visibility.Collapsed;
        Input.Focus();
    }
}

sealed class RelayCommand : ICommand
{
    readonly Action _run;
    public RelayCommand(Action run) => _run = run;
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => _run();
}
