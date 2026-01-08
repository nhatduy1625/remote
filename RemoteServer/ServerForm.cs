using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RemoteServer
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

    public class ServerForm : Form
    {
        private TextBox _log;
        private Button _btnStart;

        private TcpListener _listener;
        private volatile bool _running = false;

        private const string PIN = "123456";

        public ServerForm()
        {
            Text = "REMOTE SERVER (.NET Framework)";
            Width = 520;
            Height = 380;
            StartPosition = FormStartPosition.CenterScreen;

            _btnStart = new Button
            {
                Text = "START SERVER (PORT 5000)",
                Dock = DockStyle.Top,
                Height = 44
            };
            _btnStart.Click += (s, e) => StartServer();

            _log = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both
            };

            Controls.Add(_log);
            Controls.Add(_btnStart);

            FormClosing += (s, e) => StopServer();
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

        private void StartServer()
        {
            if (_running) return;

            _running = true;
            _listener = new TcpListener(IPAddress.Any, 5000);
            _listener.Start();
            _btnStart.Enabled = false;

            Log("Server started. Listening on 0.0.0.0:5000");

            Task.Run(async () =>
            {
                while (_running)
                {
                    try
                    {
                        var client = await _listener.AcceptTcpClientAsync();
                        Log("Client connected: " + client.Client.RemoteEndPoint);
                        Task.Run(() => HandleClient(client));
                    }
                    catch (Exception ex)
                    {
                        if (_running) Log("Accept error: " + ex.Message);
                    }
                }
            });
        }

        private void StopServer()
        {
            _running = false;
            try { _listener?.Stop(); } catch { }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                NetworkStream stream = null;
                ScreenStreamer streamer = null;

                try
                {
                    stream = client.GetStream();

                    // AUTH
                    if (!HandleAuth(stream))
                    {
                        Log("Auth failed -> disconnected.");
                        return;
                    }
                    Log("Auth OK.");

                    // ✅ Send screen info (VirtualScreen: x,y,w,h) để client map đúng
                    SendScreenInfo(stream);

                    streamer = new ScreenStreamer(stream);

                    while (_running && client.Connected)
                    {
                        int b = stream.ReadByte();
                        if (b < 0) break;

                        Cmd cmd = (Cmd)b;
                        int payloadLen = Net.ReadInt32LE(stream);

                        switch (cmd)
                        {
                            case Cmd.StreamStart:
                                streamer.Start();
                                if (payloadLen > 0) Net.ReadExactly(stream, payloadLen);
                                break;

                            case Cmd.StreamStop:
                                streamer.Stop();
                                if (payloadLen > 0) Net.ReadExactly(stream, payloadLen);
                                break;

                            case Cmd.Mouse:
                                // payload = action(1) + x(4) + y(4)
                                {
                                    byte action = (byte)stream.ReadByte();
                                    int x = Net.ReadInt32LE(stream);
                                    int y = Net.ReadInt32LE(stream);

                                    int consumed = 1 + 4 + 4;
                                    int remain = payloadLen - consumed;
                                    if (remain > 0) Net.ReadExactly(stream, remain);

                                    if (action == 1) WinInput.MouseMove(x, y);
                                    else if (action == 2) WinInput.MouseClick(true, true);
                                    else if (action == 3) WinInput.MouseClick(true, false);
                                    else if (action == 4) WinInput.MouseClick(false, true);
                                    else if (action == 5) WinInput.MouseClick(false, false);
                                }
                                break;

                            case Cmd.Key:
                                // payload = vk(4) + down(1)
                                {
                                    int vk = Net.ReadInt32LE(stream);
                                    int downByte = stream.ReadByte();
                                    bool down = downByte == 1;

                                    int consumed = 4 + 1;
                                    int remain = payloadLen - consumed;
                                    if (remain > 0) Net.ReadExactly(stream, remain);

                                    WinInput.Key(vk, down);
                                }
                                break;

                            case Cmd.VolumeUp:
                                if (payloadLen > 0) Net.ReadExactly(stream, payloadLen);
                                WinInput.VolumeUp();
                                break;

                            case Cmd.VolumeDown:
                                if (payloadLen > 0) Net.ReadExactly(stream, payloadLen);
                                WinInput.VolumeDown();
                                break;

                            case Cmd.VolumeMute:
                                if (payloadLen > 0) Net.ReadExactly(stream, payloadLen);
                                WinInput.VolumeMute();
                                break;

                            case Cmd.SetWallpaper:
                                {
                                    byte[] imgBytes = payloadLen > 0 ? Net.ReadExactly(stream, payloadLen) : new byte[0];
                                    if (imgBytes.Length == 0)
                                    {
                                        Log("SetWallpaper: empty payload");
                                        break;
                                    }

                                    try
                                    {
                                        string tempPath = Path.Combine(Path.GetTempPath(),
                                            "wall_" + Guid.NewGuid().ToString("N") + ".jpg");
                                        File.WriteAllBytes(tempPath, imgBytes);
                                        Wallpaper.Set(tempPath);
                                        Log("Wallpaper set: " + tempPath);
                                    }
                                    catch (Exception ex)
                                    {
                                        Log("SetWallpaper error: " + ex.Message);
                                    }
                                }
                                break;

                            default:
                                if (payloadLen > 0) Net.ReadExactly(stream, payloadLen);
                                break;
                        }
                    }

                    streamer.Stop();
                }
                catch (Exception ex)
                {
                    Log("Client ended: " + ex.Message);
                }
                finally
                {
                    try { streamer?.Stop(); } catch { }
                    try { stream?.Close(); } catch { }
                }
            }
        }

        private void SendScreenInfo(NetworkStream stream)
        {
            Rectangle v = SystemInformation.VirtualScreen; // ✅ full desktop (cần DPI aware)
            byte[] info = new byte[16];

            Array.Copy(BitConverter.GetBytes(v.X), 0, info, 0, 4);
            Array.Copy(BitConverter.GetBytes(v.Y), 0, info, 4, 4);
            Array.Copy(BitConverter.GetBytes(v.Width), 0, info, 8, 4);
            Array.Copy(BitConverter.GetBytes(v.Height), 0, info, 12, 4);

            Net.SendFrame(stream, Cmd.ScreenInfo, info);
            Log(string.Format("Sent ScreenInfo: ({0},{1}) {2}x{3}", v.X, v.Y, v.Width, v.Height));
        }

        private bool HandleAuth(NetworkStream stream)
        {
            try
            {
                int b = stream.ReadByte();
                if (b < 0) return false;

                Cmd cmd = (Cmd)b;
                if (cmd != Cmd.Auth) return false;

                int len = Net.ReadInt32LE(stream);
                if (len < 0 || len > 1024) return false;

                byte[] pinBytes = Net.ReadExactly(stream, len);
                string pin = System.Text.Encoding.UTF8.GetString(pinBytes);

                if (pin != PIN)
                {
                    Net.SendFrame(stream, Cmd.AuthFail, new byte[0]);
                    return false;
                }

                Net.SendFrame(stream, Cmd.AuthOk, new byte[0]);
                return true;
            }
            catch { return false; }
        }
    }

    static class Net
    {
        public static void SendFrame(NetworkStream s, Cmd cmd, byte[] payload)
        {
            if (payload == null) payload = new byte[0];

            s.WriteByte((byte)cmd);
            byte[] lenBytes = BitConverter.GetBytes(payload.Length);
            s.Write(lenBytes, 0, 4);

            if (payload.Length > 0)
                s.Write(payload, 0, payload.Length);

            s.Flush();
        }

        public static int ReadInt32LE(NetworkStream s)
        {
            byte[] b = ReadExactly(s, 4);
            return BitConverter.ToInt32(b, 0);
        }

        public static byte[] ReadExactly(NetworkStream s, int len)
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

    class ScreenStreamer
    {
        private readonly NetworkStream _stream;
        private volatile bool _streaming = false;

        public ScreenStreamer(NetworkStream stream) { _stream = stream; }

        public void Start()
        {
            if (_streaming) return;
            _streaming = true;

            Task.Run(() =>
            {
                try
                {
                    while (_streaming)
                    {
                        byte[] jpg = ScreenCap.CaptureJpeg(65L);
                        Net.SendFrame(_stream, Cmd.Screen, jpg);
                        Thread.Sleep(120);
                    }
                }
                catch { _streaming = false; }
            });
        }

        public void Stop() { _streaming = false; }
    }

    static class ScreenCap
    {
        public static byte[] CaptureJpeg(long quality)
        {
            // ✅ capture full VirtualScreen (đủ màn hình + multi-monitor)
            Rectangle r = SystemInformation.VirtualScreen;

            using (var bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb))
            using (var g = Graphics.FromImage(bmp))
            using (var ms = new MemoryStream())
            {
                g.CopyFromScreen(r.X, r.Y, 0, 0, r.Size);

                ImageCodecInfo jpgEnc = GetJpegEncoder();
                var ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(Encoder.Quality, quality);

                bmp.Save(ms, jpgEnc, ep);
                return ms.ToArray();
            }
        }

        private static ImageCodecInfo GetJpegEncoder()
        {
            ImageCodecInfo[] codecs = ImageCodecInfo.GetImageEncoders();
            foreach (var c in codecs)
                if (c.FormatID == ImageFormat.Jpeg.Guid) return c;
            throw new InvalidOperationException("JPEG encoder not found.");
        }
    }

    static class WinInput
    {
        private const uint INPUT_MOUSE = 0;
        private const uint INPUT_KEYBOARD = 1;

        private const uint MOUSEEVENTF_MOVE = 0x0001;
        private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
        private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;

        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;

        private const uint KEYEVENTF_KEYUP = 0x0002;

        private const int VK_VOLUME_MUTE = 0xAD;
        private const int VK_VOLUME_DOWN = 0xAE;
        private const int VK_VOLUME_UP = 0xAF;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT { public uint type; public InputUnion U; }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx, dy;
            public int mouseData;
            public uint dwFlags, time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk, wScan;
            public uint dwFlags, time;
            public IntPtr dwExtraInfo;
        }

        public static void MouseMove(int x, int y)
        {
            Rectangle v = SystemInformation.VirtualScreen;

            int ax = (int)((long)(x - v.X) * 65535 / Math.Max(1, v.Width - 1));
            int ay = (int)((long)(y - v.Y) * 65535 / Math.Max(1, v.Height - 1));

            var input = new INPUT
            {
                type = INPUT_MOUSE,
                U = new InputUnion
                {
                    mi = new MOUSEINPUT
                    {
                        dx = ax,
                        dy = ay,
                        mouseData = 0,
                        dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero
                    }
                }
            };

            SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT)));
        }

        public static void MouseClick(bool left, bool down)
        {
            uint flag = left
                ? (down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP)
                : (down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP);

            var input = new INPUT
            {
                type = INPUT_MOUSE,
                U = new InputUnion { mi = new MOUSEINPUT { dwFlags = flag } }
            };

            SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT)));
        }

        public static void Key(int vk, bool down)
        {
            var input = new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = (ushort)vk,
                        wScan = 0,
                        dwFlags = down ? 0u : KEYEVENTF_KEYUP,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero
                    }
                }
            };

            SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT)));
        }

        public static void VolumeUp() { TapKey(VK_VOLUME_UP); }
        public static void VolumeDown() { TapKey(VK_VOLUME_DOWN); }
        public static void VolumeMute() { TapKey(VK_VOLUME_MUTE); }

        private static void TapKey(int vk)
        {
            Key(vk, true);
            Key(vk, false);
        }
    }

    static class Wallpaper
    {
        private const int SPI_SETDESKWALLPAPER = 20;
        private const int SPIF_UPDATEINIFILE = 0x01;
        private const int SPIF_SENDCHANGE = 0x02;

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SystemParametersInfo(int uAction, int uParam, string lpvParam, int fuWinIni);

        public static void Set(string absolutePath)
        {
            bool ok = SystemParametersInfo(
                SPI_SETDESKWALLPAPER, 0, absolutePath,
                SPIF_UPDATEINIFILE | SPIF_SENDCHANGE
            );

            if (!ok)
                throw new InvalidOperationException("SystemParametersInfo failed. Win32Error=" + Marshal.GetLastWin32Error());
        }
    }
}
