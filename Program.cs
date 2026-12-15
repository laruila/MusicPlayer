using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LocalMusic
{
    internal static class NativeMethods
    {
        [DllImport("user32.dll")]
        public static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        public static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);
        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateEllipticRgn(int x1, int y1, int x2, int y2);
        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr hObject);
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        public const int WM_NCHITTEST = 0x84;
        public const int HTCLIENT = 1;
        public const int HTLEFT = 10;
        public const int HTRIGHT = 11;
        public const int HTTOP = 12;
        public const int HTTOPLEFT = 13;
        public const int HTTOPRIGHT = 14;
        public const int HTBOTTOM = 15;
        public const int HTBOTTOMLEFT = 16;
        public const int HTBOTTOMRIGHT = 17;
    }

    public class PlayerForm : Form
    {
        private readonly MusicLibrary library;
        private readonly HttpServer server;
        private readonly AppConfig cfg;
        private WebView2 webView;
        private NotifyIcon tray;
        private bool bubbleMode = false;
        private bool miniMode = false;
        private bool maximized = false;
        private bool exiting = false;
        private Rectangle normalBounds;
        private Rectangle modeReturnBounds;
        private bool returnMaximized = false;
        private readonly System.Windows.Forms.Timer saveTimer;
        private readonly System.Windows.Forms.Timer dragTimer;
        private Point dragStartCursor;
        private Point dragStartWindow;
        private bool dragging = false;
        private string pendingLastPath = null;
        private double pendingPosition = 0;
        private int pendingVolume = 80;
        private string pendingLoop = "list";

        public PlayerForm(MusicLibrary lib, HttpServer srv, AppConfig config)
        {
            library = lib;
            server = srv;
            cfg = config;
            normalBounds = new Rectangle(cfg.winX, cfg.winY, Scale(cfg.winW), Scale(cfg.winH));
            pendingLastPath = cfg.lastPath;
            pendingPosition = cfg.lastPosition;
            pendingVolume = cfg.volume;
            pendingLoop = cfg.loopMode;

            Text = "本地音乐库";
            try
            {
                string ico = Path.Combine(ConfigStore.ExeDir, "app.ico");
                if (File.Exists(ico)) Icon = new Icon(ico);
            }
            catch { }
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(11, 13, 17);
            MinimumSize = new Size(Scale(960), Scale(600));
            ShowInTaskbar = true;
            DoubleBuffered = true;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;

            webView = new WebView2();
            webView.Dock = DockStyle.None;
            webView.DefaultBackgroundColor = Color.FromArgb(11, 13, 17);
            Controls.Add(webView);
            ApplyWebBounds();

            saveTimer = new System.Windows.Forms.Timer();
            saveTimer.Interval = 700;
            saveTimer.Tick += delegate { saveTimer.Stop(); SaveState(); };

            dragTimer = new System.Windows.Forms.Timer();
            dragTimer.Interval = 10;
            dragTimer.Tick += delegate { DragTick(); };

            SetupTray();
            Load += Form_Load;
            Resize += delegate { ApplyWindowRegion(); ApplyWebBounds(); };
            Shown += delegate { if (cfg.maximized) ToggleMaximize(); };
        }

        private int Scale(int value)
        {
            float f = DeviceDpi / 96f;
            return (int)Math.Round(value * f);
        }

        private void SetupTray()
        {
            tray = new NotifyIcon();
            try
            {
                string icoPath = Path.Combine(ConfigStore.ExeDir, "app.ico");
                if (File.Exists(icoPath)) tray.Icon = new Icon(icoPath, 32, 32);
                else
                {
                    Icon ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                    tray.Icon = ico != null ? ico : SystemIcons.Application;
                }
            }
            catch { tray.Icon = SystemIcons.Application; }
            tray.Text = "本地音乐库";
            tray.Visible = true;
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("显示主界面", null, delegate { RestoreWindow(); });
            menu.Items.Add("迷你模式", null, delegate { ShowWindow(); SetMode("mini"); });
            menu.Items.Add("悬浮球", null, delegate { ShowWindow(); SetMode("bubble"); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, delegate { ExitApp(); });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { RestoreWindow(); };
        }

        private void ShowWindow()
        {
            Show();
            WindowState = FormWindowState.Normal;
            if (!bubbleMode) ShowInTaskbar = true;
            Activate();
        }

        private void RestoreWindow()
        {
            ShowWindow();
            if (bubbleMode || miniMode) SetMode("normal");
        }

        private async void Form_Load(object sender, EventArgs e)
        {
            Rectangle r = normalBounds;
            bool visible = false;
            foreach (Screen sc in Screen.AllScreens)
            {
                Rectangle inter = Rectangle.Intersect(sc.WorkingArea, r);
                if (inter.Width > 100 && inter.Height > 80) { visible = true; break; }
            }
            if (!visible)
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                r = new Rectangle(wa.X + (wa.Width - Scale(1240)) / 2, wa.Y + (wa.Height - Scale(800)) / 2, Scale(1240), Scale(800));
            }
            // 避免窗口小于最小尺寸，或标题栏跑到屏幕外无法拖动。
            if (r.Width < MinimumSize.Width) r.Width = MinimumSize.Width;
            if (r.Height < MinimumSize.Height) r.Height = MinimumSize.Height;
            Rectangle work = Screen.FromRectangle(r).WorkingArea;
            if (r.Top < work.Top) r.Y = work.Top;
            if (r.Left < work.Left) r.X = work.Left;
            if (r.Right > work.Right) r.X = work.Right - r.Width;
            if (r.Bottom > work.Bottom) r.Y = work.Bottom - r.Height;
            Bounds = r;
            normalBounds = r;
            ApplyDwm();
            ApplyWindowRegion();

            try
            {
                string userData = Path.Combine(ConfigStore.DataDir, "webview");
                CoreWebView2EnvironmentOptions envOptions = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, userData, envOptions);
                await webView.EnsureCoreWebView2Async(env);
                CoreWebView2Settings st = webView.CoreWebView2.Settings;
                st.AreDefaultContextMenusEnabled = false;
                st.AreDevToolsEnabled = true;
                st.IsStatusBarEnabled = false;
                st.IsZoomControlEnabled = false;
                st.AreBrowserAcceleratorKeysEnabled = false;
                st.IsPasswordAutosaveEnabled = false;
                st.IsGeneralAutofillEnabled = false;
                webView.CoreWebView2.WebMessageReceived += WebMessageReceived;
                webView.CoreWebView2.NavigationCompleted += delegate { Post("{\"type\":\"ready\"}"); };
                webView.Source = new Uri("http://127.0.0.1:" + server.Port + "/");
            }
            catch (Exception ex)
            {
                ConfigStore.Log("webview init :: " + ex.ToString());
                MessageBox.Show(this,
                    "播放器界面初始化失败。\n\n请确认系统已安装 Microsoft Edge WebView2 Runtime（Windows 11 通常自带）。\n\n" + ex.Message,
                    "本地音乐库", MessageBoxButtons.OK, MessageBoxIcon.Error);
                ExitApp();
            }
        }

        private void ApplyDwm()
        {
            try
            {
                int dark = 1;
                NativeMethods.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
                int corner = 2;
                NativeMethods.DwmSetWindowAttribute(Handle, 33, ref corner, 4);
            }
            catch { }
        }

        private void ApplyWebBounds()
        {
            if (webView == null) return;
            // 普通模式四周留出可拖拽缩放的边距；迷你/悬浮球模式铺满窗口。
            int b = (bubbleMode || miniMode) ? 0 : Scale(6);
            webView.Bounds = new Rectangle(
                b, b,
                Math.Max(1, ClientSize.Width - b * 2),
                Math.Max(1, ClientSize.Height - b * 2));
        }

        private void ApplyWindowRegion()
        {
            if (!IsHandleCreated) return;
            if (bubbleMode)
            {
                IntPtr h = NativeMethods.CreateEllipticRgn(0, 0, Width + 1, Height + 1);
                NativeMethods.SetWindowRgn(Handle, h, true);
            }
            else if (miniMode)
            {
                IntPtr h = NativeMethods.CreateRoundRectRgn(0, 0, Width + 1, Height + 1, Scale(18), Scale(18));
                NativeMethods.SetWindowRgn(Handle, h, true);
            }
            else
            {
                NativeMethods.SetWindowRgn(Handle, IntPtr.Zero, true);
            }
        }

        private void WebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                Dictionary<string, object> msg = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(e.WebMessageAsJson);
                if (msg == null || !msg.ContainsKey("type")) return;
                string type = Convert.ToString(msg["type"]);
                switch (type)
                {
                    case "minimize": WindowState = FormWindowState.Minimized; break;
                    case "maximize": ToggleMaximize(); break;
                    case "close": Close(); break;
                    case "drag": BeginDrag(); break;
                    case "mode":
                        SetMode(msg.ContainsKey("mode") ? Convert.ToString(msg["mode"]) : "normal");
                        break;
                    case "addFolder": AddFolder(); break;
                    case "reveal":
                        if (msg.ContainsKey("path")) Reveal(Convert.ToString(msg["path"]));
                        break;
                    case "openFolder":
                        if (msg.ContainsKey("path")) OpenFolder(Convert.ToString(msg["path"]));
                        break;
                    case "devtools":
                        if (webView.CoreWebView2 != null) webView.CoreWebView2.OpenDevToolsWindow();
                        break;
                    case "state":
                        if (msg.ContainsKey("lastPath")) pendingLastPath = Convert.ToString(msg["lastPath"]);
                        if (msg.ContainsKey("lastPosition")) double.TryParse(Convert.ToString(msg["lastPosition"]), out pendingPosition);
                        if (msg.ContainsKey("volume")) int.TryParse(Convert.ToString(msg["volume"]), out pendingVolume);
                        if (msg.ContainsKey("loopMode")) pendingLoop = Convert.ToString(msg["loopMode"]);
                        saveTimer.Stop();
                        saveTimer.Start();
                        break;
                    case "exit": ExitApp(); break;
                    case "bubbleMenu": ShowBubbleMenu(); break;
                }
            }
            catch (Exception ex) { ConfigStore.Log("webmessage :: " + ex.Message); }
        }

        private void BeginDrag()
        {
            Point cursor;
            if (!NativeMethods.GetCursorPos(out cursor)) return;

            // 最大化时拖动标题栏：先恢复普通尺寸，再让窗口跟随鼠标。
            if (maximized)
            {
                double ratio = (double)cursor.X / Math.Max(1, Bounds.Width);
                ToggleMaximize();
                int newX = cursor.X - (int)(normalBounds.Width * ratio);
                int newY = cursor.Y - Scale(18);
                Location = new Point(newX, newY);
                normalBounds = Bounds;
            }

            dragStartCursor = cursor;
            dragStartWindow = Location;
            dragging = true;
            dragTimer.Start();
        }

        private void DragTick()
        {
            if (!dragging)
            {
                dragTimer.Stop();
                return;
            }
            // 左键已松开则结束拖动
            if ((NativeMethods.GetAsyncKeyState(0x01) & 0x8000) == 0)
            {
                dragging = false;
                dragTimer.Stop();
                saveTimer.Stop();
                saveTimer.Start();
                return;
            }

            Point cursor;
            if (!NativeMethods.GetCursorPos(out cursor)) return;
            int x = dragStartWindow.X + (cursor.X - dragStartCursor.X);
            int y = dragStartWindow.Y + (cursor.Y - dragStartCursor.Y);
            if (Location.X != x || Location.Y != y) Location = new Point(x, y);
        }

        private void ToggleMaximize()
        {
            if (bubbleMode || miniMode) { SetMode("normal"); return; }
            if (maximized)
            {
                Bounds = normalBounds;
                maximized = false;
            }
            else
            {
                normalBounds = Bounds;
                Bounds = Screen.FromControl(this).WorkingArea;
                maximized = true;
            }
            Post("{\"type\":\"windowState\",\"maximized\":" + (maximized ? "true" : "false") + "}");
        }

        private void SetMode(string mode)
        {
            if (mode == "bubble")
            {
                if (!bubbleMode)
                {
                    if (!miniMode) { modeReturnBounds = Bounds; returnMaximized = maximized; }
                    bubbleMode = true;
                    miniMode = false;
                }
                MinimumSize = Size.Empty;
                MaximumSize = Size.Empty;
                Size sz = new Size(Scale(104), Scale(104));
                Size = sz;
                Rectangle wa = Screen.FromControl(this).WorkingArea;
                int x = Math.Min(Math.Max(wa.Left, Left), wa.Right - Width);
                int y = Math.Min(Math.Max(wa.Top, Top), wa.Bottom - Height);
                Location = new Point(x, y);
                TopMost = true;
                ShowInTaskbar = false;
                MinimumSize = sz;
                MaximumSize = sz;
                webView.DefaultBackgroundColor = Color.Transparent;
                ApplyWebBounds();
                ApplyWindowRegion();
                Post("{\"type\":\"mode\",\"mode\":\"bubble\"}");
            }
            else if (mode == "mini")
            {
                if (!miniMode)
                {
                    if (!bubbleMode) { modeReturnBounds = Bounds; returnMaximized = maximized; }
                    miniMode = true;
                    bubbleMode = false;
                }
                MinimumSize = Size.Empty;
                MaximumSize = Size.Empty;
                Size sz = new Size(Scale(360), Scale(500));
                Size = sz;
                Rectangle wa = Screen.FromControl(this).WorkingArea;
                int x = Math.Min(Math.Max(wa.Left, Left), wa.Right - Width);
                int y = Math.Min(Math.Max(wa.Top, Top), wa.Bottom - Height);
                Location = new Point(x, y);
                TopMost = true;
                ShowInTaskbar = true;
                MinimumSize = sz;
                MaximumSize = sz;
                webView.DefaultBackgroundColor = Color.FromArgb(11, 13, 17);
                ApplyWebBounds();
                ApplyWindowRegion();
                Post("{\"type\":\"mode\",\"mode\":\"mini\"}");
            }
            else
            {
                bool wasMaximized = returnMaximized;
                returnMaximized = false;
                bubbleMode = false;
                miniMode = false;
                MinimumSize = Size.Empty;
                MaximumSize = Size.Empty;
                TopMost = false;
                ShowInTaskbar = true;
                webView.DefaultBackgroundColor = Color.FromArgb(11, 13, 17);
                MinimumSize = new Size(Scale(960), Scale(600));

                if (wasMaximized && normalBounds.Width >= Scale(400) && normalBounds.Height >= Scale(300))
                {
                    Bounds = normalBounds;
                    maximized = false;
                    ApplyWebBounds();
                    ApplyWindowRegion();
                    ToggleMaximize();
                }
                else
                {
                    Rectangle target = modeReturnBounds;
                    if (target.Width < Scale(400) || target.Height < Scale(300)) target = normalBounds;
                    Bounds = target;
                    normalBounds = target;
                    maximized = false;
                    ApplyWebBounds();
                    ApplyWindowRegion();
                    Post("{\"type\":\"windowState\",\"maximized\":false}");
                }
                Post("{\"type\":\"mode\",\"mode\":\"normal\"}");
            }
            Activate();
        }

        private void ShowBubbleMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("恢复迷你模式", null, delegate { SetMode("mini"); });
            menu.Items.Add("恢复主界面", null, delegate { SetMode("normal"); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, delegate { ExitApp(); });
            menu.Show(Cursor.Position);
        }

        private void AddFolder()
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择要加入音乐库的文件夹";
                dlg.ShowNewFolderButton = false;
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    AddRoot(dlg.SelectedPath);
                }
            }
        }

        private void AddRoot(string folder)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
            List<string> roots = cfg.roots;
            bool exists = false;
            foreach (string r in roots) if (string.Equals(r.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
            if (!exists) roots.Add(folder);
            cfg.roots = roots;
            ConfigStore.Save(cfg);
            library.SetRoots(roots);
            library.StartScan();
            Post("{\"type\":\"rootsChanged\",\"roots\":" + new JavaScriptSerializer().Serialize(roots) + "}");
        }

        private void Reveal(string path)
        {
            try
            {
                if (File.Exists(path)) System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else if (Directory.Exists(path)) OpenFolder(path);
            }
            catch (Exception ex) { ConfigStore.Log("reveal :: " + ex.Message); }
        }

        private void OpenFolder(string path)
        {
            try { if (Directory.Exists(path)) System.Diagnostics.Process.Start("explorer.exe", "\"" + path + "\""); }
            catch (Exception ex) { ConfigStore.Log("openfolder :: " + ex.Message); }
        }

        private void Post(string json)
        {
            try
            {
                if (webView != null && webView.CoreWebView2 != null)
                    webView.CoreWebView2.PostWebMessageAsJson(json);
            }
            catch { }
        }

        public void NotifyScanDone()
        {
            if (InvokeRequired) { try { BeginInvoke(new Action(NotifyScanDone)); } catch { } return; }
            Post("{\"type\":\"scanDone\"}");
        }

        private void SaveState()
        {
            try
            {
                if (pendingLastPath != null) cfg.lastPath = pendingLastPath;
                cfg.lastPosition = pendingPosition;
                cfg.volume = pendingVolume;
                cfg.loopMode = pendingLoop;
                if (!bubbleMode && !miniMode)
                {
                    if (!maximized)
                    {
                        normalBounds = Bounds;
                        cfg.winX = Bounds.X;
                        cfg.winY = Bounds.Y;
                        cfg.winW = Bounds.Width;
                        cfg.winH = Bounds.Height;
                    }
                    cfg.maximized = maximized;
                }
                else
                {
                    cfg.winX = modeReturnBounds.X;
                    cfg.winY = modeReturnBounds.Y;
                    cfg.winW = modeReturnBounds.Width;
                    cfg.winH = modeReturnBounds.Height;
                    cfg.maximized = false;
                }
                ConfigStore.Save(cfg);
            }
            catch (Exception ex) { ConfigStore.Log("savestate :: " + ex.Message); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                SaveState();
                Hide();
                ShowInTaskbar = false;
                try { tray.ShowBalloonTip(2000, "本地音乐库", "已最小化到托盘，音乐继续播放。", ToolTipIcon.Info); } catch { }
                return;
            }
            base.OnFormClosing(e);
        }

        public void ExitApp()
        {
            exiting = true;
            try { dragTimer.Stop(); } catch { }
            SaveState();
            try { if (tray != null) { tray.Visible = false; tray.Dispose(); } } catch { }
            try { server.Stop(); } catch { }
            try { webView.Dispose(); } catch { }
            Close();
            Application.Exit();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_NCHITTEST && !bubbleMode && !miniMode && !maximized && WindowState == FormWindowState.Normal)
            {
                base.WndProc(ref m);
                if ((int)m.Result == NativeMethods.HTCLIENT)
                {
                    long lp = m.LParam.ToInt64();
                    Point screen = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
                    Point p = PointToClient(screen);
                    int b = Scale(7);
                    bool left = p.X <= b, right = p.X >= ClientSize.Width - b;
                    bool top = p.Y <= b, bottom = p.Y >= ClientSize.Height - b;
                    int result = 0;
                    if (top && left) result = NativeMethods.HTTOPLEFT;
                    else if (top && right) result = NativeMethods.HTTOPRIGHT;
                    else if (bottom && left) result = NativeMethods.HTBOTTOMLEFT;
                    else if (bottom && right) result = NativeMethods.HTBOTTOMRIGHT;
                    else if (left) result = NativeMethods.HTLEFT;
                    else if (right) result = NativeMethods.HTRIGHT;
                    else if (top) result = NativeMethods.HTTOP;
                    else if (bottom) result = NativeMethods.HTBOTTOM;
                    if (result != 0) { m.Result = (IntPtr)result; return; }
                }
                return;
            }
            base.WndProc(ref m);
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            bool metaMode = false;
            foreach (string ma in args) if (ma.StartsWith("--meta=", StringComparison.OrdinalIgnoreCase)) metaMode = true;
            if (metaMode)
            {
                foreach (string a in args)
                {
                    if (a.StartsWith("--meta=", StringComparison.OrdinalIgnoreCase))
                    {
                        string metaPath = a.Substring(7);
                        TrackMeta tm = Metadata.Read(metaPath);
                        ConfigStore.EnsureDirs();
                        File.WriteAllText(Path.Combine(ConfigStore.DataDir, "meta.txt"), "duration=" + tm.duration + " title=" + tm.title + " artist=" + tm.artist + " album=" + tm.album + " cover=" + tm.hasCover, Encoding.UTF8);
                    }
                }
                return;
            }

            bool scanOnly = HasArg(args, "--scan");
            bool organize = HasArg(args, "--organize");
            bool dryRun = HasArg(args, "--dry");

            if (scanOnly || organize)
            {
                RunCommandLine(scanOnly, organize, dryRun, args);
                return;
            }

            bool created;
            using (Mutex mutex = new Mutex(true, "LocalMusicPlayer_9C4E3B1A", out created))
            {
                if (!created)
                {
                    IntPtr existing = NativeMethods.FindWindow(null, "本地音乐库");
                    if (existing != IntPtr.Zero)
                    {
                        NativeMethods.ShowWindow(existing, 9);
                        NativeMethods.SetForegroundWindow(existing);
                    }
                    return;
                }
                try
                {
                    ConfigStore.EnsureDirs();
                    AppConfig cfg = ConfigStore.Load();
                    string parent = Path.GetDirectoryName(ConfigStore.ExeDir);
                    string libraryRoot = DefaultLibraryRoot();
                    try { Directory.CreateDirectory(libraryRoot); } catch { }
                    List<string> roots = cfg.roots;
                    if (roots == null) roots = new List<string>();
                    roots.RemoveAll(delegate (string r) { return string.IsNullOrEmpty(r) || !Directory.Exists(r); });
                    if (Directory.Exists(libraryRoot))
                    {
                        roots.RemoveAll(delegate (string r) { return string.Equals(Path.GetFullPath(r).TrimEnd('\\'), Path.GetFullPath(parent).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); });
                        bool has = false;
                        foreach (string r in roots) if (string.Equals(Path.GetFullPath(r).TrimEnd('\\'), Path.GetFullPath(libraryRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) has = true;
                        if (!has) roots.Insert(0, libraryRoot);
                    }
                    else if (roots.Count == 0)
                    {
                        roots.Add(parent);
                    }
                    string myMusic = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
                    if (!string.IsNullOrEmpty(myMusic) && Directory.Exists(myMusic))
                    {
                        bool has = false;
                        foreach (string r in roots) if (string.Equals(Path.GetFullPath(r).TrimEnd('\\'), Path.GetFullPath(myMusic).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) has = true;
                        if (!has) roots.Add(myMusic);
                    }
                    cfg.roots = roots;
                    ConfigStore.Save(cfg);

                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);

                    MusicLibrary lib = new MusicLibrary();
                    lib.SetRoots(roots);
                    HttpServer server = new HttpServer(lib, Path.Combine(ConfigStore.ExeDir, "ui"));

                    PlayerForm form = new PlayerForm(lib, server, cfg);
                    server.RevealHandler = delegate (string p) { form.BeginInvoke(new Action(delegate { form.Focus(); })); TryReveal(p); };
                    server.OpenFolderHandler = delegate (string p) { TryOpenFolder(p); };
                    server.RemoveRootHandler = delegate (string p)
                    {
                        List<string> rs = cfg.roots;
                        int before = rs.Count;
                        rs.RemoveAll(delegate (string r) { return string.Equals(Path.GetFullPath(r).TrimEnd('\\'), Path.GetFullPath(p).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); });
                        if (rs.Count == before) return false;
                        cfg.roots = rs;
                        ConfigStore.Save(cfg);
                        lib.SetRoots(rs);
                        lib.StartScan();
                        return true;
                    };
                    lib.ScanCompleted += delegate { form.NotifyScanDone(); };
                    lib.StartScan();

                    Application.Run(form);
                }
                catch (Exception ex)
                {
                    ConfigStore.Log("fatal :: " + ex.ToString());
                    MessageBox.Show("启动失败：\n" + ex.Message + "\n\n日志：" + ConfigStore.LogPath, "本地音乐库", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private static void TrySetConsoleUtf8()
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        }

        private static bool HasArg(string[] args, string name)
        {
            if (args == null) return false;
            foreach (string a in args) if (string.Equals(a, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static void TryReveal(string path)
        {
            try
            {
                if (File.Exists(path)) System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else if (Directory.Exists(path)) System.Diagnostics.Process.Start("explorer.exe", "\"" + path + "\"");
            }
            catch { }
        }

        private static void TryOpenFolder(string path)
        {
            try { if (Directory.Exists(path)) System.Diagnostics.Process.Start("explorer.exe", "\"" + path + "\""); }
            catch { }
        }

        private static string DefaultLibraryRoot()
        {
            string besideExe = Path.Combine(ConfigStore.ExeDir, "音乐库");
            if (Directory.Exists(besideExe)) return besideExe;
            string besideParent = Path.Combine(Path.GetDirectoryName(ConfigStore.ExeDir), "音乐库");
            if (Directory.Exists(besideParent)) return besideParent;
            return besideExe;
        }

        private static void RunCommandLine(bool scanOnly, bool organize, bool dryRun, string[] args)
        {
            try
            {
                string parent = Path.GetDirectoryName(ConfigStore.ExeDir);
                string libraryRoot = DefaultLibraryRoot();
                MusicLibrary lib = new MusicLibrary();
                List<string> roots = new List<string>();
                if (Directory.Exists(libraryRoot)) roots.Add(libraryRoot);
                roots.Add(parent);
                lib.SetRoots(roots);
                lib.ScanNow();

                if (scanOnly)
                {
                    string outPath = Path.Combine(ConfigStore.DataDir, "scan.json");
                    foreach (string a in args)
                    {
                        if (a.StartsWith("--out=", StringComparison.OrdinalIgnoreCase)) outPath = a.Substring(6);
                    }
                    ConfigStore.EnsureDirs();
                    File.WriteAllText(outPath, lib.GetSongsJsonForOrganize(), new UTF8Encoding(false));
                    Console.WriteLine(outPath);
                    return;
                }

                Organizer.Run(lib, parent, libraryRoot, dryRun);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("错误：" + ex.Message);
                Environment.ExitCode = 1;
            }
        }
    }

    internal static class Organizer
    {
        public static void Run(MusicLibrary lib, string sourceRoot, string libraryRoot, bool dryRun)
        {
            List<Song> songs = new List<Song>();
            string json = lib.GetSongsJsonForOrganize();
            JavaScriptSerializer ser = new JavaScriptSerializer();
            Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(json);
            object arrObj;
            if (root.TryGetValue("songs", out arrObj))
            {
                System.Collections.IEnumerable arr = arrObj as System.Collections.IEnumerable;
                if (arr != null)
                {
                    foreach (object o in arr)
                    {
                        Dictionary<string, object> d = o as Dictionary<string, object>;
                        if (d == null) continue;
                        Song s = new Song();
                        s.path = Get(d, "path");
                        s.title = Get(d, "title");
                        s.artist = Get(d, "artist");
                        s.album = Get(d, "album");
                        s.track = GetInt(d, "track");
                        s.ext = Get(d, "ext");
                        songs.Add(s);
                    }
                }
            }

            List<string> report = new List<string>();
            report.Add("整理时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            report.Add("模式: " + (dryRun ? "预览（未修改文件）" : "实际整理"));
            report.Add("扫描到: " + songs.Count + " 首");
            report.Add("");

            HashSet<string> movedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> coverSource = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int moved = 0, skipped = 0, failed = 0;

            foreach (Song s in songs)
            {
                try
                {
                    string full = Path.GetFullPath(s.path);
                    string libFull = Path.GetFullPath(libraryRoot).TrimEnd('\\') + "\\";
                    if (full.StartsWith(libFull, StringComparison.OrdinalIgnoreCase)) { skipped++; continue; }
                    if (full.StartsWith(Path.GetFullPath(ConfigStore.ExeDir).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) { skipped++; continue; }

                    string artist = SafeName(string.IsNullOrEmpty(s.artist) ? "未知歌手" : s.artist, 40);
                    string album = SafeName(string.IsNullOrEmpty(s.album) ? "未知专辑" : s.album, 60);
                    string title = SafeName(string.IsNullOrEmpty(s.title) ? Path.GetFileNameWithoutExtension(s.path) : s.title, 70);

                    // 统一整理为 <音乐库>/<歌手>/<专辑>/<曲目>，不依赖任何特定歌手名。
                    string targetDir = Path.Combine(libraryRoot, artist, album);

                    string baseName = (s.track > 0 ? s.track.ToString("00") + " " : "") + title;
                    string ext = string.IsNullOrEmpty(s.ext) ? Path.GetExtension(s.path) : "." + s.ext;
                    string targetFile = UniquePath(Path.Combine(targetDir, baseName + ext));
                    string sourceDir = Path.GetDirectoryName(full);

                    if (!movedDirs.Contains(sourceDir))
                    {
                        movedDirs.Add(sourceDir);
                        string cov = FindCover(sourceDir);
                        if (cov != null) coverSource[targetDir] = cov;
                    }

                    report.Add((dryRun ? "[预览] " : "") + full + "  ->  " + targetFile);
                    moved++;
                    if (!dryRun)
                    {
                        Directory.CreateDirectory(targetDir);
                        File.Move(full, targetFile);
                        MoveLyrics(sourceDir, Path.GetFileNameWithoutExtension(full), targetDir, Path.GetFileNameWithoutExtension(targetFile));
                    }
                }
                catch (Exception ex)
                {
                    failed++;
                    report.Add("[失败] " + s.path + " :: " + ex.Message);
                }
            }

            if (dryRun)
            {
                try
                {
                    ConfigStore.EnsureDirs();
                    File.WriteAllText(Path.Combine(ConfigStore.DataDir, "organize_preview.txt"), string.Join("\r\n", report.ToArray()), Encoding.UTF8);
                }
                catch { }
            }

            if (!dryRun)
            {
                foreach (KeyValuePair<string, string> kv in coverSource)
                {
                    try
                    {
                        if (!Directory.Exists(kv.Key)) continue;
                        string dest = Path.Combine(kv.Key, "cover" + Path.GetExtension(kv.Value).ToLowerInvariant());
                        if (!File.Exists(dest)) File.Copy(kv.Value, dest, false);
                        try { if (File.Exists(kv.Value) && !string.Equals(Path.GetFullPath(kv.Value), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase)) File.Delete(kv.Value); } catch { }
                    }
                    catch { }
                }

                DeleteEmptyDirs(sourceRoot, libraryRoot);
                try
                {
                    Directory.CreateDirectory(libraryRoot);
                    File.WriteAllText(Path.Combine(libraryRoot, "整理报告.txt"), string.Join("\r\n", report.ToArray()), Encoding.UTF8);
                }
                catch { }
            }

            string summary = "整理完成：移动 " + moved + " 首，跳过 " + skipped + " 首，失败 " + failed + " 首。";
            if (dryRun) summary = "预览完成：将移动 " + moved + " 首，跳过 " + skipped + " 首。未修改任何文件。";
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            Console.WriteLine(summary);
            Console.WriteLine("报告: " + Path.Combine(libraryRoot, "整理报告.txt"));
        }

        private static string Get(Dictionary<string, object> d, string key)
        {
            return d.ContainsKey(key) && d[key] != null ? Convert.ToString(d[key]) : "";
        }

        private static int GetInt(Dictionary<string, object> d, string key)
        {
            int v = 0;
            if (d.ContainsKey(key)) int.TryParse(Convert.ToString(d[key]), out v);
            return v;
        }

        private static string UniquePath(string path)
        {
            if (!File.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path);
            string name = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int i = 2; i < 1000; i++)
            {
                string p = Path.Combine(dir, name + " (" + i + ")" + ext);
                if (!File.Exists(p)) return p;
            }
            return Path.Combine(dir, name + " (" + DateTime.Now.Ticks + ")" + ext);
        }

        private static void MoveLyrics(string sourceDir, string oldBase, string targetDir, string newBase)
        {
            try
            {
                if (!Directory.Exists(sourceDir)) return;
                foreach (string f in Directory.GetFiles(sourceDir))
                {
                    if (!string.Equals(Path.GetExtension(f), ".lrc", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.Equals(Path.GetFileNameWithoutExtension(f), oldBase, StringComparison.OrdinalIgnoreCase)) continue;
                    string dest = UniquePath(Path.Combine(targetDir, newBase + ".lrc"));
                    File.Move(f, dest);
                    return;
                }
            }
            catch { }
        }

        private static string FindCover(string dir)
        {
            try
            {
                string[] names = new string[] { "Folder.jpg", "cover.jpg", "AlbumArt.jpg", "front.jpg", "Folder.png", "cover.png" };
                foreach (string n in names)
                {
                    string p = Path.Combine(dir, n);
                    if (File.Exists(p)) return p;
                }
                foreach (string f in Directory.GetFiles(dir))
                {
                    string name = Path.GetFileName(f).ToLowerInvariant();
                    if (name.StartsWith("albumart") && (name.EndsWith(".jpg") || name.EndsWith(".png"))) return f;
                }
            }
            catch { }
            return null;
        }

        private static void DeleteEmptyDirs(string root, string libraryRoot)
        {
            try
            {
                string exeDir = Path.GetFullPath(ConfigStore.ExeDir).TrimEnd('\\');
                string libDir = Path.GetFullPath(libraryRoot).TrimEnd('\\');
                string[] dirs = Directory.GetDirectories(root, "*", SearchOption.AllDirectories);
                Array.Sort(dirs);
                Array.Reverse(dirs);
                foreach (string d in dirs)
                {
                    string full = Path.GetFullPath(d).TrimEnd('\\');
                    if (string.Equals(full, exeDir, StringComparison.OrdinalIgnoreCase)) continue;
                    if (full.StartsWith(exeDir + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(full, libDir, StringComparison.OrdinalIgnoreCase)) continue;
                    if (full.StartsWith(libDir + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                    string name = Path.GetFileName(full);
                    if (name.StartsWith(".")) continue;
                    try
                    {
                        if (Directory.GetFiles(full).Length == 0 && Directory.GetDirectories(full).Length == 0)
                            Directory.Delete(full, false);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static string SafeName(string name, int maxLength)
        {
            string s = (name ?? "").Trim();
            StringBuilder sb = new StringBuilder(s.Length);
            char[] invalid = Path.GetInvalidFileNameChars();
            foreach (char c in s)
            {
                bool bad = false;
                foreach (char ic in invalid) if (c == ic) { bad = true; break; }
                if (c < 32) bad = true;
                sb.Append(bad ? '_' : c);
            }
            s = sb.ToString().Trim().TrimEnd('.');
            if (s.Length > maxLength) s = s.Substring(0, maxLength).Trim();
            if (s.Length == 0) s = "未命名";
            return s;
        }
    }
}
