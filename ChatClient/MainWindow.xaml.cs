using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace ChatClient
{
    public partial class MainWindow : Window
    {
        private TcpClient? _client;
        private StreamReader? _reader;
        private StreamWriter? _writer;
        private bool _isConnected = false;

        private string? _username;
        private string? _privateTarget; // null => public

        private readonly List<OnlineUser> _online = new();

        // typing throttle
        private readonly DispatcherTimer _typingCooldown;
        private bool _canSendTyping = true;

        public MainWindow()
        {
            InitializeComponent();

            _typingCooldown = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _typingCooldown.Tick += (_, __) => { _canSendTyping = true; _typingCooldown.Stop(); };
        }

        private async void ConnectButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_isConnected)
            {
                if (string.IsNullOrWhiteSpace(ipTextBox.Text) ||
                    string.IsNullOrWhiteSpace(portTextBox.Text) ||
                    string.IsNullOrWhiteSpace(usernameTextBox.Text))
                {
                    MessageBox.Show("IP, Port, dan Username wajib diisi.");
                    return;
                }

                string ip = ipTextBox.Text.Trim();
                int port = int.Parse(portTextBox.Text.Trim());
                _username = usernameTextBox.Text.Trim();

                try
                {
                    _client = new TcpClient();
                    await _client.ConnectAsync(ip, port);

                    var stream = _client.GetStream();
                    _reader = new StreamReader(stream, Encoding.UTF8);
                    _writer = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };

                    // HELLO handshake
                    await SendFrameAsync(new ChatFrame { type = "hello", from = _username });

                    _isConnected = true;
                    UpdateUIOnConnection(true);

                    _ = ReceiveLoopAsync();
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Gagal terhubung: {ex.Message}");
                    _isConnected = false;
                }
            }
            else
            {
                Disconnect("Manual disconnect");
            }
        }

        private async Task ReceiveLoopAsync()
        {
            try
            {
                while (_isConnected && _reader != null)
                {
                    string? line = await _reader.ReadLineAsync();
                    if (line == null) break;

                    var frame = Deserialize(line);
                    if (frame == null) continue;

                    switch (frame.type)
                    {
                        case "error":
                            ShowSystem($"ERROR: {frame.text}");
                            break;

                        case "system":
                            ShowSystem(frame.text ?? "");
                            AppendLog($"[SYSTEM] {frame.text}");
                            break;

                        case "shutdown":
                            ShowSystem(frame.text ?? "Server shutting down");
                            AppendLog($"[SYSTEM] {frame.text}");
                            Dispatcher.Invoke(() => Disconnect("Server shutdown"));
                            return;

                        case "userlist":
                            UpdateUserList(frame.users);
                            break;

                        case "message":
                            ShowChat($"{frame.from}: {frame.text}");
                            AppendLog($"[PUB] {frame.from}: {frame.text}");
                            break;

                        case "private":
                            if (frame.from == _username)
                                ShowChat($"[to {frame.to}] {frame.text}");
                            else
                                ShowChat($"[PM from {frame.from}] {frame.text}");
                            AppendLog($"[PM {frame.from}->{frame.to}] {frame.text}");
                            break;

                        case "typing":
                            HandleTypingIndicator(frame);
                            break;

                        default:
                            // ignore
                            break;
                    }
                }
            }
            catch
            {
                // drop mendadak
            }
            finally
            {
                if (_isConnected)
                {
                    Dispatcher.Invoke(() => Disconnect("Connection lost"));
                }
            }
        }

        private void HandleTypingIndicator(ChatFrame frame)
        {
            if (frame.from == null || frame.from == _username) return;

            if (frame.isTyping == true)
            {
                Dispatcher.Invoke(() =>
                {
                    typingLabel.Content = $"{frame.from} is typing…";
                });
                // hilangkan otomatis setelah 2.5s
                var hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
                hideTimer.Tick += (_, __) =>
                {
                    if (typingLabel.Content?.ToString() == $"{frame.from} is typing…")
                        typingLabel.Content = "";
                    hideTimer.Stop();
                };
                hideTimer.Start();
            }
        }

        private void UpdateUserList(List<ChatFrame.UserInfo>? users)
        {
            if (users == null) return;

            Dispatcher.Invoke(() =>
            {
                _online.Clear();
                userListView.Items.Clear();
                foreach (var u in users)
                {
                    if (u.username == null) continue;
                    _online.Add(new OnlineUser { Username = u.username, Endpoint = u.endpoint ?? "" });
                    userListView.Items.Add(new OnlineUser { Username = u.username, Endpoint = u.endpoint ?? "" });
                }
            });
        }

        private async void SendButton_Click(object sender, RoutedEventArgs e)
        {
            await SendMessageAsync();
        }

        private async void MessageTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (!_isConnected) return;

            // typing indicator (throttle)
            if (_canSendTyping)
            {
                _canSendTyping = false;
                _typingCooldown.Start();
                await SendFrameAsync(new ChatFrame
                {
                    type = "typing",
                    from = _username,
                    to = _privateTarget,
                    isTyping = true
                });
            }

            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await SendMessageAsync();
            }
        }

        private async Task SendMessageAsync()
        {
            if (!_isConnected || string.IsNullOrWhiteSpace(messageTextBox.Text) || _writer == null) return;

            string raw = messageTextBox.Text.Trim();
            messageTextBox.Clear();

            // Support command: /w user msg
            if (raw.StartsWith("/w "))
            {
                var parts = raw.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3)
                {
                    var to = parts[1];
                    var msg = parts[2];
                    await SendFrameAsync(new ChatFrame { type = "private", from = _username, to = to, text = msg });
                    return;
                }
                else
                {
                    ShowSystem("Format: /w <username> <pesan>");
                    return;
                }
            }

            if (!string.IsNullOrEmpty(_privateTarget))
            {
                await SendFrameAsync(new ChatFrame { type = "private", from = _username, to = _privateTarget, text = raw });
            }
            else
            {
                await SendFrameAsync(new ChatFrame { type = "message", from = _username, text = raw });
            }
        }

        private async Task SendFrameAsync(ChatFrame frame)
        {
            if (_writer == null) return;
            var json = Serialize(frame);
            try
            {
                await _writer.WriteLineAsync(json);
            }
            catch (Exception ex)
            {
                ShowSystem($"Send failed: {ex.Message}");
                Disconnect("Send failed");
            }
        }

        private void UpdateUIOnConnection(bool connected)
        {
            ipTextBox.IsEnabled = !connected;
            portTextBox.IsEnabled = !connected;
            usernameTextBox.IsEnabled = !connected;

            messageTextBox.IsEnabled = connected;
            sendButton.IsEnabled = connected;
            connectButton.Content = connected ? "Disconnect" : "Connect";

            modeLabel.Content = connected ? "Mode: Public" : "Not connected";

            if (connected)
            {
                chatListBox.Items.Add($"--- Connected as {_username} ---");
            }
            else
            {
                chatListBox.Items.Add("--- Disconnected ---");
            }
        }

        private void ShowSystem(string text)
        {
            Dispatcher.Invoke(() =>
            {
                chatListBox.Items.Add($"* {text}");
                chatListBox.ScrollIntoView(chatListBox.Items[chatListBox.Items.Count - 1]);
            });
        }

        private void ShowChat(string text)
        {
            Dispatcher.Invoke(() =>
            {
                chatListBox.Items.Add(text);
                chatListBox.ScrollIntoView(chatListBox.Items[chatListBox.Items.Count - 1]);
            });
        }

        private void AppendLog(string line)
        {
            try
            {
                var file = $"chat-{DateTime.Now:yyyyMMdd}.log";
                File.AppendAllText(file, $"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}", Encoding.UTF8);
            }
            catch { }
        }

        private void Disconnect(string reason)
        {
            if (!_isConnected) return;

            _isConnected = false;
            _privateTarget = null;

            try { _reader?.Close(); } catch { }
            try { _writer?.Close(); } catch { }
            try { _client?.Close(); } catch { }

            _reader = null; _writer = null; _client = null;

            UpdateUIOnConnection(false);
            typingLabel.Content = "";
            userListView.Items.Clear();
            ShowSystem(reason);
        }

        // UI: klik user => private chat
        private void UserListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            StartPrivateChatFromSelection();
            if (userListView.SelectedItem is OnlineUser u)
            {
                if (string.Equals(u.Username, _username, StringComparison.OrdinalIgnoreCase))
                {
                    ShowSystem("Tidak bisa PM diri sendiri.");
                    return;
                }
                _privateTarget = u.Username;
                modeLabel.Content = $"Mode: Private → {_privateTarget}";
                ShowSystem($"Now chatting privately with {_privateTarget}. Ketik /w <user> <pesan> juga bisa.");
            }
        }

        private void BackPublicButton_Click(object sender, RoutedEventArgs e)
        {
            _privateTarget = null;
            modeLabel.Content = "Mode: Public";
            ShowSystem("Back to public chat.");
        }

        private void StartPrivateChatFromSelection()
        {
            if (userListView.SelectedItem is not OnlineUser u)
            {
                ShowSystem("Pilih user dulu.");
                return;
            }

            if (string.Equals(u.Username, _username, StringComparison.OrdinalIgnoreCase))
            {
                ShowSystem("Tidak bisa PM diri sendiri.");
                return;
            }

            _privateTarget = u.Username;
            modeLabel.Content = $"Mode: Private → {_privateTarget}";
            ShowSystem($"Now chatting privately dengan {_privateTarget}. (Bisa juga pakai /w {_privateTarget} <pesan>)");
        }

private void PrivateChatMenuItem_Click(object sender, RoutedEventArgs e)
{
    StartPrivateChatFromSelection();
}
        // JSON DTO
        private class ChatFrame
        {
            public string? type { get; set; }
            public string? from { get; set; }
            public string? to { get; set; }
            public string? text { get; set; }
            public bool? isTyping { get; set; }
            public string? timestamp { get; set; }
            public List<UserInfo>? users { get; set; }

            public class UserInfo
            {
                public string? username { get; set; }
                public string? endpoint { get; set; }
            }
        }

        private class OnlineUser
        {
            public string Username { get; set; } = "";
            public string Endpoint { get; set; } = "";
        }

        private static string Serialize(ChatFrame f) => JsonSerializer.Serialize(f);
        private static ChatFrame? Deserialize(string s)
        {
            try { return JsonSerializer.Deserialize<ChatFrame>(s); }
            catch { return null; }
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            Disconnect("Window closed");
            base.OnClosing(e);
        }
    }
    
}
