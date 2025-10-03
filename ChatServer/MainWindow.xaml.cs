using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows;

namespace ChatServer
{
    public partial class MainWindow : Window
    {
        private TcpListener? _server;
        private Thread? _serverThread;
        private volatile bool _isRunning = false;

        private readonly object _lock = new();

        private sealed class ClientConnection
        {
            public TcpClient Client = null!;
            public StreamReader Reader = null!;
            public StreamWriter Writer = null!;
            public string Username = "";
            public string Endpoint = "";
        }

        private readonly List<ClientConnection> _clients = new();

        private StreamWriter? _log; // server.log

        // Connection log for UI
        public ObservableCollection<ConnectionLogEntry> ConnectionLogs { get; } = new();

        public class ConnectionLogEntry
        {
            public string Timestamp { get; set; } = "";
            public string Action { get; set; } = "";
            public string Username { get; set; } = "";
            public string Endpoint { get; set; } = "";
        }

        public MainWindow()
        {
            InitializeComponent();
            ConnectionLogView.ItemsSource = ConnectionLogs;
        }

        private void Log(string msg, Exception? ex = null)
        {
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}" + (ex != null ? $" | {ex.GetType().Name}: {ex.Message}" : "");
            Console.WriteLine(line);
            try
            {
                _log?.WriteLine(line);
                _log?.Flush();
            }
            catch { /* ignore */ }
        }

        private void AddConnectionLog(string action, string username, string endpoint)
        {
            Dispatcher.Invoke(() =>
            {
                ConnectionLogs.Add(new ConnectionLogEntry
                {
                    Timestamp = DateTime.Now.ToString("HH:mm:ss"),
                    Action = action,
                    Username = username,
                    Endpoint = endpoint
                });

                // Keep only last 100 entries to avoid memory issues
                if (ConnectionLogs.Count > 100)
                {
                    ConnectionLogs.RemoveAt(0);
                }
            });
        }

