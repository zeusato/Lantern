using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Net;
using System.Net.Http;
using Lantern.App;
using Lantern.Core;
using static Lantern.App.App;

internal sealed partial class UiHarness : Application
{
    private static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private int passed;
    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Private)!.GetValue(owner)!;
    private static object? Call(object owner, string name, params object[] args) => owner.GetType().GetMethod(name, Private)!.Invoke(owner, args);
    private static void SetApp(string name, object value) => typeof(App).GetProperty(name, BindingFlags.Public | BindingFlags.Static)!.SetValue(null, value);
    private void Check(bool value, string name) { if (!value) throw new Exception(name); Console.WriteLine("PASS UI: " + name); passed++; }
    private static async Task Until(Func<bool> test, string name)
    {
        var end = DateTime.UtcNow.AddSeconds(8);
        while (!test()) { if (DateTime.UtcNow > end) throw new TimeoutException(name); await Task.Delay(60); }
    }
    private static void Snapshot(FrameworkElement element, string path)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32); bitmap.Render(element);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var file = File.Create(path); encoder.Save(file);
    }
    private static IEnumerable<T> Visuals<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) { var child = VisualTreeHelper.GetChild(parent, i); if (child is T value) yield return value; foreach (var value2 in Visuals<T>(child)) yield return value2; }
    }
    private static byte[] Pixels(BitmapSource image)
    {
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0); var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4]; converted.CopyPixels(pixels, converted.PixelWidth * 4, 0); return pixels;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr handle);

    private static void ActivateFixture(Window window)
    {
        window.Hide(); window.Show();
        // Re-show only the QA host after owned fixture windows close; no user window is touched.
        window.Activate();
        SetFocus(new System.Windows.Interop.WindowInteropHelper(window).Handle);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr window);
    // Isolated fixture host: production startup/password handling is not altered or shipped with a bypass.
    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args.FirstOrDefault() == "--update-cache") { await RunUpdateCache(); return; }
        if (e.Args.FirstOrDefault() == "--contacts") { await RunContactDirectoryUi(e.Args.ElementAtOrDefault(1)); return; }
        if (e.Args.FirstOrDefault() == "--games") { await RunGamesUi(e.Args.ElementAtOrDefault(1)); return; }
        if (e.Args.FirstOrDefault() == "--network-backup") { await RunNetworkBackupUi(e.Args.ElementAtOrDefault(1)); return; }
        if (e.Args.FirstOrDefault() == "--composer-menus") { await RunComposerMenus(); return; }
        if (e.Args.FirstOrDefault() == "--stickers") { await RunStickerUi(e.Args.ElementAtOrDefault(1)); return; }
        if (e.Args.FirstOrDefault() == "--rich-polls") { await RunRichPollUi(e.Args.ElementAtOrDefault(1)); return; }
        if (e.Args.FirstOrDefault() == "--pins-emoji") { await RunPinsAndEmoji(e.Args.ElementAtOrDefault(1)); return; }
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var checkDesktop = e.Args.FirstOrDefault() == "--tray-display";
        var checkPreviews = e.Args.FirstOrDefault() == "--link-previews";
        var liveLink = e.Args.FirstOrDefault() == "--live-link" ? new Uri(e.Args[1]) : null;
        var trayOnly = checkDesktop || e.Args.FirstOrDefault() == "--tray";
        var rootArgument = checkPreviews || liveLink is not null ? null : trayOnly ? e.Args.ElementAtOrDefault(1) : e.Args.FirstOrDefault();
        var root = Path.GetFullPath(rootArgument ?? Path.Combine(Path.GetTempPath(), "Lantern-ui-" + Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root);
        var workspace = Path.Combine(root, "workspace");
        SetApp("DataDirectory", workspace); SetApp("TestMode", true); SetApp("Settings", new AppSettings { Name = "Linh · Kiểm thử", Onboarded = true, Theme = "light", AutoUpdates = false, MessageToasts = false });
        SetApp("Vault", WorkspaceVault.Create(workspace, "synthetic QA password only")); ApplyTheme("light");
        using (var seed = new LocalStore(workspace, Vault)) seed.SavePeer(new Peer { Id = new string('c', 64), Name = "Hội thoại khác", Trusted = true, Address = "127.0.0.1" });
        MainWindow? window = null;
        try
        {
            using var remoteIdentity = new Identity(Path.Combine(root, "remote"), "Minh Anh"); using var remoteStore = new LocalStore(Path.Combine(root, "remote")); await using var remote = new PeerNode(remoteIdentity, remoteStore); await remote.StartAsync(0, false, true);
            window = checkPreviews ? new MainWindow(false, new LinkPreviews(new PreviewFixture(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aF0cAAAAASUVORK5CYII=")))) : new MainWindow();
            MainWindow = window; window.Show();
            var node = Field<PeerNode>(window, "node"); var store = Field<LocalStore>(window, "store");
            await Until(() => node.Port > 0, "Main window load");
            await node.ConnectAsync("127.0.0.1", remote.Port, remoteIdentity.Id); await Until(() => remote.IsConnected(node.Identity.Id), "UI peer connect"); await node.TrustAsync(remoteIdentity.Id); await remote.TrustAsync(node.Identity.Id);
            if (checkPreviews || liveLink is not null)
            {
                if (liveLink is null) await CheckChatPreviews(window, node, remote, e.Args.ElementAtOrDefault(1));
                else await CheckLiveLink(window, node, remote, liveLink);
                var closedPreview = new TaskCompletionSource(); window.Closed += (_, _) => closedPreview.TrySetResult();
                window.Close(); await closedPreview.Task.WaitAsync(TimeSpan.FromSeconds(8));
                Vault.Dispose(); Shutdown(0); return;
            }
            if (trayOnly)
            {
                Settings.CloseToTray = true;
                using var owner = ProfileInstance.OpenOrActivate(workspace, () => Dispatcher.BeginInvoke(window.RestoreFromTray))
                    ?? throw new InvalidOperationException("Tray fixture profile already in use.");
                var desktopSamples = checkDesktop ? await SetUpTrayDisplay(window) : null;
                window.Activate();
                window.WindowState = WindowState.Maximized;
                if (desktopSamples is not null)
                {
                    Call(window, "ShowContact", remoteIdentity.Id);
                    await Until(() => desktopSamples.Any(s => ReadPixel(s.Location) != s.Color), "Chat covers the sampled monitor");
                }
                var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                var trayIcon = Field<object>(window, "tray");
                var menu = Field<System.Windows.Forms.ContextMenuStrip>(trayIcon, "menu");
                var media = new Window { Owner = window, ShowActivated = false, ShowInTaskbar = false };
                var mediaWindows = Field<List<Window>>(window, "mediaWindows");
                mediaWindows.Add(media);
                bool hiddenBeforeMediaClose = false;
                media.Closing += (_, _) => hiddenBeforeMediaClose = !IsWindowVisible(handle);
                media.Closed += (_, _) => mediaWindows.Remove(media);
                media.Show();
                SystemCommands.CloseWindow(window);
                await Until(() => !window.IsVisible && !IsWindowVisible(handle), "Maximized window hides after Windows close command");
                Check(hiddenBeforeMediaClose && mediaWindows.Count == 0, "Native chat window is hidden before media cleanup");
                await remote.SendTextAsync(node.Identity.Id, "Tin nhắn dưới khay");
                await Until(() => store.UnreadCount() == 1 && Field<int>(trayIcon, "lastCount") == 1, "Receive while hidden");
                Check(node.IsConnected(remoteIdentity.Id), "Hidden session stays connected and updates its tray badge");
                if (desktopSamples is not null)
                {
                    await remote.SetConversationRulesAsync(node.Identity.Id, true, true);
                    await Until(() => node.ConversationRules(remoteIdentity.Id).CaptureProtected, "Capture policy received while hidden");
                    await CheckTrayDisplay(desktopSamples);
                }
                menu.Items.Cast<System.Windows.Forms.ToolStripItem>().Single(item => item.Text == "Mở Lantern").PerformClick();
                await Until(() => IsWindowVisible(handle) && ((FrameworkElement)window.FindName("Shell")).IsVisible, "Tray menu restores original chat window");
                Check(window.WindowState == WindowState.Maximized, "Reopened window retains its maximized state");
                if (desktopSamples is not null) Check(ScreenCaptureProtection.IsProtected(window), "Restored chat applies the capture restriction received in the tray");
                SystemCommands.CloseWindow(window);
                await Until(() => !IsWindowVisible(handle), "Hide restored window again");
                if (desktopSamples is not null) await CheckTrayDisplay(desktopSamples);
                await LaunchSameProfile(workspace);
                await Until(() => IsWindowVisible(handle), "Launching Lantern restores the original hidden window");
                Check(node.IsConnected(remoteIdentity.Id), "A second launch keeps the same connected chat session");
                Call(window, "LockApp");
                SystemCommands.CloseWindow(window);
                await Until(() => !IsWindowVisible(handle), "Hide locked session");
                await LaunchSameProfile(workspace);
                await Until(() => IsWindowVisible(handle) && Visuals<LoginView>(window).Any(view => view.IsVisible), "Second launch restores the locked session");
                Check(((FrameworkElement)window.FindName("Shell")).Visibility == Visibility.Collapsed, "Relaunching a locked profile still requires its password");
                SystemCommands.CloseWindow(window);
                await Until(() => !IsWindowVisible(handle), "Hide session before tray exit");
                var exited = new TaskCompletionSource();
                window.Closed += (_, _) => exited.TrySetResult();
                menu.Items.Cast<System.Windows.Forms.ToolStripItem>().Single(item => item.Text == "Thoát Lantern").PerformClick();
                await exited.Task.WaitAsync(TimeSpan.FromSeconds(8));
                Check(Field<bool>(trayIcon, "disposed"), "Tray exit closes the hidden session and removes its icon");
                Vault.Dispose(); Shutdown(); return;
            }
            window.WindowState = WindowState.Minimized; await Task.Delay(200);
            var first = await remote.SendTextAsync(node.Identity.Id, "Chào Linh 👋 Cùng xem bản thiết kế nhé! https://example.com/design");
            await Until(() => store.UnreadCount() == 1, "Minimized unread"); await Task.Delay(350);
            var tray = Field<object>(window, "tray"); Check(Field<int>(tray, "lastCount") == 1, "Tray updates while main window is minimized");
            Check(window.TaskbarItemInfo.Overlay is not null && window.TaskbarItemInfo.Description.Contains("1 tin"), "Taskbar icon shows the unread badge while minimized");
            var list = (ListBox)window.FindName("ContactsList"); Check(list.Items.OfType<ContactRow>().Single(r => r.Id == remoteIdentity.Id).Unread == 1, "Conversation row shows unread count");
            Vault.SetConversationPassword(remoteIdentity.Id, "synthetic conversation password");
            Check(Vault.VerifyConversation(remoteIdentity.Id, "synthetic conversation password"), "Synthetic conversation credential verifies");
            Field<HashSet<string>>(window, "unlockedConversations").Add(remoteIdentity.Id);
            window.WindowState = WindowState.Normal; window.Activate(); Call(window, "Refresh");
            Call(window, "ShowContact", remoteIdentity.Id);
            await Until(() => store.UnreadCount() == 0, "Visible read count");
            await Until(() => window.TaskbarItemInfo.Overlay is null, "Taskbar badge clears"); Check(true, "Reading all messages clears the taskbar badge");
            Call(window, "ShowContact", new string('c', 64));
            Call(window, "ShowContact", remoteIdentity.Id);
            Check(Field<HashSet<string>>(window, "unlockedConversations").Contains(remoteIdentity.Id) && ((RichComposer)window.FindName("Composer")).IsEnabled, "Conversation remains unlocked when switching away and back");
            node.SetPeerAlias(remoteIdentity.Id, "Minh Anh · Thiết kế"); Call(window, "Refresh");
            Check(((TextBlock)window.FindName("ChatTitle")).Text == "Minh Anh · Thiết kế", "Local alias appears in chat header");
            var composer = (RichComposer)window.FindName("Composer"); composer.Text = "Chào :) "; Check(composer.Text == "Chào 🙂 ", "Composer replaces completed emoticons");
            await Task.Delay(80); Check(composer.IsKeyboardFocused, "Selecting an unlocked conversation focuses the composer automatically");
            var messageMenu = (ContextMenu)Call(window, "MessageMenu", store.Message(first.Id)!)!;
            Check(messageMenu.Items.OfType<MenuItem>().Select(i => (string)i.Header).SequenceEqual(new[] { "Trả lời", "Chia sẻ", "Copy tin nhắn", "Ghim tin nhắn", "Chọn nhiều tin nhắn", "Xóa chỉ ở phía tôi" }), "Message context menu exposes the requested actions");
            messageMenu.Items.OfType<MenuItem>().Single(i => (string)i.Header == "Ghim tin nhắn").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(store.PinnedMessages(remoteIdentity.Id).Contains(first.Id), "Pinning a message persists the selected message");
            var conversationMenu = (ContextMenu)Call(window, "ConversationMenu", list.Items.OfType<ContactRow>().Single(r => r.Id == remoteIdentity.Id))!;
            Check(conversationMenu.Items.OfType<MenuItem>().Select(i => (string)i.Header).SequenceEqual(new[] { "Ghim hội thoại", "Phân loại", "Thêm vào nhóm", "Xóa hội thoại" }), "Conversation context menu exposes the requested actions");
            conversationMenu.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var categories = conversationMenu.Items.OfType<MenuItem>().Single(i => (string)i.Header == "Phân loại");
            categories.Items.OfType<MenuItem>().Single(i => (string)i.Header == "Công việc").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(store.Preference(remoteIdentity.Id) is { Pinned: true, Category: "Công việc" }, "Conversation pins and category choices persist locally");
            var offlineId = new string('c', 64); store.SavePreference(new() { Id = offlineId, Pinned = true });
            store.SaveMessage(new ChatMessage { ConversationId = offlineId, Outgoing = true, Text = "newer offline fixture", Time = DateTimeOffset.UtcNow.AddMinutes(1) }); Call(window, "Refresh");
            Check(list.Items.OfType<ContactRow>().First().Id == remoteIdentity.Id, "Offline conversations remain below online conversations even with a newer message and pin");
            await node.SetConversationRulesAsync(remoteIdentity.Id, true, false); Call(window, "Refresh");
            Check(ScreenCaptureProtection.IsProtected(window), "A protected conversation enables native Windows capture exclusion");
            Check(!((ContextMenu)Call(window, "MessageMenu", store.Message(first.Id)!)!).Items.OfType<MenuItem>().Single(i => (string)i.Header == "Chia sẻ").IsEnabled, "Forwarding is disabled in the context menu when the log forbids it");
            var protectedViewer = new Window { Owner = window, Width = 180, Height = 120, Content = new TextBlock { Text = "protected fixture" } };
            Call(window, "ProtectOwnedWindow", protectedViewer, remoteIdentity.Id); protectedViewer.Show();
            Check(ScreenCaptureProtection.IsProtected(protectedViewer), "Owned content windows receive the same capture exclusion"); protectedViewer.Close(); ActivateFixture(window);
            list.SelectedItem = list.Items.OfType<ContactRow>().Single(r => r.Id == offlineId);
            Check(!ScreenCaptureProtection.IsProtected(window), "Switching to an ordinary log removes capture exclusion");
            Call(window, "ShowContact", remoteIdentity.Id);
            await node.SetConversationRulesAsync(remoteIdentity.Id, false, true); Call(window, "Refresh");
            var avatarPixels = new byte[400 * 200 * 4];
            for (int y = 0; y < 200; y++) for (int x = 0; x < 400; x++) { int pos = (y * 400 + x) * 4; avatarPixels[pos + (x < 200 ? 2 : 0)] = 255; avatarPixels[pos + 3] = 255; }
            var avatarEditor = new AvatarEditor(BitmapSource.Create(400, 200, 96, 96, PixelFormats.Bgra32, null, avatarPixels, 1600));
            var croppedAvatar = avatarEditor.Export(); var avatarImage = AvatarImages.Get(croppedAvatar)!;
            Check(avatarImage.PixelWidth == 192 && avatarImage.PixelHeight == 192, "Profile editor exports a square avatar from a landscape image");
            var pan = Field<Canvas>(avatarEditor, "viewport"); for (int step = 0; step < 20; step++) pan.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), Environment.TickCount, Key.Right) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            var shiftedAvatar = avatarEditor.Export(); var shiftedPixels = Pixels(AvatarImages.Get(shiftedAvatar)!);
            Check(shiftedAvatar != croppedAvatar && shiftedPixels[0] == 255 && shiftedPixels[2] == 0, "Moving the crop selects the requested region and clamps to the image edge");
            Visuals<Slider>(avatarEditor).Single().Value = 2; Check(AvatarImages.Get(avatarEditor.Export()) is { PixelWidth: 192, PixelHeight: 192 }, "Zoom preserves the square output dimensions");
            _ = Dispatcher.InvokeAsync(() => { Snapshot(window, Path.Combine(root, "avatar-crop.png")); InAppDialog.CancelAll(window); }, System.Windows.Threading.DispatcherPriority.Background);
            InAppDialog.Show(window, "Cắt ảnh đại diện", avatarEditor, "Dùng ảnh này", width: 410);
            await node.UpdateAvatarAsync(croppedAvatar); await Until(() => remote.FindPeer(node.Identity.Id)?.Avatar == croppedAvatar, "Avatar sync");
            await remote.UpdateAvatarAsync(shiftedAvatar); await Until(() => node.FindPeer(remoteIdentity.Id)?.Avatar == shiftedAvatar, "Peer avatar sync"); Call(window, "Refresh");
            Check(store.Avatar == croppedAvatar && remoteStore.Peers().Single(p => p.Id == node.Identity.Id).Avatar == croppedAvatar && ((Image)window.FindName("DetailAvatar")).Source is not null && list.Items.OfType<ContactRow>().Single(r => r.Id == remoteIdentity.Id).AvatarSource is not null, "Avatars persist and appear in profiles and the conversation list");
            await remote.UpdateAvatarAsync(""); await Until(() => node.FindPeer(remoteIdentity.Id)?.Avatar == "", "Avatar removal sync"); Check(true, "Removing a profile picture synchronizes to peers");
            Call(window, "BeginReply", store.Message(first.Id)!); composer.Text = "Em nhận rồi :D"; await (Task)Call(window, "SendMessage")!;
            await Until(() => remoteStore.Messages().Any(m => m.ReplyToId == first.Id && m.Text == "Em nhận rồi 😃"), "Quoted emoji delivery"); Check(true, "Reply composer sends quote and expands trailing emoticon");
            await (Task)Call(window, "ToggleReaction", first.Id, "❤️")!; await Until(() => remoteStore.Message(first.Id)!.Reactions.ContainsKey(node.Identity.Id), "UI reaction delivery"); Check(true, "Reaction button updates remote message");
            Call(window, "Refresh");
            MessageReactions LiveReactions() => Visuals<MessageReactions>(((Panel)window.FindName("MessagesPanel")).Children.OfType<FrameworkElement>().Single(view => view.Tag as string == first.Id)).Single();
            var liveDock = LiveReactions(); var liveTrigger = Visuals<Button>(liveDock).Single(button => button.Name == "ReactionTrigger");
            liveTrigger.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.MouseEnterEvent });
            var reactionPalette = Field<Popup>(liveDock, "palette");
            Check(reactionPalette.IsOpen, "Hovering the reaction trigger opens emoji choices without a click");
            liveTrigger.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.MouseLeaveEvent });
            await Task.Delay(750); Check(reactionPalette.IsOpen, "Reaction picker remains open beyond the old half-second deadline while crossing the gap");
            ((FrameworkElement)reactionPalette.Child).RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.MouseEnterEvent });
            await Task.Delay(1100); Check(reactionPalette.IsOpen, "Moving from reaction trigger into the padded palette cancels delayed hiding");
            reactionPalette.IsOpen = false;
            liveTrigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(reactionPalette.IsOpen, "Clicking the reaction trigger also opens emoji choices");
            await Task.Delay(60); Snapshot((FrameworkElement)reactionPalette.Child, Path.Combine(root, "reaction-picker.png"));
            Visuals<Button>(reactionPalette.Child).Single(button => button.Content is Image { Tag: "😂" }).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => remoteStore.Message(first.Id)!.Reactions.GetValueOrDefault(node.Identity.Id) == "😂", "New picker delivers reaction"); Check(true, "Bubble-edge reaction picker sends the selected colored emoji");
            Call(window, "Refresh");
            var summary = Visuals<Button>(LiveReactions()).Single(button => button.Name == "ReactionSummary");
            Check(summary.ToolTip is ToolTip { Placement: PlacementMode.Bottom, Content: string names } && names.Contains("Bạn"), "Reaction tooltip appears below the count and names the reactors");
            Exception? reactionFailure = null;
            _ = Dispatcher.InvokeAsync(() => {
                try {
                    var dialog = Visuals<Border>(window).Single(view => view.Name == "InAppDialog");
                    Check(remoteStore.Message(first.Id)!.Reactions.GetValueOrDefault(node.Identity.Id) == "😂" && Visuals<TextBlock>(dialog).Any(t => t.Text == "Bạn"), "Clicking the count opens the reactor list without removing a reaction");
                    Visuals<Button>(dialog).Single(b => b.Content is TextBlock t && t.Text.Contains("Gỡ cảm xúc")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                } catch (Exception ex) { reactionFailure = ex; InAppDialog.CancelAll(window); }
            }, System.Windows.Threading.DispatcherPriority.Background);
            summary.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); if (reactionFailure is not null) throw reactionFailure;
            await Until(() => remoteStore.Message(first.Id)!.Reactions.GetValueOrDefault(node.Identity.Id) == "", "Explicit removal action"); Check(true, "The explicit remove action clears only the user's reaction");
            var crowded = new MessageReactions(window, Enumerable.Range(0, 7).ToDictionary(i => "person" + i, _ => "👍"), "self", id => id, _ => Task.CompletedTask);
            var tooltip = (ToolTip)Visuals<Button>(crowded).Single(b => b.Name == "ReactionSummary").ToolTip;
            Check(((string)tooltip.Content).Split('\n').Length == 6 && !((string)tooltip.Content).Contains("person5"), "Reaction tooltip shows at most five names and a remaining count");
            await (Task)Call(window, "ToggleReaction", first.Id, "❤️")!;
            Call(window, "BeginMessageSelection", first.Id);
            Check(((Border)window.FindName("SelectionBar")).Visibility == Visibility.Visible && Field<HashSet<string>>(window, "selectedMessages").Contains(first.Id), "Multi-select shows inline controls and selects the invoked message");
            Check(Visuals<CheckBox>((Panel)window.FindName("MessagesPanel")).Any(box => box.IsChecked == true), "Messages expose checkboxes while selecting");
            Call(window, "CancelSelectionClick", window, new RoutedEventArgs());
            Check(((Border)window.FindName("SelectionBar")).Visibility == Visibility.Collapsed && store.Message(first.Id) is not null, "Cancelling message selection preserves history");
            Check(!((TextBlock)window.FindName("ChatSubtitle")).Text.Contains("127.0.0.1") && ((ListBox)window.FindName("ContactsList")).Items.Cast<ContactRow>().All(row => !row.Subtitle.Contains("127.0.0.1")), "Peer IP is absent from conversation rows and chat header");
            Check(((TextBlock)window.FindName("DetailStatus")).Text.Contains("127.0.0.1") && !((TextBlock)window.FindName("NetworkStatus")).Text.Contains("127.0.0.1"), "IP is visible only in the information pane, not the status bar");
            var pixels = new byte[64 * 48 * 4]; for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 100; pixels[i + 1] = 190; pixels[i + 2] = 35; pixels[i + 3] = 0; }
            var clipboardImage = BitmapSource.Create(64, 48, 96, 96, PixelFormats.Bgra32, null, pixels, 64 * 4);
            var normalized = ClipboardImages.NormalizeBitmap(clipboardImage);
            Check(Pixels(normalized).Take(4).SequenceEqual(new byte[] { 100, 190, 35, 255 }), "Zero-alpha clipboard bitmap preserves RGB and becomes visible");
            var premultiplied = BitmapSource.Create(64, 48, 96, 96, PixelFormats.Pbgra32, null, pixels, 64 * 4);
            Check(Pixels(ClipboardImages.NormalizeBitmap(premultiplied)).Take(4).SequenceEqual(new byte[] { 100, 190, 35, 255 }), "Invalid zero-alpha Pbgra32 is repaired before unpremultiplication");
            var legacy = Path.Combine(root, "fixture_Anh-dan-legacy.png"); var originalEncoder = new PngBitmapEncoder(); originalEncoder.Frames.Add(BitmapFrame.Create(clipboardImage)); using (var output = File.Create(legacy)) originalEncoder.Save(output);
            var originalBytes = File.ReadAllBytes(legacy); Check(Pixels(ClipboardImages.LoadLocal(legacy, 0))[3] == 255 && originalBytes.SequenceEqual(File.ReadAllBytes(legacy)), "Legacy clipboard image previews recover without rewriting original file");
            using (var png = new MemoryStream(originalBytes)) Check(Pixels(ClipboardImages.ReadPng(png))[3] == 0, "Explicit PNG clipboard data preserves intended transparency");
            await (Task)Call(window, "SendClipboardImage", normalized)!;
            await Until(() => remoteStore.Messages().Any(m => m.Kind == "image"), "Pasted image offer");
            var image = remoteStore.Messages().Last(m => m.Kind == "image"); await remote.AcceptFileAsync(image.Id); await Until(() => remoteStore.Message(image.Id)?.Status == "received", "Pasted image transfer");
            Check(File.Exists(remoteStore.Message(image.Id)!.FilePath), "Clipboard image follows normal PNG transfer and receipt");
            Check(Pixels(ClipboardImages.LoadLocal(remoteStore.Message(image.Id)!.FilePath, 0)).Take(4).SequenceEqual(new byte[] { 100, 190, 35, 255 }), "Received clipboard PNG retains visible colored pixels");
            // Shared-media thumbnails load only while visible. The information
            // sidebar now starts closed, so open it as a user would first.
            Call(window, "DetailsClick", window, new RoutedEventArgs()); window.UpdateLayout();
            Call(window, "Refresh"); Check(((Panel)window.FindName("SharedLinks")).Children.Count == 1 && ((Panel)window.FindName("SharedMedia")).Children.Count == 1, "Info panel separates shared links and media");
            var thumbnail = ((Panel)window.FindName("SharedMedia")).Children.OfType<MediaThumbnail>().Single(); await Until(() => Visuals<Image>(thumbnail).Any(view => view.Source is not null), "Thumbnail loads");
            Check(thumbnail.ActualWidth == thumbnail.ActualHeight && thumbnail.ActualWidth == 78, "Media panel displays square image thumbnails");
            var mediaPanel = (Panel)window.FindName("SharedMedia");
            var loadedBitmap = Visuals<Image>(thumbnail).Single(view => view.Source is not null).Source;
            var existingLink = ((Panel)window.FindName("SharedLinks")).Children[0];
            store.UpdateMessage(image.Id, value => { value.Status = "read"; value.Reactions["qa"] = "👍"; });
            await remote.SendTextAsync(node.Identity.Id, "Tin mới không tải lại media"); await Task.Delay(350); Call(window, "Refresh");
            Check(ReferenceEquals(mediaPanel.Children[0], thumbnail) && ReferenceEquals(Visuals<Image>(thumbnail).Single(view => view.Source is not null).Source, loadedBitmap) && ReferenceEquals(((Panel)window.FindName("SharedLinks")).Children[0], existingLink), "Text, read receipts and reactions preserve loaded media and link cards");
            Call(window, "Refresh"); Call(window, "Refresh");
            Check(ReferenceEquals(mediaPanel.Children[0], thumbnail), "Unchanged refreshes retain thumbnail controls");
            var pendingImage = new ChatMessage { ConversationId = remoteIdentity.Id, SenderId = remoteIdentity.Id, Kind = "image", FileName = "pending.png", FilePath = Path.Combine(root, "pending-thumbnail.png"), FileSize = originalBytes.Length, Status = "offered" };
            store.SaveMessage(pendingImage); Call(window, "Refresh");
            var placeholder = mediaPanel.Children[0];
            Check(mediaPanel.Children.Count == 2 && mediaPanel.Children.Contains(thumbnail), "New media inserts one tile without replacing existing thumbnails");
            File.Copy(legacy, pendingImage.FilePath); store.UpdateMessage(pendingImage.Id, value => value.Status = "received"); Call(window, "Refresh");
            Check(!ReferenceEquals(mediaPanel.Children[0], placeholder) && mediaPanel.Children.Contains(thumbnail), "Transfer completion replaces only the newly available thumbnail");
            store.DeleteMessages(remoteIdentity.Id, new HashSet<string> { pendingImage.Id }); Call(window, "Refresh");
            Check(mediaPanel.Children.Count == 1 && ReferenceEquals(mediaPanel.Children[0], thumbnail), "Deleted media removes only its own tile");
            ((Button)window.FindName("RefreshSharedButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(mediaPanel.Children.Count == 1 && !ReferenceEquals(mediaPanel.Children[0], thumbnail), "Manual refresh explicitly reloads shared content");
            var richText = EmojiAssets.MessageText("Chào 👋, cảm ơn ❤️!"); richText.SelectAll(); Check(EmojiAssets.SelectionText(richText.Selection.Start, richText.Selection.End) == "Chào 👋, cảm ơn ❤️!", "Copying a colored emoji message preserves original Unicode text");
            Uri? openedLink = null;
            const string linkedMessage = "Chào 👋 https://example.test/a?x=1&y=2, và www.example.org ❤️";
            var linkedText = EmojiAssets.MessageText(linkedMessage, uri => openedLink = uri);
            var hyperlinks = ((System.Windows.Documents.Paragraph)linkedText.Document.Blocks.FirstBlock).Inlines.OfType<System.Windows.Documents.Hyperlink>().ToArray();
            Check(linkedText.IsReadOnly && linkedText.IsDocumentEnabled && hyperlinks.Length == 2, "Chat renders enabled clickable hyperlinks inside read-only messages");
            var navigate = new System.Windows.Navigation.RequestNavigateEventArgs(hyperlinks[0].NavigateUri, "") { RoutedEvent = System.Windows.Documents.Hyperlink.RequestNavigateEvent };
            hyperlinks[0].RaiseEvent(navigate);
            Check(navigate.Handled && openedLink?.AbsoluteUri == "https://example.test/a?x=1&y=2", "Click navigation sends the exact URL to the browser action once");
            linkedText.SelectAll(); Check(EmojiAssets.SelectionText(linkedText.Selection.Start, linkedText.Selection.End) == linkedMessage, "Copy preserves original URL text, punctuation and colored emoji together");
            Check(Visuals<LinkPreviewCard>((Panel)window.FindName("MessagesPanel")).Any(card => card.Link.AbsoluteUri == "https://example.com/design"), "Received chat messages render a link card");
            var htmlPath = Path.Combine(root, "interactive.html");
            await File.WriteAllTextAsync(htmlPath, "<!doctype html><meta charset='utf-8'><title>HTML fixture</title><style>button { color: rgb(12,34,56) }</style><button id='counter'>0</button><script>document.body.dataset.started='yes';document.querySelector('button').onclick=e=>e.target.textContent=Number(e.target.textContent)+1;fetch('https://example.test/blocked').catch(()=>document.body.dataset.blocked='yes');</script>");
            var htmlOffer = await remote.OfferFileAsync(node.Identity.Id, htmlPath);
            await Until(() => store.Message(htmlOffer.Id) is not null, "HTML offer"); Call(window, "Refresh");
            Check(!File.Exists(store.Message(htmlOffer.Id)!.FilePath), "An offered HTML attachment is not downloaded before opening");
            var htmlBubble = ((Panel)window.FindName("MessagesPanel")).Children.OfType<FrameworkElement>().Single(view => view.Tag as string == htmlOffer.Id);
            Visuals<Button>(htmlBubble).Single(button => button.Content as string == "Mở HTML").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var htmlViews = Field<Dictionary<string, HtmlPreview>>(window, "htmlPreviews");
            await Until(() => htmlViews.TryGetValue(htmlOffer.Id, out var view) && view.Ready, "HTML background download and viewer");
            var htmlView = htmlViews[htmlOffer.Id];
            Check(store.Message(htmlOffer.Id)!.Status == "received" && await htmlView.Browser.CoreWebView2.ExecuteScriptAsync("document.body.dataset.started") == "\"yes\"", "One click downloads HTML, verifies the transfer and runs its JavaScript inside Lantern");
            Check(await htmlView.Browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('button').click();document.querySelector('button').textContent") == "\"1\"" && await htmlView.Browser.CoreWebView2.ExecuteScriptAsync("getComputedStyle(document.querySelector('button')).color") == "\"rgb(12, 34, 56)\"", "HTML preview renders CSS and supports interactive JavaScript");
            Check(await htmlView.Browser.CoreWebView2.ExecuteScriptAsync("document.body.dataset.blocked") == "\"yes\"" && !htmlView.Browser.CoreWebView2.Settings.AreHostObjectsAllowed && !htmlView.Browser.CoreWebView2.Settings.IsWebMessageEnabled, "HTML preview blocks Internet by default and exposes no app bridge");
            Check(!HtmlPreview.AllowsResource("file:///C:/private.txt", true) && !HtmlPreview.AllowsResource("javascript:alert(1)", true) && HtmlPreview.AllowsResource("https://example.com/script.js", true) && !HtmlPreview.AllowsResource("https://example.com/script.js", false), "Preview Internet option never grants local-file or external-protocol access");
            Call(window, "CloseMediaViews"); Check(htmlViews.Count == 0 && !htmlView.IsVisible, "Lock and conversation-switch cleanup closes the HTML viewer");
            Check(richText.Document.FontFamily.Source.Contains("Segoe UI") && richText.Document.FontSize == 14, "Colored emoji messages retain the app typography");
            var iconPixels = Pixels((BitmapSource)EmojiAssets.Icon("😀", 30).Source); Check(Enumerable.Range(0, iconPixels.Length / 4).Any(i => iconPixels[i * 4 + 3] > 100 && Math.Abs(iconPixels[i * 4] - iconPixels[i * 4 + 2]) > 40), "Packaged emoji assets contain actual color pixels");
            var fakeHost = new StackPanel(); var hover = new MessageActions(fakeHost, () => { });
            Check(hover.Visibility == Visibility.Collapsed, "Message action toolbar is hidden at rest");
            fakeHost.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.MouseEnterEvent }); Check(hover.Visibility == Visibility.Visible, "Hover reveals quote and reaction controls");
            fakeHost.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.MouseLeaveEvent }); Check(hover.Visibility == Visibility.Collapsed, "Leaving the message hides its actions");
            await remote.SetPresenceAsync("idle"); await Task.Delay(350); Check(list.Items.OfType<ContactRow>().Single(r => r.Id == remoteIdentity.Id).Presence == "idle", "Presence indicator receives idle state");
            await remote.SetPresenceAsync("dnd"); await Task.Delay(350); Check(list.Items.OfType<ContactRow>().Single(r => r.Id == remoteIdentity.Id).PresenceColor == "#D94A53", "Do-not-disturb indicator is red");
            var gallery = new StackPanel { Margin = new Thickness(20) };
            FrameworkElement Sample(string text, bool outgoing, bool reacted = false)
            {
                var message = new ChatMessage { ConversationId = remoteIdentity.Id, SenderId = outgoing ? node.Identity.Id : remoteIdentity.Id, Text = text, Outgoing = outgoing, Status = "delivered" };
                if (reacted) message.Reactions[node.Identity.Id] = "❤️";
                var view = (FrameworkElement)Call(window, "MessageBubble", message, false, false)!; gallery.Children.Add(view); return view;
            }
            var shortView = Sample("OK", false, true); var ownView = Sample("Em nhận rồi 👍", true, true); var emojiView = Sample("👍", false);
            var multilineView = Sample("Một dòng\nDòng thứ hai dài hơn", true); var longView = Sample(string.Concat(Enumerable.Repeat("Tin dài sẽ tự xuống dòng, không làm rộng cả bong bóng. ", 8)), false);
            var galleryWindow = new Window { Owner = window, Width = 640, Height = 680, Content = new ScrollViewer { Content = gallery, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } }; galleryWindow.Show(); galleryWindow.UpdateLayout();
            Border Bubble(FrameworkElement view) => Visuals<Border>(view).Single(b => b.Name == "MessageSurface");
            var shortBubble = Bubble(shortView); var ownBubble = Bubble(ownView); var longBubble = Bubble(longView);
            Check(shortBubble.ActualWidth < 160 && ownBubble.ActualWidth < 190 && Bubble(emojiView).ActualWidth < 160, "Short and emoji-only bubbles fit content plus the internal timestamp instead of filling the row");
            Check(shortBubble.ActualHeight < 75 && ownBubble.ActualHeight < 75 && Bubble(multilineView).ActualHeight < 100, "Text and metadata remain compact without accidental wrapping");
            Check(Visuals<TextBlock>(shortBubble).Any(view => view.Name == "MessageFooter") && shortBubble.IsAncestorOf(Visuals<TextBlock>(shortView).Single(v => v.Name == "MessageFooter")), "Time and delivery state live inside the bubble");
            var incomingLeft = shortBubble.TranslatePoint(new Point(), gallery).X; var outgoingRight = ownBubble.TranslatePoint(new Point(ownBubble.ActualWidth, 0), gallery).X;
            Check(Math.Abs(incomingLeft - 44) < 1 && Math.Abs(outgoingRight - gallery.ActualWidth) < 1, "Incoming bubbles leave room for the avatar and outgoing bubbles align right");
            Check(longBubble.ActualWidth <= 560 && longBubble.ActualHeight > ownBubble.ActualHeight * 2 && Bubble(multilineView).ActualHeight > ownBubble.ActualHeight, "Long text wraps at the maximum width and explicit newlines remain visible");
            var dock = Visuals<MessageReactions>(shortView).Single(); var dockPosition = dock.TranslatePoint(new Point(), shortBubble);
            Check(dockPosition.Y < shortBubble.ActualHeight && dockPosition.Y + dock.ActualHeight > shortBubble.ActualHeight && dock.Parent is Canvas, "Reaction count and picker sit on the lower bubble edge without a separate row");
            var shortHeight = shortBubble.ActualHeight; var longHeight = longBubble.ActualHeight;
            galleryWindow.Width = 360; galleryWindow.UpdateLayout(); Check(longBubble.ActualWidth <= gallery.ActualWidth - 30 + 1 && longBubble.ActualHeight > longHeight && shortBubble.ActualHeight == shortHeight, "Bubbles reflow without clipping when the window narrows"); galleryWindow.Width = 640; galleryWindow.UpdateLayout();
            Snapshot(galleryWindow, Path.Combine(root, "bubble-layout.png")); galleryWindow.Close(); window.Activate();
            var compactGallery = new StackPanel { Margin = new Thickness(20) };
            FrameworkElement CompactSample(string text, bool outgoing, bool previous, bool next, string status = "read")
            {
                var message = new ChatMessage { ConversationId = remoteIdentity.Id, SenderId = outgoing ? node.Identity.Id : remoteIdentity.Id, SenderName = "Minh Anh", GroupId = "sample", Text = text, Outgoing = outgoing, Status = status };
                var view = (FrameworkElement)Call(window, "MessageBubble", message, previous, next)!; compactGallery.Children.Add(view); return view;
            }
            var groupedFirst = CompactSample("Có cần em gửi thêm bản thiết kế không?", false, false, true);
            CompactSample("Có gì cứ nhắn em nhé 👋", false, true, false);
            CompactSample("Em nhận được rồi", true, false, true);
            CompactSample("Để em kiểm tra và gửi lại nhé", true, true, false);
            var pendingMiddle = CompactSample("Tin đang chờ gửi vẫn có trạng thái riêng", true, true, true, "queued");
            Check(Visuals<TextBlock>(compactGallery).Count(view => view.Name == "MessageFooter") == 2 && Visuals<TextBlock>(pendingMiddle).Any(view => view.Name == "MessagePendingStatus"), "Only group tails show time/read status while pending messages retain feedback");
            Check(groupedFirst.Margin.Bottom == 5, "Messages in the same group use a compact five-pixel gap");
            var compactWindow = new Window { Owner = window, Width = 720, Height = 430, Content = compactGallery }; compactWindow.SetResourceReference(Window.BackgroundProperty, "CanvasBrush"); compactWindow.Show(); compactWindow.UpdateLayout(); Snapshot(compactWindow, Path.Combine(root, "chat-grouped.png")); compactWindow.Close(); window.Activate();
            var badgeView = new Image { Source = TaskbarBadge.Create(100), Width = 64, Height = 64 }; badgeView.Measure(new Size(64, 64)); badgeView.Arrange(new Rect(0, 0, 64, 64)); Snapshot(badgeView, Path.Combine(root, "taskbar-badge.png"));
            Snapshot(window, Path.Combine(root, "chat-light.png"));
            var chatPanel = (Panel)window.FindName("MessagesPanel"); var messageView = chatPanel.Children.OfType<FrameworkElement>().First(view => view.Tag as string == first.Id); var heightBefore = messageView.ActualHeight;
            messageView.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.MouseEnterEvent }); window.UpdateLayout(); Check(messageView.ActualHeight == heightBefore, "Hover toolbar overlays the message without adding a row");
            ((ScrollViewer)window.FindName("ChatScroll")).ScrollToHome(); await Task.Delay(80); Snapshot(window, Path.Combine(root, "chat-hover.png"));
            Call(window, "EmojiClick", window, new RoutedEventArgs()); await Task.Delay(100); var popup = Field<Popup>(window, "emojiPopup"); Check(popup.IsOpen, "Emoji picker opens"); Snapshot((FrameworkElement)popup.Child, Path.Combine(root, "emoji-picker.png")); popup.IsOpen = false;
            composer.Text = "Kiểm tra menu"; composer.SelectAll();
            var formatting = (Panel)window.FindName("FormattingToolbar"); if (formatting.Visibility != Visibility.Visible) Call(window, "FormatClick", window, new RoutedEventArgs());
            var controls = Field<Dictionary<string, Button>>(window, "formatControls");
            foreach (var name in new[] { "size", "color" })
            {
                composer.Focus(); composer.SelectAll(); controls[name].RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(150);
                Call(window, "Refresh"); await Task.Delay(150);
                Check(controls[name].ContextMenu.IsOpen, "Formatting " + name + " menu stays open after click and refresh");
                var choice = controls[name].ContextMenu.Items.OfType<MenuItem>().ElementAt(name == "size" ? 2 : 1); choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); controls[name].ContextMenu.IsOpen = false;
                Check(name == "size" ? Equals(composer.Selection.GetPropertyValue(System.Windows.Documents.TextElement.FontSizeProperty), 18d) : (composer.Selection.GetPropertyValue(System.Windows.Documents.TextElement.ForegroundProperty) as SolidColorBrush)?.Color == (Color)ColorConverter.ConvertFromString("#D64242"), "Formatting " + name + " selection applies to the original text selection");
            }
            ApplyTheme("dark"); Call(window, "Refresh"); window.UpdateLayout();
            var visibleDocument = Visuals<RichTextBox>(chatPanel).First().Document;
            Check(((SolidColorBrush)visibleDocument.Foreground).Color == ((SolidColorBrush)Resources["TextBrush"]).Color, "Message document foreground follows dark theme"); Snapshot(window, Path.Combine(root, "chat-dark.png")); ApplyTheme("light"); Call(window, "Refresh");
            ((Button)window.FindName("HeaderLockButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Check(!composer.IsEnabled, "Header lock immediately protects the conversation");
            var infoTabs = (TabControl)window.FindName("InfoTabs"); var detailContent = (FrameworkElement)window.FindName("DetailsContent"); var detailLock = (FrameworkElement)window.FindName("DetailsLocked");
            window.UpdateLayout(); Check(!infoTabs.IsEnabled && detailContent.Visibility == Visibility.Collapsed && detailLock.Visibility == Visibility.Visible && !((Button)window.FindName("ShareContactButton")).IsEnabled && !((Button)window.FindName("ConversationPasswordButton")).IsEnabled, "Locked conversations hide and disable the entire information pane");
            Check(((Panel)window.FindName("SharedMedia")).Children.Count == 0 && ((Panel)window.FindName("SharedFiles")).Children.Count == 0 && ((Panel)window.FindName("SharedLinks")).Children.Count == 0 && ((TextBox)window.FindName("MessageSearch")).Text.Length == 0, "Locking clears shared content and search text immediately");
            Exception? protectionFailure = null;
            _ = Dispatcher.InvokeAsync(() =>
            {
                var details = Windows.OfType<Window>().Single(w => w.Title == "Thông tin hội thoại");
                try { Check(!infoTabs.IsEnabled && !detailContent.IsVisible && detailLock.IsVisible, "Detached compact information pane remains protected"); }
                catch (Exception ex) { protectionFailure = ex; }
                details.Close();
            }, System.Windows.Threading.DispatcherPriority.Background);
            Call(window, "CompactDetails"); if (protectionFailure is not null) throw protectionFailure;
            _ = Dispatcher.InvokeAsync(() =>
            {
                var unlockDialog = Visuals<Border>(window).Single(view => view.Name == "InAppDialog");
                try
                {
                    Check(Windows.Count == 1, "Conversation password opens inside the existing app window");
                    var secret = Visuals<PasswordBox>(unlockDialog).Single(); Check(secret.IsKeyboardFocused, "Conversation unlock automatically focuses the password input");
                    Snapshot(window, Path.Combine(root, "conversation-unlock.png")); secret.Password = "wrong conversation password";
                    Visuals<Button>(unlockDialog).Single(button => button.Content as string == "Mở khóa").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(InAppDialog.IsOpen(window) && !infoTabs.IsEnabled, "Wrong conversation password keeps the in-app prompt and information locked"); secret.Password = "synthetic conversation password";
                    Visuals<Button>(unlockDialog).Single(button => button.Content as string == "Mở khóa").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception ex) { protectionFailure = ex; InAppDialog.CancelAll(window); }
            }, System.Windows.Threading.DispatcherPriority.Background);
            bool conversationUnlocked = (bool)Call(window, "TryUnlockConversation")!; if (protectionFailure is not null) throw protectionFailure;
            Check(conversationUnlocked && infoTabs.IsEnabled && detailContent.IsVisible && !detailLock.IsVisible, "Correct conversation password restores access to every information tab");
            ((Button)window.FindName("HeaderLockButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await remote.SendTextAsync(node.Identity.Id, "Tin mới khi đang khóa"); await Until(() => store.UnreadCount() == 1 && Field<int>(tray, "lastCount") == 1, "Locked incoming badge"); Check(true, "Locked conversation keeps incoming message unread");
            Check(!Settings.MessageToasts && new AppSettings().MessageToasts && new AppSettings().MessageToastMode == "private", "Saved opt-out remains while new settings enable private notifications");
            Exception? settingsFailure = null;
            _ = Dispatcher.BeginInvoke(() =>
            {
                var dialog = Visuals<Border>(window).Single(view => view.Name == "InAppDialog");
                try
                {
                    var mode = Visuals<ComboBox>(dialog).Single(combo => combo.Items.Count == 2);
                    Check(!mode.IsEnabled && mode.Items.Cast<string>().SequenceEqual(new[] { "Hiện người gửi và nội dung", "Chỉ báo có tin nhắn mới" }), "Settings offer both toast modes and respect saved opt-out");
                    var enable = Visuals<CheckBox>(dialog).Single(box => box.Content as string == "Hiện thông báo Windows khi có tin nhắn mới"); enable.IsChecked = true; enable.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); mode.SelectedIndex = 1;
                    var closeToTray = Visuals<CheckBox>(dialog).Single(box => box.Content as string == "Đóng cửa sổ xuống khay hệ thống"); Check(closeToTray.IsChecked == false, "Close-to-tray setting defaults to off"); closeToTray.IsChecked = true;
                    var startup = Visuals<CheckBox>(dialog).Single(box => box.Content as string == "Khởi động cùng Windows"); Check(startup.IsChecked == true, "Windows startup option defaults on"); startup.IsChecked = false;
                    var colors = Visuals<RadioButton>(dialog).Where(button => button.GroupName == "ColorPalette").ToArray();
                    Check(colors.Length == 5 && colors.Select(button => (string)button.Tag).Distinct().Count() == 5, "Settings show all five named color blocks without a dropdown");
                    colors.Single(button => (string)button.Tag == "violet").IsChecked = true;
                    Check(Settings.ColorTheme == "violet" && Codec.Decode<AppSettings>(File.ReadAllText(Path.Combine(workspace, "settings.json"))).ColorTheme == "violet", "Choosing a color applies and persists immediately before saving the profile");
                    Check(colors.Count(button => button.IsChecked == true) == 1, "Exactly one color block remains selected");
                    var darkMode = Visuals<RadioButton>(dialog).Single(button => button.GroupName == "AppearanceMode" && (string)button.Tag == "dark"); darkMode.IsChecked = true;
                    Check(Settings.Theme == "dark" && ((SolidColorBrush)Current.Resources["AccentBrush"]).Color == (Color)ColorConverter.ConvertFromString(ColorThemes.Get("violet").DarkAccent), "Appearance mode changes the whole app immediately");
                    colors[0].BringIntoView(); window.UpdateLayout(); Snapshot(dialog, Path.Combine(root, "theme-blocks.png"));
                    Snapshot(dialog, Path.Combine(root, "toast-settings.png"));
                    ApplyTheme("dark"); Snapshot(dialog, Path.Combine(root, "settings-dark.png"));
                    var settingsScroll = Visuals<ScrollViewer>(dialog).First(); settingsScroll.ScrollToBottom(); Snapshot(dialog, Path.Combine(root, "settings-bottom.png"));
                    var originalHeight = window.Height; window.Height = window.MinHeight; window.UpdateLayout(); Snapshot(dialog, Path.Combine(root, "settings-compact.png")); window.Height = originalHeight; ApplyTheme("light");
                    Visuals<Button>(dialog).Single(button => button.Content as string == "Lưu thay đổi").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception ex) { settingsFailure = ex; InAppDialog.CancelAll(window); }
            });
            Call(window, "SettingsClick", window, new RoutedEventArgs());
            if (settingsFailure is not null) throw settingsFailure;
            Check(Settings.MessageToasts && Settings.MessageToastMode == "private", "Saving settings applies the private toast mode");
            Check(Settings.CloseToTray && Codec.Decode<AppSettings>(File.ReadAllText(Path.Combine(workspace, "settings.json"))).CloseToTray, "Close-to-tray choice is saved to disk");
            Check(!Settings.StartWithWindows && Settings.ColorTheme == "violet" && Codec.Decode<AppSettings>(File.ReadAllText(Path.Combine(workspace, "settings.json"))).ColorTheme == "violet", "Startup opt-out and color palette are persisted");
            Check(WindowsStartup.Command(@"C:\Program Files\Lantern\Lantern.exe") == "\"C:\\Program Files\\Lantern\\Lantern.exe\"", "Windows startup command safely quotes a path containing spaces");
            Exception? mobileFailure = null;
            _ = Dispatcher.InvokeAsync(() =>
            {
                var dialog = Visuals<Border>(window).Single(view => view.Name == "InAppDialog");
                try
                {
                    Check(Windows.Count == 1 && Field<MobileServer>(window, "mobile").Port > 0, "Mobile device management is embedded and starts only after PC login");
                    Check(Visuals<Button>(dialog).Single(button => button.Content as string == "＋ Ghép đôi iPhone · Bản web").IsEnabled, "A fresh PC can start web pairing without manual relay configuration");
                    Check(Visuals<Expander>(dialog).Any(view => view.Header as string == "Nâng cao" && !view.IsExpanded), "Manual relay settings are optional and collapsed");
                    _ = Dispatcher.InvokeAsync(() =>
                    {
                        try
                        {
                            var qr = Visuals<Border>(window).Single(view => view.Tag as string == "Ghép đôi điện thoại");
                            Check(Visuals<Image>(qr).Single().Source is BitmapSource { PixelWidth: > 200 }, "Pairing renders a real QR image in the app");
                            Snapshot(window, Path.Combine(root, "mobile-qr.png"));
                            Visuals<Button>(qr).Single(button => button.Content as string == "Đóng mã QR").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                        catch (Exception ex) { mobileFailure = ex; InAppDialog.CancelAll(window); }
                    }, System.Windows.Threading.DispatcherPriority.Background);
                    Visuals<Button>(dialog).Single(button => button.Content as string == "＋ Ghép đôi điện thoại bằng QR").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Visuals<Button>(dialog).Single(button => button.Content as string == "Xong").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception ex) { mobileFailure = ex; InAppDialog.CancelAll(window); }
            }, System.Windows.Threading.DispatcherPriority.Background);
            Call(window, "MobileSettings"); if (mobileFailure is not null) throw mobileFailure;
            ApplyTheme("dark"); Call(window, "Refresh"); Snapshot(window, Path.Combine(root, "chat-locked-dark.png"));
            using var previewService = new LinkPreviews(new PreviewFixture(File.ReadAllBytes(remoteStore.Message(image.Id)!.FilePath)));
            var previewCard = new LinkPreviewCard(new Uri("https://example.test/design"), previewService, () => { });
            var previewWindow = new Window { Owner = window, Content = previewCard, Width = 290, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner }; previewWindow.Show();
            await Until(() => Visuals<Image>(previewCard).Any(view => view.Source is not null), "OG image loads");
            Check(Visuals<TextBlock>(previewCard).Any(view => view.Text == "Thiết kế & màu sắc"), "Link cards show Open Graph image and decoded title"); Snapshot(previewCard, Path.Combine(root, "link-preview.png")); previewWindow.Close();
            if (e.Args.Length > 1) { var actualBytes = File.ReadAllBytes(e.Args[1]); Check(Pixels(ClipboardImages.LoadLocal(e.Args[1], 0))[3] == 255 && actualBytes.SequenceEqual(File.ReadAllBytes(e.Args[1])), "Reported clipboard image recovers without changing the user's original file"); }
            if (e.Args.Length > 2) { var videoThumb = await Task.Run(() => ShellThumbnail.Load(e.Args[2])); Check(videoThumb is { PixelWidth: > 0, PixelHeight: > 0 }, "Windows creates a real MP4 video thumbnail"); }
            Settings.MessageToasts = false;
            Field<HashSet<string>>(window, "unlockedConversations").Add(remoteIdentity.Id); ActivateFixture(window); await Task.Delay(100); Call(window, "Refresh");
            await Until(() => store.UnreadCount() == 0, "Read before hiding");
            var autoImage = await remote.OfferFileAsync(node.Identity.Id, remoteStore.Message(image.Id)!.FilePath);
            await Until(() => store.Message(autoImage.Id)?.Status == "received", "Incoming image auto-download");
            await Until(() => ((Panel)window.FindName("MessagesPanel")).Children.OfType<FrameworkElement>().Where(view => view.Tag as string == autoImage.Id).Any(view => Visuals<Image>(view).Any(picture => picture.Source is BitmapSource)), "Incoming image displays"); Check(true, "Received images automatically download and render in the chat without accepting");
            await Until(() => store.UnreadCount() == 0, "Visible auto image read");
            window.Close(); await Until(() => !window.IsVisible, "Hide chat to tray"); Check(!Field<bool>(window, "closing") && node.IsConnected(remoteIdentity.Id), "Close button hides to tray while keeping the peer connected");
            await remote.SendTextAsync(node.Identity.Id, "Tin nhận khi chạy dưới tray"); await Until(() => store.UnreadCount() == 1 && Field<int>(tray, "lastCount") == 1, "Hidden receive"); Check(true, "Hidden app receives messages and updates unread tray badge");
            Call(window, "RestoreFromTray"); await Until(() => window.IsVisible && store.UnreadCount() == 0, "Tray restore"); Check(composer.IsEnabled, "Opening from tray restores the same unlocked session");
            Call(window, "LockApp"); await Task.Delay(100); Check(Windows.Count == 1 && Visuals<LoginView>(window).Count() == 1, "Locking the app shows an embedded login with only one taskbar window"); window.Close();
            await Until(() => !window.IsVisible, "Hide locked window to tray"); Check(Field<bool>(window, "appLocking") && node.IsConnected(remoteIdentity.Id), "Closing the unlock prompt hides the app and keeps it locked");
            ActivateFixture(window); Call(window, "RestoreFromTray"); await Task.Delay(100);
            var login = Visuals<LoginView>(window).Single();
            Check(login.IsVisible && ((FrameworkElement)window.FindName("Shell")).Visibility == Visibility.Collapsed, "Restoring a locked tray session requires the password again");
            var secret = Visuals<PasswordBox>(login).Single(); await Until(() => secret.IsKeyboardFocused, "Restored login keyboard focus"); Check(secret.IsKeyboardFocused, "App unlock automatically focuses the password input");
            Check(Visuals<TextBlock>(login).Any(block => block.Text == $"Chào mừng\n{Settings.Name} trở lại."), "Login greeting shows the account display name"); Snapshot(window, Path.Combine(root, "login-greeting.png")); secret.Password = "wrong workspace password";
            Visuals<Button>(login).Single(button => button.Content as string == "Mở khóa").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => Visuals<TextBlock>(login).Any(block => block.Foreground == Brushes.IndianRed && block.Text.Length > 0), "Wrong password rejected");
            Check(Field<bool>(window, "appLocking") && ((FrameworkElement)window.FindName("Shell")).Visibility == Visibility.Collapsed, "Wrong app password cannot reveal chat");
            await Until(() => Visuals<Button>(login).Single(button => button.Content as string == "Mở khóa").IsEnabled, "Password retry available"); secret.Password = "synthetic QA password only";
            Visuals<Button>(login).Single(button => button.Content as string == "Mở khóa").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => !Field<bool>(window, "appLocking"), "App password accepted");
            Check(window.IsVisible && !Field<bool>(window, "appLocking"), "Real password verification unlocks the restored session");
            window.Close();
            var closed = new TaskCompletionSource(); window.Closed += (_, _) => closed.TrySetResult();
            Field<System.Windows.Forms.ContextMenuStrip>(tray, "menu").Items.Cast<System.Windows.Forms.ToolStripItem>().Single(item => item.Text == "Thoát Lantern").PerformClick(); await closed.Task.WaitAsync(TimeSpan.FromSeconds(8));
            await Until(() => !remote.IsConnected(node.Identity.Id), "Exit disconnects peer"); Check(Field<bool>(tray, "disposed"), "Tray Exit really closes the hidden window, disconnects and removes the icon"); window = null;
            Settings.CloseToTray = false; Vault.Dispose(); window = new MainWindow(requireLogin: true); MainWindow = window; window.Show(); ActivateFixture(window); await Task.Delay(120);
            Check(Field<PeerNode>(window, "node") is null && Windows.Count == 1 && Visuals<LoginView>(window).Single().IsVisible, "Cold startup stays in one window and does not start networking before authentication");
            var startupHandle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            var startupLogin = Visuals<LoginView>(window).Single(); var startupPassword = Visuals<PasswordBox>(startupLogin).Single(); await Until(() => startupPassword.IsKeyboardFocused, "Cold startup keyboard focus"); Check(startupPassword.IsKeyboardFocused, "Cold startup automatically focuses the password field");
            startupPassword.Password = "synthetic QA password only"; Visuals<Button>(startupLogin).Single(button => button.Content as string == "Mở khóa").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => Field<PeerNode>(window, "node") is { Port: > 0 }, "Second startup"); Check(new System.Windows.Interop.WindowInteropHelper(window).Handle == startupHandle && Windows.Count == 1 && !Visuals<LoginView>(window).Any(), "Successful startup login reuses the same native app window");
            var closedDefault = new TaskCompletionSource(); window.Closed += (_, _) => closedDefault.TrySetResult(); window.Close(); await closedDefault.Task.WaitAsync(TimeSpan.FromSeconds(8)); Check(true, "Close button exits normally when close-to-tray is disabled"); window = null;
            Vault.Dispose(); SetApp("DataDirectory", Path.Combine(root, "new-workspace")); SetApp("Settings", new AppSettings { Name = "Workspace mới", AutoUpdates = false });
            window = new MainWindow(requireLogin: true); MainWindow = window; window.Show(); ActivateFixture(window); await Task.Delay(120);
            var createLogin = Visuals<LoginView>(window).Single(); foreach (var input in Visuals<PasswordBox>(createLogin)) input.Password = "synthetic new workspace password";
            Visuals<Button>(createLogin).Single(button => button.Content as string == "Tạo workspace").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => Field<PeerNode>(window, "node") is { Port: > 0 }, "New workspace session");
            Check(WorkspaceVault.Exists(DataDirectory) && Settings.Onboarded && Windows.Count == 1, "Creating a workspace authenticates and starts chat in the same app window");
            var createdClosed = new TaskCompletionSource(); window.Closed += (_, _) => createdClosed.TrySetResult(); window.Close(); await createdClosed.Task.WaitAsync(TimeSpan.FromSeconds(8));
            window = new MainWindow(requireLogin: true); MainWindow = window; window.Show(); await Task.Delay(100); window.Close();
            Check(!window.IsVisible && Field<PeerNode>(window, "node") is null, "Closing the initial login exits without opening the history or network listener"); window = null;
            Console.WriteLine($"{passed} UI checks passed. Screenshots: {root}");
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; if (window is not null) Call(window, "ExitApplication"); await Task.Delay(700); }
        Vault.Dispose(); Shutdown(Environment.ExitCode);
    }
    private static async Task LaunchSameProfile(string directory)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Lantern.exe"))
        {
            UseShellExecute = false, ArgumentList = { "--local-test", "--data", directory }
        };
        using var secondary = System.Diagnostics.Process.Start(start)!;
        try
        {
            await secondary.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(12));
            if (secondary.ExitCode != 0) throw new InvalidOperationException($"Second launch exited with {secondary.ExitCode}.");
        }
        finally { if (!secondary.HasExited) secondary.Kill(); }
    }

    private sealed class PreviewFixture(byte[] image) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            bool isImage = request.RequestUri!.AbsolutePath == "/cover.png";
            HttpContent content = isImage ? new ByteArrayContent(image) : new StringContent("<meta property='og:title' content='Thiết kế &amp; màu sắc'><meta property='og:image' content='/cover.png'><meta property='og:description' content='Mô tả bài viết'>");
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(isImage ? "image/png" : "text/html"); return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
    [STAThread]
    public static int Main(string[] args)
    {
        var app = new UiHarness();
        var source = System.Xml.Linq.XDocument.Load(Path.Combine(AppContext.BaseDirectory, "AppResources.xml"));
        var dictionary = source.Descendants().Single(element => element.Name.LocalName == "Application.Resources").Elements().Single();
        dictionary.SetAttributeValue(System.Xml.Linq.XNamespace.Xmlns + "x", "http://schemas.microsoft.com/winfx/2006/xaml");
        app.Resources = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(dictionary.ToString());
        app.Run(); return Environment.ExitCode;
    }
}
