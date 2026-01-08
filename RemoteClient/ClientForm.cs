using System;
using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RemoteClient
{
    enum Cmd : byte
    {
        Auth = 1, AuthOk = 2, AuthFail = 3,

        Screen = 10, StreamStart = 11, StreamStop = 12,
        ScreenInfo = 13,

        Mouse = 20, Key = 21,

        VolumeUp = 30,
        VolumeDown = 31,
        VolumeMute = 32,

        SetWallpaper = 40
    }

    public class ClientForm : Form
    {
        private TextBox _host;
        private TextBox _pin;

        private Button _btnConnect;
        private Button _btnStart;
        private Button _btnStop;

        private Button _btnVolUp;
        private Button _btnVolDown;
        private Button _btnMute;
        private Button _btnWallpaper;

        private TextBox _log;
        private PictureBox _pb;
        private Panel _top;

        private TcpClient _client;
        private NetworkStream _stream;

        // ✅ remote virtual screen
        private int _remoteX = 0, _remoteY = 0, _remoteW = 1920, _remoteH = 1080;

        public ClientForm()
        {
            Text = "REMOTE CLIENT (.NET Framework)";
            Width = 1100;
            Height = 720;
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;

            _top = new Panel { Dock = DockStyle.Top, Height = 76 };

            _host = new TextBox { Left = 10, Top = 10, Width = 200, Text = "127.0.0.1" };
            _pin = new TextBox { Left = 220, Top = 10, Width = 100, Text = "123456" };

            _btnConnect = new Button { Left = 330, Top = 8, Width = 120, Height = 28, Text = "CONNECT" };
            _btnConnect.Click += async (s, e) => await ConnectAsync();

            _btnStart = new Button { Left = 460, Top = 8, Width = 120, Height = 28, Text = "START STREAM", Enabled = false };
            _btnStart.Click += (s, e) => SendFrame(Cmd.StreamStart, new byte[0]);

            _btnStop = new Button { Left = 590, Top = 8, Width = 120, Height = 28, Text = "STOP STREAM", Enabled = false };
            _btnStop.Click += (s, e) => SendFrame(Cmd.StreamStop, new byte[0]);

            _btnVolDown = new Button { Left = 720, Top = 8, Width = 80, Height = 28, Text = "VOL -", Enabled = false };
            _btnVolDown.Click += (s, e) => SendFrame(Cmd.VolumeDown, new byte[0]);

            _btnVolUp = new Button { Left = 810, Top = 8, Width = 80, Height = 28, Text = "VOL +", Enabled = false };
            _btnVolUp.Click += (s, e) => SendFrame(Cmd.VolumeUp, new byte[0]);

            _btnMute = new Button { Left = 900, Top = 8, Width = 80, Height = 28, Text = "MUTE", Enabled = false };
            _btnMute.Click += (s, e) => SendFrame(Cmd.VolumeMute, new byte[0]);

            _btnWallpaper = new Button { Left = 990, Top = 8, Width = 90, Height = 28, Text = "WALLPAPER", Enabled = false };
            _btnWallpaper.Click += (s, e) => SendWallpaper();

            _pb = new PictureBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.Black,
                SizeMode = PictureBoxSizeMode.Zoom,
                TabStop = true // ✅ để focus nhận phím
            };
            _pb.Click += (s, e) => _pb.Focus(); // ✅ click vào màn hình là focus để gõ phím

            _log = new TextBox
            {
                Dock = DockStyle.Bottom,
                Height = 140,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both
            };

            _top.Controls.Add(_host);
            _top.Controls.Add(_pin);
            _top.Controls.Add(_btnConnect);
            _top.Controls.Add(_btnStart);
            _top.Controls.Add(_btnStop);
            _top.Controls.Add(_btnVolDown);
            _top.Controls.Add(_btnVolUp);
            _top.Controls.Add(_btnMute);
            _top.Controls.Add(_btnWallpaper);

            Controls.Add(_pb);
            Controls.Add(_log);
            Controls.Add(_top);

            _pb.MouseMove += async (s, e) =>
            {
                if (_stream == null) return;
                int rx, ry;
                if (!TryMapToRemote(e.Location, out rx, out ry)) return;
                await SendMouseAsync(1, rx, ry);
            };

            _pb.MouseDown += async (s, e) =>
            {
                if (_stream == null) return;
                int rx, ry;
                if (!TryMapToRemote(e.Location, out rx, out ry)) return;
                if (e.Button == MouseButtons.Left) await SendMouseAsync(2, rx, ry);
                if (e.Button == MouseButtons.Right) await SendMouseAsync(4, rx, ry);
            };

            _pb.MouseUp += async (s, e) =>
            {
                if (_stream == null) return;
                int rx, ry;
                if (!TryMapToRemote(e.Location, out rx, out ry)) return;
                if (e.Button == MouseButtons.Left) await SendMouseAsync(3, rx, ry);
                if (e.Button == MouseButtons.Right) await SendMouseAsync(5, rx, ry);
            };

            FormClosing += (s, e) => { try { _client?.Close(); } catch { } };
        }

        private void Log(string msg)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<string>(Log), msg);
                return;
            }
            _log.AppendText(string.Format("[{0:HH:mm:ss}] {1}{2}", DateTime.Now, msg, Environment.NewLine));
        }

        protected override async void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_stream == null) return;
            await SendKeyAsync(e.KeyValue, true);
        }

        protected override async void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (_stream == null) return;
            await SendKeyAsync(e.KeyValue, false);
        }

        private async Task ConnectAsync()
        {
            try
            {
                if (_client != null) { Log("Already connected."); return; }

                _client = new TcpClient();
                await _client.ConnectAsync(_host.Text.Trim(), 5000);
                _stream = _client.GetStream();

                byte[] pinBytes = System.Text.Encoding.UTF8.GetBytes(_pin.Text.Trim());
                SendFrame(Cmd.Auth, pinBytes);

                int b = _stream.ReadByte();
                if (b < 0) throw new IOException("Disconnected during auth");

                Cmd resp = (Cmd)b;
                int len = ReadInt32LE(_stream);
                if (len > 0) ReadExactly(_stream, len);

                if (resp != Cmd.AuthOk)
                {
                    Log("Auth failed.");
                    _client.Close();
                    _client = null;
                    _stream = null;
                    return;
                }

                Log("Auth OK. Connected.");

                _btnStart.Enabled = true;
                _btnStop.Enabled = true;
                _btnVolUp.Enabled = true;
                _btnVolDown.Enabled = true;
                _btnMute.Enabled = true;
                _btnWallpaper.Enabled = true;

                Task.Run(new Action(ReceiveLoop));
            }
            catch (Exception ex)
            {
                Log("Connect error: " + ex.Message);
                try { _client?.Close(); } catch { }
                _client = null;
                _stream = null;
            }
        }

        private void ReceiveLoop()
        {
            try
            {
                while (_client != null && _client.Connected)
                {
                    int b = _stream.ReadByte();
                    if (b < 0) break;

                    Cmd cmd = (Cmd)b;
                    int len = ReadInt32LE(_stream);
                    byte[] payload = ReadExactly(_stream, len);

                    if (cmd == Cmd.ScreenInfo)
                    {
                        // payload: x,y,w,h
                        if (payload.Length >= 16)
                        {
                            _remoteX = BitConverter.ToInt32(payload, 0);
                            _remoteY = BitConverter.ToInt32(payload, 4);
                            _remoteW = BitConverter.ToInt32(payload, 8);
                            _remoteH = BitConverter.ToInt32(payload, 12);

                            BeginInvoke(new Action(() =>
                            {
                                Log(string.Format("Remote virtual screen: ({0},{1}) {2}x{3}", _remoteX, _remoteY, _remoteW, _remoteH));
                            }));
                        }
                        continue;
                    }

                    if (cmd == Cmd.Screen)
                    {
                        Image img;
                        using (var ms = new MemoryStream(payload))
                        {
                            img = Image.FromStream(ms);
                            img = (Image)img.Clone();
                        }

                        BeginInvoke(new Action(() =>
                        {
                            var old = _pb.Image;
                            _pb.Image = img;
                            if (old != null) old.Dispose();
                        }));
                    }
                }
            }
            catch (Exception ex)
            {
                BeginInvoke(new Action(() => Log("Receive ended: " + ex.Message)));
            }
        }

        private bool TryMapToRemote(Point pInPb, out int rx, out int ry)
        {
            rx = ry = 0;
            if (_pb.Image == null) return false;

            int pbW = _pb.ClientSize.Width;
            int pbH = _pb.ClientSize.Height;
            int imgW = _pb.Image.Width;
            int imgH = _pb.Image.Height;

            float scale = Math.Min((float)pbW / imgW, (float)pbH / imgH);
            float drawW = imgW * scale;
            float drawH = imgH * scale;

            float offX = (pbW - drawW) / 2f;
            float offY = (pbH - drawH) / 2f;

            float x = pInPb.X - offX;
            float y = pInPb.Y - offY;

            if (x < 0 || y < 0 || x > drawW || y > drawH) return false;

            float nx = x / drawW;
            float ny = y / drawH;

            rx = _remoteX + (int)Math.Round(nx * (_remoteW - 1));
            ry = _remoteY + (int)Math.Round(ny * (_remoteH - 1));

            return true;
        }

        private void SendFrame(Cmd cmd, byte[] payload)
        {
            if (_stream == null) return;
            if (payload == null) payload = new byte[0];

            _stream.WriteByte((byte)cmd);

            byte[] lenBytes = BitConverter.GetBytes(payload.Length);
            _stream.Write(lenBytes, 0, 4);

            if (payload.Length > 0)
                _stream.Write(payload, 0, payload.Length);

            _stream.Flush();
        }

        private async Task SendMouseAsync(byte action, int x, int y)
        {
            try
            {
                _stream.WriteByte((byte)Cmd.Mouse);
                _stream.Write(BitConverter.GetBytes(1 + 4 + 4), 0, 4);
                _stream.WriteByte(action);
                _stream.Write(BitConverter.GetBytes(x), 0, 4);
                _stream.Write(BitConverter.GetBytes(y), 0, 4);
                await _stream.FlushAsync();
            }
            catch { }
        }

        private async Task SendKeyAsync(int vk, bool down)
        {
            try
            {
                _stream.WriteByte((byte)Cmd.Key);
                _stream.Write(BitConverter.GetBytes(4 + 1), 0, 4);
                _stream.Write(BitConverter.GetBytes(vk), 0, 4);
                _stream.WriteByte((byte)(down ? 1 : 0));
                await _stream.FlushAsync();
            }
            catch { }
        }

        private void SendWallpaper()
        {
            if (_stream == null) return;

            using (var ofd = new OpenFileDialog())
            {
                ofd.Title = "Chọn ảnh để gửi làm wallpaper cho Server";
                ofd.Filter = "Image Files|*.jpg;*.jpeg;*.png;*.bmp";
                if (ofd.ShowDialog() != DialogResult.OK) return;

                byte[] bytes = File.ReadAllBytes(ofd.FileName);
                SendFrame(Cmd.SetWallpaper, bytes);
                Log("Wallpaper sent: " + Path.GetFileName(ofd.FileName));
            }
        }

        private static int ReadInt32LE(NetworkStream s)
        {
            byte[] b = ReadExactly(s, 4);
            return BitConverter.ToInt32(b, 0);
        }

        private static byte[] ReadExactly(NetworkStream s, int len)
        {
            byte[] b = new byte[len];
            int off = 0;
            while (off < len)
            {
                int r = s.Read(b, off, len - off);
                if (r <= 0) throw new IOException("Disconnected");
                off += r;
            }
            return b;
        }
    }
}