        private void StartButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isRunning) return;

            string ip = IpTextBox.Text.Trim();
            if (!int.TryParse(PortTextBox.Text.Trim(), out int port) || port <= 0)
            {
                MessageBox.Show("IP dan Port harus valid.");
                return;
            }

            try
            {
                _log = new StreamWriter(new FileStream("server.log", FileMode.Append, FileAccess.Write, FileShare.ReadWrite), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Gagal buka server.log: {ex.Message}");
            }

            try
            {
                _server = new TcpListener(IPAddress.Parse(ip), port);
                _server.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _server.Start();
                _isRunning = true;

                StartButton.IsEnabled = false;
                StopButton.IsEnabled = true;

                _serverThread = new Thread(ListenLoop) { IsBackground = true };
                _serverThread.Start();

                Log($"Server started at {ip}:{port}");
            }
            catch (Exception ex)
            {
                Log("Failed to start server", ex);
                MessageBox.Show($"Gagal start server: {ex.Message}");
            }
        }

        private void StopButton_Click(object sender, RoutedEventArgs e)
        {
            GracefulStop("Server shutting down");
        }

        private void GracefulStop(string reason)
        {
            if (!_isRunning) return;
            _isRunning = false;

            // Beritahu semua client
            BroadcastFrame(new ChatFrame { type = "shutdown", text = reason });

            try { _server?.Stop(); } catch { }

            List<ClientConnection> snapshot;
            lock (_lock)
            {
                snapshot = new List<ClientConnection>(_clients);
                _clients.Clear();
            }
            foreach (var c in snapshot) SafeClose(c);

            try { _serverThread?.Join(500); } catch { }

            Dispatcher.Invoke(() =>
            {
                UserListView.Items.Clear();
                ConnectionLogs.Clear();
                StartButton.IsEnabled = true;
                StopButton.IsEnabled = false;
            });

            Log("Server stopped");
            try { _log?.Dispose(); } catch { }
            _log = null;
        }

        private void ListenLoop()
        {
            while (_isRunning)
            {
                try
                {
                    var tcp = _server?.AcceptTcpClient();
                    if (tcp == null) continue;

                    var endpoint = tcp.Client.RemoteEndPoint?.ToString() ?? "Unknown";
                    Log($"Incoming connection {endpoint}");

                    var stream = tcp.GetStream();
                    var reader = new StreamReader(stream, Encoding.UTF8);
                    var writer = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };

                    // Handshake: expect HELLO with username
                    var helloLine = reader.ReadLine();
                    if (helloLine == null)
                    {
                        tcp.Close();
                        continue;
                    }

                    var hello = Deserialize(helloLine);
                    if (hello?.type != "hello" || string.IsNullOrWhiteSpace(hello.from))
                    {
                        writer.WriteLine(Serialize(new ChatFrame { type = "error", text = "Invalid hello frame" }));
                        tcp.Close();
                        continue;
                    }

                    var wantedUsername = hello.from.Trim();

                    bool usernameTaken;
                    lock (_lock)
                    {
                        usernameTaken = _clients.Exists(c => string.Equals(c.Username, wantedUsername, StringComparison.OrdinalIgnoreCase));
                    }
                    if (usernameTaken)
                    {
                        writer.WriteLine(Serialize(new ChatFrame { type = "error", text = "Username already used" }));
                        tcp.Close();
                        Log($"Rejected {endpoint}, username '{wantedUsername}' taken");
                        continue;
                    }

                    var conn = new ClientConnection
                    {
                        Client = tcp,
                        Reader = reader,
                        Writer = writer,
                        Endpoint = endpoint,
                        Username = wantedUsername
                    };

                    lock (_lock) { _clients.Add(conn); }

                    // UI add
                    Dispatcher.Invoke(() =>
                    {
                        UserListView.Items.Add(new OnlineUser { Username = conn.Username, Endpoint = conn.Endpoint });
                    });

                    Log($"User '{conn.Username}' joined from {conn.Endpoint}");
                    AddConnectionLog("CONNECTED", conn.Username, conn.Endpoint);

                    // Broadcast userlist & join notice
                    BroadcastUserList();
                    BroadcastFrame(new ChatFrame { type = "system", text = $"{conn.Username} joined" });

                    var t = new Thread(() => ClientLoop(conn)) { IsBackground = true };
                    t.Start();
                }
                catch (SocketException)
                {
                    break; // server stopped
                }
                catch (Exception ex)
                {
                    Log("ListenLoop error", ex);
                }
            }
        }

        private void ClientLoop(ClientConnection conn)
        {
            try
            {
                while (_isRunning)
                {
                    var line = conn.Reader.ReadLine();
                    if (line == null) break;

                    var frame = Deserialize(line);
                    if (frame == null) continue;

                    switch (frame.type)
                    {
                        case "message":
                            // public
                            BroadcastFrame(new ChatFrame
                            {
                                type = "message",
                                from = conn.Username,
                                text = frame.text,
                                timestamp = NowIso()
                            });
                            break;

                        case "private":
                            if (string.IsNullOrWhiteSpace(frame.to))
                                break;

                            var target = GetClientByUsername(frame.to);
                            if (target != null)
                            {
                                // kirim ke target
                                SendFrame(target, new ChatFrame
                                {
                                    type = "private",
                                    from = conn.Username,
                                    to = target.Username,
                                    text = frame.text,
                                    timestamp = NowIso()
                                });
                                // echo ke pengirim (agar historynya ada)
                                SendFrame(conn, new ChatFrame
                                {
                                    type = "private",
                                    from = conn.Username,
                                    to = target.Username,
                                    text = frame.text,
                                    timestamp = NowIso()
                                });
                            }
                            else
                            {
                                // feedback error ke sender
                                SendFrame(conn, new ChatFrame { type = "error", text = $"User '{frame.to}' not found" });
                            }
                            break;

                        case "typing":
                            // forward typing (public atau ke target)
                            if (!string.IsNullOrEmpty(frame.to))
                            {
                                var toCli = GetClientByUsername(frame.to);
                                if (toCli != null)
                                {
                                    SendFrame(toCli, new ChatFrame
                                    {
                                        type = "typing",
                                        from = conn.Username,
                                        to = toCli.Username,
                                        isTyping = frame.isTyping
                                    });
                                }
                            }
                            else
                            {
                                BroadcastFrame(new ChatFrame
                                {
                                    type = "typing",
                                    from = conn.Username,
                                    isTyping = frame.isTyping
                                }, except: conn);
                            }
                            break;

                        default:
                            // abaikan / bisa di-log
                            Log($"Unknown frame from {conn.Username}: {frame.type}");
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"ClientLoop error for {conn.Username}", ex);
            }
            finally
            {
                RemoveClient(conn);
            }
        }

        private void RemoveClient(ClientConnection conn)
        {
            bool removed = false;
            lock (_lock)
            {
                removed = _clients.Remove(conn);
            }
            SafeClose(conn);

            if (removed)
            {
                Dispatcher.Invoke(() =>
                {
                    // remove dari ListView
                    for (int i = 0; i < UserListView.Items.Count; i++)
                    {
                        if (UserListView.Items[i] is OnlineUser u && u.Username.Equals(conn.Username, StringComparison.OrdinalIgnoreCase))
                        {
                            UserListView.Items.RemoveAt(i);
                            break;
                        }
                    }
                });

                Log($"User '{conn.Username}' left ({conn.Endpoint})");
                AddConnectionLog("DISCONNECTED", conn.Username, conn.Endpoint);
                BroadcastUserList();
                BroadcastFrame(new ChatFrame { type = "system", text = $"{conn.Username} left" });
            }
        }

        private ClientConnection? GetClientByUsername(string username)
        {
            lock (_lock)
            {
                return _clients.Find(c => c.Username.Equals(username, StringComparison.OrdinalIgnoreCase));
            }
        }

        private void BroadcastUserList()
        {
            List<ChatFrame.UserInfo> users;
            lock (_lock)
            {
                users = new List<ChatFrame.UserInfo>();
                foreach (var c in _clients)
                    users.Add(new ChatFrame.UserInfo { username = c.Username, endpoint = c.Endpoint });
            }

            BroadcastFrame(new ChatFrame { type = "userlist", users = users });
        }

        private void BroadcastFrame(ChatFrame frame, ClientConnection? except = null)
        {
            frame.timestamp ??= NowIso();

            List<ClientConnection> snapshot;
            lock (_lock) snapshot = new List<ClientConnection>(_clients);

            List<ClientConnection> toRemove = new();
            foreach (var c in snapshot)
            {
                if (except != null && ReferenceEquals(c, except)) continue;
                try { SendFrame(c, frame); }
                catch { toRemove.Add(c); }
            }
            if (toRemove.Count > 0)
            {
                foreach (var c in toRemove) RemoveClient(c);
            }
        }

        private static void SendFrame(ClientConnection c, ChatFrame frame)
        {
            var json = Serialize(frame);
            c.Writer.WriteLine(json);
        }

        private static void SafeClose(ClientConnection c)
        {
            try { c.Reader.Dispose(); } catch { }
            try { c.Writer.Dispose(); } catch { }
            try { c.Client.Close(); } catch { }
        }

        private static string Serialize(ChatFrame f)
            => JsonSerializer.Serialize(f);

        private static ChatFrame? Deserialize(string line)
        {
            try { return JsonSerializer.Deserialize<ChatFrame>(line); }
            catch { return null; }
        }

        private static string NowIso() => DateTime.UtcNow.ToString("o");

        // DTOs for JSON + UI row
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

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            GracefulStop("Server window closed");
            base.OnClosing(e);
        }
    }
}
