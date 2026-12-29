// 动态壁纸开关 v2 —— 自带雨雪引擎，直接画在桌面图标下面，不再依赖 Lively/mpv
// 编译：csc /target:winexe /win32icon:app.ico /out:动态壁纸开关.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll DeskToggle.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using WinTimer = System.Windows.Forms.Timer;

namespace RainSnowWallpaper
{
    static class Native
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string win);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string win);
        [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr p);
        public delegate bool EnumProc(IntPtr h, IntPtr p);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] public static extern IntPtr VirtualAllocEx(IntPtr p, IntPtr addr, UIntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll")] public static extern bool VirtualFreeEx(IntPtr p, IntPtr addr, UIntPtr size, uint type);
        [DllImport("kernel32.dll")] public static extern bool WriteProcessMemory(IntPtr p, IntPtr addr, byte[] buf, int size, out IntPtr written);
        [DllImport("kernel32.dll")] public static extern bool ReadProcessMemory(IntPtr p, IntPtr addr, byte[] buf, int size, out IntPtr read);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int SystemParametersInfo(int a, int u, string p, int ini);
        [DllImport("user32.dll")] public static extern bool RedrawWindow(IntPtr h, IntPtr r, IntPtr hrgn, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] public static extern bool InvalidateRect(IntPtr h, IntPtr r, bool erase);
        [DllImport("user32.dll")] public static extern IntPtr BeginPaint(IntPtr h, out PAINTSTRUCT ps);
        [DllImport("user32.dll")] public static extern bool EndPaint(IntPtr h, ref PAINTSTRUCT ps);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, uint rop);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll")] public static extern IntPtr DefWindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr SetParent(IntPtr child, IntPtr parent);
        [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int idx);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int idx, int val);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string name);

        public delegate IntPtr WndProcDelegate(IntPtr h, uint msg, IntPtr w, IntPtr l);

        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }

        [StructLayout(LayoutKind.Sequential)]
        public struct PAINTSTRUCT
        {
            public IntPtr hdc; public bool fErase; public RECT rcPaint;
            public bool fRestore; public bool fIncUpdate;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WNDCLASSEX
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }
    }

    // ================= 雨雪渲染引擎 =================
    sealed class Engine
    {
        const string BASE_IMG = @"D:\公共\壁纸\深紫波纹-4K.png";

        const uint WS_CHILD = 0x40000000;
        const uint WS_VISIBLE = 0x10000000;
        const uint WS_POPUP = 0x80000000;

        const uint LVM_GETITEMCOUNT = 0x1004;
        const uint LVM_GETITEMRECT = 0x100E;
        const int LVIR_ICON = 1;
        const int LVIR_BOUNDS = 0;

        public bool Rain = true;
        public bool Snow = true;
        public float Cpu;

        struct Drop { public float X, Y, VX, VY; public int Pen; }
        struct Flake { public float X, Y, VY, Phase, Sway; public int Spr; public float Cd; }
        struct SplashP { public float X, Y, VX, VY, Life; }
        struct RippleP { public float X, Y, Age, Life; public bool Snow; }

        readonly Random rnd = new Random();
        WinTimer frame;
        WinTimer iconTimer;

        int W, H;
        Bitmap back, baseBmp;
        Graphics gBack;
        Bitmap[] flakeSprites;
        Pen[] rainPens;
        SolidBrush[] splashBrushes;

        Drop[] drops = new Drop[300];
        Flake[] flakes = new Flake[170];
        SplashP[] splashes = new SplashP[260];
        int splashCount;
        RippleP[] ripples = new RippleP[96];
        int rippleCount;

        List<Rectangle> icons = new List<Rectangle>();
        public static int HitRain = 0, HitSnow = 0;
        int lastIconLogged = -1;
        double[] iconLast = new double[512];
        const double ICON_CD = 0.26;

        public int IconCount { get { return icons.Count; } }
        IntPtr hwnd = IntPtr.Zero;

        double t;
        DateTime lastFrame = DateTime.Now;
        float fpsSmooth = 30f;

        public bool Running { get { return frame != null && frame.Enabled; } }

        public void Start()
        {
            if (Running) return;
            Rectangle b = Screen.PrimaryScreen.Bounds;
            W = b.Width; H = b.Height;

            if (back == null)
            {
                back = new Bitmap(W, H, PixelFormat.Format32bppRgb);
                gBack = Graphics.FromImage(back);
                gBack.InterpolationMode = InterpolationMode.Low;
                gBack.PixelOffsetMode = PixelOffsetMode.Half;
                gBack.SmoothingMode = SmoothingMode.None;
                baseBmp = LoadBase(W, H);
                BuildSprites();
            }

            hwnd = CreateDeskWindow();
            if (hwnd == IntPtr.Zero) { Log("ERR 桌面窗口创建失败"); return; }
            Current = this;

            InitParticles();
            RefreshIcons();

            frame = new WinTimer();
            frame.Interval = 33;
            frame.Tick += FrameTick;
            frame.Start();

            iconTimer = new WinTimer();
            iconTimer.Interval = 2000;
            iconTimer.Tick += delegate { RefreshIcons(); };
            iconTimer.Start();

            lastFrame = DateTime.Now;
            Log("ENGINE 已启动 " + W + "x" + H);
        }

        public void Stop()
        {
            if (frame != null) { frame.Stop(); frame.Dispose(); frame = null; }
            if (iconTimer != null) { iconTimer.Stop(); iconTimer.Dispose(); iconTimer = null; }
            if (hwnd != IntPtr.Zero)
            {
                // 先把窗口内容还原成纯静态壁纸，再销毁窗口；否则桌面上会粘着最后一帧雨雪
                try
                {
                    if (back != null && baseBmp != null)
                    {
                        using (Graphics gb = Graphics.FromImage(back))
                        {
                            gb.CompositingMode = CompositingMode.SourceCopy;
                            gb.DrawImageUnscaled(baseBmp, 0, 0);
                        }
                        BlitDirect();
                    }
                }
                catch { }
                Native.DestroyWindow(hwnd); hwnd = IntPtr.Zero;
            }
            Current = null;
            App.RefreshWallpaper();
            Log("ENGINE 已停止，桌面已恢复静态壁纸");
        }

        static Bitmap LoadBase(int w, int h)
        {
            try
            {
                if (File.Exists(BASE_IMG))
                {
                    using (Bitmap src = new Bitmap(BASE_IMG))
                    {
                        Bitmap dst = new Bitmap(w, h, PixelFormat.Format32bppRgb);
                        using (Graphics g = Graphics.FromImage(dst))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.Clear(Color.FromArgb(18, 14, 30));
                            // 等比铺满
                            double sw = (double)w / src.Width;
                            double sh = (double)h / src.Height;
                            double s = Math.Max(sw, sh);
                            int dw = (int)Math.Ceiling(src.Width * s);
                            int dh = (int)Math.Ceiling(src.Height * s);
                            g.DrawImage(src, new Rectangle((w - dw) / 2, (h - dh) / 2, dw, dh));
                        }
                        return dst;
                    }
                }
            }
            catch (Exception ex) { Log("WARN 壁纸读取失败 " + ex.Message); }

            Bitmap fallback = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            using (Graphics g = Graphics.FromImage(fallback))
            using (LinearGradientBrush br = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(46, 30, 92), Color.FromArgb(14, 11, 26), 60f))
                g.FillRectangle(br, 0, 0, w, h);
            return fallback;
        }

        void BuildSprites()
        {
            int[] radii = new int[] { 2, 3, 4, 5 };
            int[] alphas = new int[] { 130, 205 };
            flakeSprites = new Bitmap[radii.Length * alphas.Length];
            for (int i = 0; i < radii.Length; i++)
                for (int j = 0; j < alphas.Length; j++)
                    flakeSprites[i * alphas.Length + j] = MakeFlake(radii[i], alphas[j]);

            rainPens = new Pen[6];
            for (int i = 0; i < 6; i++)
            {
                int a = 55 + i * 30;
                rainPens[i] = new Pen(Color.FromArgb(Math.Min(a, 235), 216, 226, 255), 1.15f + i * 0.12f);
                rainPens[i].StartCap = LineCap.Round;
                rainPens[i].EndCap = LineCap.Round;
            }

            splashBrushes = new SolidBrush[3];
            splashBrushes[0] = new SolidBrush(Color.FromArgb(90, 240, 245, 255));
            splashBrushes[1] = new SolidBrush(Color.FromArgb(150, 245, 248, 255));
            splashBrushes[2] = new SolidBrush(Color.FromArgb(200, 255, 255, 255));
        }

        static Bitmap MakeFlake(int r, int alpha)
        {
            int s = Math.Max(6, r * 5);
            Bitmap b = new Bitmap(s, s, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (GraphicsPath p = new GraphicsPath())
                {
                    p.AddEllipse(1, 1, s - 3, s - 3);
                    using (PathGradientBrush br = new PathGradientBrush(p))
                    {
                        br.CenterColor = Color.FromArgb(alpha, 255, 255, 255);
                        br.SurroundColors = new Color[] { Color.FromArgb(0, 255, 255, 255) };
                        br.FocusScales = new PointF(0.12f, 0.12f);
                        g.FillPath(br, p);
                    }
                }
            }
            return b;
        }

        // ---------- 桌面窗口 ----------
        static Native.EnumProc procKeepAlive;
        static IntPtr wndProcKeepAlive;
        static bool classReady;

        IntPtr CreateDeskWindow()
        {
            IntPtr progman = Native.FindWindow("Progman", null);
            if (progman == IntPtr.Zero) return IntPtr.Zero;

            IntPtr res;
            Native.SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out res);

            // 找到「装着桌面图标的那个顶层窗口」——它才是真正显示壁纸的窗口
            IntPtr foundHost = IntPtr.Zero;
            IntPtr foundBelow = IntPtr.Zero;
            Native.EnumProc cb = delegate(IntPtr hw, IntPtr pp)
            {
                IntPtr dv = Native.FindWindowEx(hw, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (dv != IntPtr.Zero)
                {
                    foundHost = hw;
                    foundBelow = Native.FindWindowEx(IntPtr.Zero, hw, "WorkerW", null);
                    return false;
                }
                return true;
            };
            procKeepAlive = cb;
            Native.EnumWindows(cb, IntPtr.Zero);

            IntPtr host = foundHost;
            if (host == IntPtr.Zero) host = progman;
            string hm = App.HostMode();
            if (hm == "progman") host = progman;
            else if (foundBelow != IntPtr.Zero) host = foundBelow;   // 图标宿主下面那个 WorkerW 才是壁纸窗口
            Log("HOST " + host.ToInt64() + " BELOW " + foundBelow.ToInt64());

            if (!classReady)
            {
                if (wndProcKeepAlive == IntPtr.Zero)
                {
                    Native.WndProcDelegate wp = SurfaceProc;
                    wndProcKeepAlive = Marshal.GetFunctionPointerForDelegate(wp);
                }
                Native.WNDCLASSEX wc = new Native.WNDCLASSEX();
                wc.cbSize = (uint)Marshal.SizeOf(typeof(Native.WNDCLASSEX));
                wc.style = 0;
                wc.lpfnWndProc = wndProcKeepAlive;
                wc.hInstance = Native.GetModuleHandle(null);
                wc.lpszClassName = "RainSnowSurface";
                classReady = Native.RegisterClassEx(ref wc) != 0;
            }

            bool topMode = hm == "toplevel";
            IntPtr h = topMode
                ? Native.CreateWindowEx(0, "RainSnowSurface", "雨雪壁纸测试窗", WS_POPUP | WS_VISIBLE,
                    100, 100, W, H, IntPtr.Zero, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero)
                : Native.CreateWindowEx(0, "RainSnowSurface", "雨雪壁纸", WS_CHILD | WS_VISIBLE,
                    0, 0, W, H, host, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);

            if (h == IntPtr.Zero && foundBelow != IntPtr.Zero && !topMode)
                h = Native.CreateWindowEx(0, "RainSnowSurface", "雨雪壁纸", WS_CHILD | WS_VISIBLE,
                    0, 0, W, H, foundBelow, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);

            if (h == IntPtr.Zero && !topMode)
            {
                h = Native.CreateWindowEx(0, "RainSnowSurface", "雨雪壁纸", WS_POPUP | WS_VISIBLE,
                    0, 0, W, H, IntPtr.Zero, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
                if (h != IntPtr.Zero) Native.SetParent(h, host);
            }

            if (h != IntPtr.Zero)
            {
                if (!topMode)
                {
                    int sst = Native.GetWindowLong(h, -16);
                    Native.SetWindowLong(h, -16, sst | 0x04000000); // WS_CLIPSIBLINGS
                    // 压到父窗口子级最底：桌面图标（SHELLDLL_DefView）还在它上面
                    bool sp = Native.SetWindowPos(h, (IntPtr)1, 0, 0, W, H, 0x0010 | 0x0040);
                    Log("SURF h=" + h.ToInt64() + " parent=" + Native.GetParent(h).ToInt64() + " setpos=" + sp);
                }
                else { Log("SURF 测试窗 h=" + h.ToInt64()); }
            }
            else { Log("SURF 创建失败"); }
            return h;
        }

        static IntPtr SurfaceProc(IntPtr h, uint msg, IntPtr w, IntPtr l)
        {
            if (msg == 0x0014) return (IntPtr)1;   // WM_ERASEBKGND：自己画，不要闪
            if (msg == 0x000F)                     // WM_PAINT：把后缓冲贴上去
            {
                Engine cur = Engine.Current;
                if (cur != null) { cur.PaintTo(h); return IntPtr.Zero; }
                Native.PAINTSTRUCT dps;
                IntPtr dh = Native.BeginPaint(h, out dps);
                Native.EndPaint(h, ref dps);
                return IntPtr.Zero;
            }
            if (msg == 0x0002) return IntPtr.Zero; // WM_DESTROY
            return Native.DefWindowProc(h, msg, w, l);
        }

        public static Engine Current;

        // ---------- 桌面图标矩形 ----------
        void RefreshIcons()
        {
            List<Rectangle> list = new List<Rectangle>();
            try
            {
                IntPtr progman = Native.FindWindow("Progman", null);
                IntPtr devView = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (devView == IntPtr.Zero)
                {
                    IntPtr found = IntPtr.Zero;
                    Native.EnumProc cb = delegate(IntPtr h, IntPtr p)
                    {
                        IntPtr dv = Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                        if (dv != IntPtr.Zero) { found = dv; return false; }
                        return true;
                    };
                    procKeepAlive = cb;
                    Native.EnumWindows(cb, IntPtr.Zero);
                    devView = found;
                }
                if (devView == IntPtr.Zero) { icons = list; return; }

                IntPtr lv = Native.FindWindowEx(devView, IntPtr.Zero, "SysListView32", null);
                if (lv == IntPtr.Zero) { icons = list; return; }

                Native.RECT lvRect;
                Native.GetWindowRect(lv, out lvRect);
                IntPtr tmp;
                Native.SendMessageTimeout(lv, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero, 0, 400, out tmp);
                int count = (int)tmp.ToInt64();
                if (count <= 0 || count > 400) { icons = list; return; }

                uint pid;
                Native.GetWindowThreadProcessId(lv, out pid);
                IntPtr hp = Native.OpenProcess(0x38, false, pid);
                if (hp == IntPtr.Zero) { icons = list; return; }

                UIntPtr sz = new UIntPtr(16);
                IntPtr remote = Native.VirtualAllocEx(hp, IntPtr.Zero, sz, 0x1000, 0x04);
                if (remote != IntPtr.Zero)
                {
                    byte[] inBuf = new byte[16];
                    BitConverter.GetBytes(LVIR_BOUNDS).CopyTo(inBuf, 0);
                    IntPtr wrote;
                    Native.WriteProcessMemory(hp, remote, inBuf, 16, out wrote);
                    byte[] outBuf = new byte[16];
                    for (int i = 0; i < count; i++)
                    {
                        Native.WriteProcessMemory(hp, remote, inBuf, 16, out wrote);
                        Native.SendMessageTimeout(lv, LVM_GETITEMRECT, (IntPtr)i, remote, 0, 300, out tmp);
                        IntPtr read;
                        Native.ReadProcessMemory(hp, remote, outBuf, 16, out read);
                        int l = BitConverter.ToInt32(outBuf, 0);
                        int tp = BitConverter.ToInt32(outBuf, 4);
                        int r = BitConverter.ToInt32(outBuf, 8);
                        int b = BitConverter.ToInt32(outBuf, 12);
                        int iw = r - l, ih = b - tp;
                        if (iw > 4 && ih > 4 && iw < 400 && ih < 400)
                        {
                            Rectangle rc = new Rectangle(lvRect.L + l - 2, lvRect.T + tp - 2, iw + 4, ih + 4);
                            if (rc.Top > -200 && rc.Left > -200) list.Add(rc);
                        }
                    }
                    Native.VirtualFreeEx(hp, remote, UIntPtr.Zero, 0x8000);
                }
                Native.CloseHandle(hp);
                if (list.Count != lastIconLogged) { lastIconLogged = list.Count; Log("ICONS 桌面图标 " + list.Count + " 个"); }
            }
            catch (Exception ex) { Log("WARN 图标读取失败 " + ex.Message); }
            icons = list;
        }

        // ---------- 粒子 ----------
        void InitParticles()
        {
            for (int i = 0; i < drops.Length; i++) drops[i] = NewDrop(true);
            for (int i = 0; i < flakes.Length; i++) flakes[i] = NewFlake(true);
            splashCount = 0;
        }

        Drop NewDrop(bool anywhere)
        {
            Drop d = new Drop();
            d.X = (float)(rnd.NextDouble() * W);
            d.Y = anywhere ? (float)(rnd.NextDouble() * H) : (float)(-rnd.NextDouble() * 120 - 10);
            d.VY = (float)(900 + rnd.NextDouble() * 620);
            d.VX = 0;
            d.Pen = rnd.Next(6);
            return d;
        }

        Flake NewFlake(bool anywhere)
        {
            Flake f = new Flake();
            f.X = (float)(rnd.NextDouble() * W);
            f.Y = anywhere ? (float)(rnd.NextDouble() * H) : (float)(-rnd.NextDouble() * 80 - 10);
            f.VY = (float)(36 + rnd.NextDouble() * 52);
            f.Phase = (float)(rnd.NextDouble() * Math.PI * 2);
            f.Sway = (float)(8 + rnd.NextDouble() * 20);
            f.Spr = rnd.Next(8);
            f.Cd = 0;
            return f;
        }

        void AddRipple(float x, float y, bool snow)
        {
            if (rippleCount >= ripples.Length)
            {
                for (int k = 1; k < rippleCount; k++) ripples[k - 1] = ripples[k];
                rippleCount--;
            }
            ripples[rippleCount].X = x; ripples[rippleCount].Y = y; ripples[rippleCount].Age = 0f;
            ripples[rippleCount].Life = snow ? 0.42f : 0.34f; ripples[rippleCount].Snow = snow;
            rippleCount++;
        }

        void AddSplash(float x, float y, float vx, float vy)
        {
            if (splashCount >= splashes.Length) return;
            SplashP s = new SplashP();
            s.X = x; s.Y = y; s.VX = vx; s.VY = vy; s.Life = 0.42f;
            splashes[splashCount++] = s;
        }

        void FrameTick(object sender, EventArgs e)
        {
            DateTime now = DateTime.Now;
            double dt = (now - lastFrame).TotalSeconds;
            if (dt <= 0.001) return;
            if (dt > 0.2) dt = 0.2;
            lastFrame = now;
            t += dt;
            fpsSmooth = fpsSmooth * 0.9f + (float)(1.0 / dt) * 0.1f;

            Step((float)dt);
            Draw();

            if (hwnd != IntPtr.Zero) BlitDirect();
        }

        void BlitDirect()
        {
            IntPtr hdcW = Native.GetDC(hwnd);
            if (hdcW == IntPtr.Zero) return;
            try
            {
                using (Graphics gw = Graphics.FromHdc(hdcW))
                {
                    gw.CompositingMode = CompositingMode.SourceCopy;
                    gw.DrawImageUnscaled(back, 0, 0);
                }
            }
            catch (Exception ex) { if (dbgBlit < 3) { dbgBlit++; Log("WARN 贴图失败 " + ex.Message); } }
            Native.ReleaseDC(hwnd, hdcW);
        }

        public void PaintTo(IntPtr h)
        {
            Native.PAINTSTRUCT ps;
            IntPtr hdc = Native.BeginPaint(h, out ps);
            if (hdc != IntPtr.Zero && back != null)
            {
                using (Graphics gw = Graphics.FromHdc(hdc))
                {
                    gw.CompositingMode = CompositingMode.SourceCopy;
                    gw.DrawImageUnscaled(back, 0, 0);
                }
            }
            Native.EndPaint(h, ref ps);
        }

        int dbgBlit;
        int dbgFrames;
        bool dbgSaved;

        void Step(float dt)
        {
            double wind = Math.Sin(t * 0.45) * 42 + Math.Sin(t * 1.63) * 14;

            if (Rain)
            {
                for (int i = 0; i < drops.Length; i++)
                {
                    Drop d = drops[i];
                    d.VX = (float)(wind * 0.55);
                    d.X += d.VX * dt;
                    d.Y += d.VY * dt;
                    if (d.Y > H + 60 || d.X < -60 || d.X > W + 60) { drops[i] = NewDrop(false); continue; }
                    if (icons.Count > 0)
                    {
                        int idx;
                        if (HitIcon(d.X, d.Y, out idx) && t - iconLast[idx] > ICON_CD)
                        {
                            iconLast[idx] = t;
                            AddSplash(d.X, d.Y, (float)(rnd.NextDouble() * 300 - 150), (float)(-rnd.NextDouble() * 220 - 60));
                            AddSplash(d.X, d.Y, (float)(rnd.NextDouble() * 240 - 120), (float)(-rnd.NextDouble() * 140 - 20));
                            AddRipple(d.X, d.Y, false);
                            HitRain++;
                        }
                    }
                    drops[i] = d;
                }
            }

            if (Snow)
            {
                for (int i = 0; i < flakes.Length; i++)
                {
                    Flake f = flakes[i];
                    f.Phase += dt * 1.7f;
                    if (f.Cd > 0) f.Cd -= dt;
                    // 重力把弹起来的雪花再拉回来，落到 92px/s 的飘落速度上限
                    f.VY += 210f * dt;
                    if (f.VY > 92f) f.VY = 92f;
                    if (f.VY < -170f) f.VY = -170f;
                    f.X += (float)(Math.Sin(f.Phase) * f.Sway + wind * 0.30) * dt;
                    f.Y += f.VY * dt;
                    if (f.Y > H + 40 || f.Y < -170 || f.X < -40 || f.X > W + 40) { flakes[i] = NewFlake(false); continue; }
                    if (icons.Count > 0 && f.Cd <= 0)
                    {
                        int sidx;
                        if (HitIcon(f.X, f.Y, out sidx) && t - iconLast[sidx] > ICON_CD)
                        {
                            iconLast[sidx] = t;
                            Rectangle hit = icons[sidx];
                            float cx = hit.Left + hit.Width * 0.5f;
                            f.VY = -Math.Abs(f.VY) * 0.85f - 24f;
                            f.X += (f.X < cx ? -1f : 1f) * (10f + (float)rnd.NextDouble() * 26f);
                            f.Cd = 0.7f;
                            HitSnow++;
                            AddSplash(f.X, f.Y, (f.X < cx ? -60f : 60f), -60f);
                            AddRipple(f.X, f.Y, true);
                            flakes[i] = f;
                            continue;
                        }
                    }
                    flakes[i] = f;
                }
            }

            // 溅起的水珠
            int w = 0;
            for (int i = 0; i < splashCount; i++)
            {
                SplashP s = splashes[i];
                s.VY += 1500f * dt;
                s.X += s.VX * dt;
                s.Y += s.VY * dt;
                s.Life -= dt;
                if (s.Life > 0 && s.Y < H + 20 && s.X > -20 && s.X < W + 20) splashes[w++] = s;
            }
            splashCount = w;

            // 涟漪：碰到图标时从触点扩一圈
            int rc2 = 0;
            for (int i = 0; i < rippleCount; i++)
            {
                RippleP rp = ripples[i];
                rp.Age += dt;
                if (rp.Age < rp.Life) ripples[rc2++] = rp;
            }
            rippleCount = rc2;
        }

        bool HitIcon(float x, float y, out int idx)
        {
            for (int i = 0; i < icons.Count; i++)
            {
                Rectangle rc = icons[i];
                if (x >= rc.Left && x <= rc.Right && y >= rc.Top && y <= rc.Bottom) { idx = i; return true; }
            }
            idx = -1;
            return false;
        }

        void Draw()
        {
            gBack.DrawImageUnscaled(baseBmp, 0, 0);

            if (Rain)
            {
                for (int i = 0; i < drops.Length; i++)
                {
                    Drop d = drops[i];
                    gBack.DrawLine(rainPens[d.Pen], d.X, d.Y, d.X - d.VX * 0.034f, d.Y - d.VY * 0.034f);
                }
            }

            if (Snow)
            {
                for (int i = 0; i < flakes.Length; i++)
                {
                    Flake f = flakes[i];
                    Bitmap sp = flakeSprites[f.Spr];
                    gBack.DrawImageUnscaled(sp, (int)(f.X - sp.Width * 0.5f), (int)(f.Y - sp.Height * 0.5f));
                }
            }

            for (int i = 0; i < splashCount; i++)
            {
                SplashP s = splashes[i];
                int bi = s.Life > 0.28f ? 2 : (s.Life > 0.14f ? 1 : 0);
                gBack.FillEllipse(splashBrushes[bi], s.X - 1.2f, s.Y - 1.2f, 2.6f, 2.6f);
            }

            for (int i = 0; i < rippleCount; i++)
            {
                RippleP rp = ripples[i];
                float k = rp.Age / rp.Life;
                float rad = 4f + 13f * k;
                int a = (int)(110 * (1f - k));
                if (a <= 2) continue;
                using (Pen pen = new Pen(Color.FromArgb(a, rp.Snow ? 226 : 190, rp.Snow ? 238 : 222, 255), 1.4f))
                    gBack.DrawEllipse(pen, rp.X - rad, rp.Y - rad, rad * 2, rad * 2);
            }
        }

        void Blit()
        {
            if (hwnd == IntPtr.Zero) return;
            IntPtr hdcW = Native.GetDC(hwnd);
            if (hdcW == IntPtr.Zero) return;
            IntPtr hdcB = gBack.GetHdc();
            Native.BitBlt(hdcW, 0, 0, W, H, hdcB, 0, 0, 0x00CC0020);
            gBack.ReleaseHdc(hdcB);
            Native.ReleaseDC(hwnd, hdcW);
        }

        DateTime cpuT0 = DateTime.MinValue;
        TimeSpan cpuC0 = TimeSpan.Zero;

        public void MeasureCpu()
        {
            try
            {
                Process p = Process.GetCurrentProcess();
                p.Refresh();
                DateTime t1 = DateTime.Now;
                TimeSpan c1 = p.TotalProcessorTime;
                if (cpuT0 != DateTime.MinValue)
                {
                    double sec = (t1 - cpuT0).TotalSeconds;
                    if (sec > 0.2)
                        Cpu = (float)((c1 - cpuC0).TotalSeconds / (sec * Environment.ProcessorCount) * 100.0);
                }
                cpuT0 = t1;
                cpuC0 = c1;
            }
            catch { }
        }

        static void Log(string m) { App.Log(m); }
    }

    static class App
    {
        public const string DIR = @"D:\Apps\动态壁纸开关";
        public const string STATIC_WP = @"D:\公共\壁纸\深紫波纹-4K.png";
        static readonly object gate = new object();

        public static string HostMode()
        {
            try
            {
                string p = Path.Combine(DIR, "settings.ini");
                if (File.Exists(p))
                    foreach (string line in File.ReadAllLines(p))
                    {
                        string[] kv = line.Split('=');
                        if (kv.Length >= 2 && kv[0].Trim() == "host") return kv[1].Trim();
                    }
            }
            catch { }
            return "auto";
        }

        public static void Log(string m)
        {
            try
            {
                lock (gate)
                    File.AppendAllText(Path.Combine(DIR, "log.txt"), DateTime.Now.ToString("HH:mm:ss") + " " + m + "\r\n");
            }
            catch { }
        }

        // 把桌面壁纸层重新刷一遍：壁纸窗口表面上残留的最后一帧雨雪会被顶掉
        public static void RefreshWallpaper()
        {
            try { Native.SystemParametersInfo(0x0014, 0, STATIC_WP, 3); } catch { }
            try
            {
                IntPtr progman = Native.FindWindow("Progman", null);
                if (progman != IntPtr.Zero)
                {
                    Native.InvalidateRect(progman, IntPtr.Zero, true);
                    Native.RedrawWindow(progman, IntPtr.Zero, IntPtr.Zero, 0x0185); // INVALIDATE|ERASE|UPDATENOW|ALLCHILDREN
                }
            }
            catch { }
            try
            {
                IntPtr dv = Native.FindWindowEx(Native.FindWindow("Progman", null), IntPtr.Zero, "SHELLDLL_DefView", null);
                if (dv != IntPtr.Zero) Native.RedrawWindow(dv, IntPtr.Zero, IntPtr.Zero, 0x0185);
            }
            catch { }
        }
    }

    // ================= 面板 =================
    public class SwitchForm : Form
    {
        const int PW = 400, PH = 296;
        const int PAD = 24;

        Rectangle switchRect = new Rectangle(PAD, 104, 104, 46);
        Rectangle closeRect = new Rectangle(PW - 42, 16, 24, 24);
        Rectangle rainPill = new Rectangle(PAD, 192, 150, 38);
        Rectangle snowPill = new Rectangle(186, 192, 150, 38);

        bool on;
        bool rainOn = true, snowOn = true;
        bool busy;
        double anim = 0.0;
        double animTarget = 0.0;
        Engine engine;
        WinTimer tick;
        WinTimer syncTimer;
        NotifyIcon tray;
        bool forceClose;
        string cpuText = "";

        public SwitchForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(PW, PH);
            DoubleBuffered = true;
            BackColor = Color.FromArgb(22, 18, 36);
            Text = "动态壁纸开关";
            ShowInTaskbar = false;
            Region = new Region(Round(new Rectangle(0, 0, PW, PH), 20));

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - PW - 26, wa.Bottom - PH - 26);

            LoadSettings();
            on = false;
            anim = animTarget = 0.0;

            tick = new WinTimer(); tick.Interval = 15; tick.Tick += Tick;
            syncTimer = new WinTimer(); syncTimer.Interval = 1500; syncTimer.Tick += SyncTick;

            BuildTray();
            HookEvents();

            Shown += delegate
            {
                syncTimer.Start();
                if (LoadEnabled()) BeginInvoke(new Action(delegate { TurnOn(); }));
            };
        }

        // ---------- 配置 ----------
        string SettingsPath { get { return Path.Combine(App.DIR, "settings.ini"); } }

        void LoadSettings()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return;
                foreach (string line in File.ReadAllLines(SettingsPath))
                {
                    string[] kv = line.Split('=');
                    if (kv.Length < 2) continue;
                    string k = kv[0].Trim(), v = kv[1].Trim();
                    if (k == "rain") rainOn = v == "1";
                    else if (k == "snow") snowOn = v == "1";
                }
            }
            catch { }
        }

        bool LoadEnabled()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return false;
                foreach (string line in File.ReadAllLines(SettingsPath))
                {
                    string[] kv = line.Split('=');
                    if (kv.Length >= 2 && kv[0].Trim() == "enabled") return kv[1].Trim() == "1";
                }
            }
            catch { }
            return false;
        }

        void SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(App.DIR);
                File.WriteAllText(SettingsPath,
                    "rain=" + (rainOn ? "1" : "0") + "\r\n" +
                    "snow=" + (snowOn ? "1" : "0") + "\r\n" +
                    "enabled=" + (on ? "1" : "0") + "\r\n");
            }
            catch { }
        }

        void HookEvents()
        {
            MouseDown += DragStart;
            MouseMove += DragMove;
            MouseUp += DragEnd;
            MouseClick += ClickHandler;
            MouseMove += HoverHandler;
        }

        bool dragging;
        Point dragOffset;

        void DragStart(object s, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && e.Y < 96 && !closeRect.Contains(e.Location))
            {
                dragging = true;
                dragOffset = e.Location;
            }
        }
        void DragMove(object s, MouseEventArgs e)
        {
            if (dragging)
                Location = new Point(Location.X + e.X - dragOffset.X, Location.Y + e.Y - dragOffset.Y);
        }
        void DragEnd(object s, MouseEventArgs e) { dragging = false; }

        bool hoverClose, hoverRain, hoverSnow;
        void HoverHandler(object s, MouseEventArgs e)
        {
            bool c = closeRect.Contains(e.Location);
            bool r = rainPill.Contains(e.Location);
            bool w = snowPill.Contains(e.Location);
            if (c != hoverClose || r != hoverRain || w != hoverSnow)
            {
                hoverClose = c; hoverRain = r; hoverSnow = w;
                Invalidate();
            }
        }

        void ClickHandler(object s, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (closeRect.Contains(e.Location)) { HideToTray(); return; }
            if (rainPill.Contains(e.Location)) { rainOn = !rainOn; ApplyEffectToggles(); SaveSettings(); Invalidate(); return; }
            if (snowPill.Contains(e.Location)) { snowOn = !snowOn; ApplyEffectToggles(); SaveSettings(); Invalidate(); return; }
            Rectangle hit = new Rectangle(PAD - 6, 92, PW - PAD * 2, 72);
            if (hit.Contains(e.Location)) Toggle();
        }

        void ApplyEffectToggles()
        {
            if (engine != null) { engine.Rain = rainOn; engine.Snow = snowOn; }
            App.Log("FX 雨=" + (rainOn ? "开" : "关") + " 雪=" + (snowOn ? "开" : "关"));
        }

        // ---------- 开关 ----------
        void Toggle()
        {
            if (busy) return;
            busy = true;
            Invalidate();
            bool target = !on;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (target) TurnOn();
                    else TurnOff();
                }
                catch (Exception ex) { App.Log("ERR " + ex.Message); }
                busy = false;
                animTarget = on ? 1.0 : 0.0;
                SaveSettings();
                try { BeginInvoke(new Action(delegate { tick.Start(); Invalidate(); })); } catch { }
            });
        }

        void TurnOn()
        {
            KillLively();
            InvokeIfNeeded(delegate
            {
                if (engine == null) engine = new Engine();
                engine.Rain = rainOn;
                engine.Snow = snowOn;
                engine.Start();
                on = engine.Running;
            });
            App.Log("ON: 雨雪壁纸 " + (on ? "已开启" : "启动失败"));
        }

        void TurnOff()
        {
            InvokeIfNeeded(delegate
            {
                if (engine != null) { engine.Stop(); engine = null; }
                on = false;
            });
            try { Native.SystemParametersInfo(0x0014, 0, App.STATIC_WP, 3); } catch { }
            App.Log("OFF: 已恢复静态紫壁纸");
        }

        void InvokeIfNeeded(Action a)
        {
            if (InvokeRequired) Invoke(a); else a();
        }

        static void KillLively()
        {
            string[] names = { "mpv_real", "mpv", "Lively.Watchdog", "Lively", "Lively.UI.WinUI" };
            foreach (string n in names)
            {
                try
                {
                    foreach (Process p in Process.GetProcessesByName(n))
                    {
                        try { p.Kill(); p.WaitForExit(1200); } catch { }
                    }
                }
                catch { }
            }
        }

        int lastHitLog = 0;

        void SyncTick(object s, EventArgs e)
        {

            if (engine != null && on)
            {
                string txt = rainOn && snowOn ? "雨 + 雪" : (rainOn ? "雨" : (snowOn ? "雪" : "无效果"));
                engine.MeasureCpu();
                string c = "占用约 " + Math.Round(engine.Cpu) + "%";
                if (txt + " · " + c != cpuText) { cpuText = txt + " · " + c; Invalidate(); }
            }
            else if (cpuText != "") { cpuText = ""; Invalidate(); }
        }

        void Tick(object s, EventArgs e)
        {
            double diff = animTarget - anim;
            if (Math.Abs(diff) < 0.02) { anim = animTarget; tick.Stop(); Invalidate(); return; }
            anim += diff * 0.28;
            Invalidate();
        }

        void SetOn(bool v)
        {
            if (busy) return;
            if (v != on) Toggle();
        }

        // ---------- 托盘 ----------
        void BuildTray()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("开启动态壁纸", null, delegate { SetOn(true); });
            menu.Items.Add("关闭动态壁纸", null, delegate { SetOn(false); });
            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem miRain = new ToolStripMenuItem("雨的效果");
            miRain.Checked = rainOn;
            miRain.Click += delegate { rainOn = !rainOn; miRain.Checked = rainOn; ApplyEffectToggles(); SaveSettings(); Invalidate(); };
            ToolStripMenuItem miSnow = new ToolStripMenuItem("雪的效果");
            miSnow.Checked = snowOn;
            miSnow.Click += delegate { snowOn = !snowOn; miSnow.Checked = snowOn; ApplyEffectToggles(); SaveSettings(); Invalidate(); };
            menu.Items.Add(miRain);
            menu.Items.Add(miSnow);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("显示面板", null, delegate { ShowPanel(); });
            menu.Items.Add("退出", null, delegate
            {
                forceClose = true;
                try { if (engine != null) { engine.Stop(); engine = null; } } catch { }
                try { Native.SystemParametersInfo(0x0014, 0, App.STATIC_WP, 3); } catch { }
                SaveSettings();
                tray.Visible = false;
                Application.Exit();
            });

            tray = new NotifyIcon();
            tray.Icon = LoadIcon();
            tray.Text = "动态壁纸开关";
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            tray.DoubleClick += delegate { ShowPanel(); };
        }

        static Icon LoadIcon()
        {
            string icoFile = Path.Combine(App.DIR, "app.ico");
            if (File.Exists(icoFile)) { try { return new Icon(icoFile, 32, 32); } catch { } }
            icoFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app.ico");
            if (File.Exists(icoFile)) { try { return new Icon(icoFile, 32, 32); } catch { } }
            return SystemIcons.Application;
        }

        void HideToTray()
        {
            Hide();
            try { tray.ShowBalloonTip(1500, "动态壁纸开关", "已收起到托盘，双击图标打开面板。", ToolTipIcon.None); } catch { }
        }

        void ShowPanel()
        {
            Show();
            BringToFront();
            Activate();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!forceClose) { e.Cancel = true; HideToTray(); }
            else { try { tray.Visible = false; tray.Dispose(); } catch { } }
            base.OnFormClosing(e);
        }

        // ---------- 绘制 ----------
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Rectangle card = new Rectangle(0, 0, PW, PH);
            using (GraphicsPath path = Round(card, 20))
            {
                using (LinearGradientBrush br = new LinearGradientBrush(card, Color.FromArgb(45, 37, 72), Color.FromArgb(21, 17, 34), 55f))
                    g.FillPath(br, path);
                using (Pen pen = new Pen(Color.FromArgb(96, 76, 152), 1.4f))
                    g.DrawPath(pen, path);
            }

            using (Pen glow = new Pen(Color.FromArgb(120, 128, 92, 255), 1.4f))
                g.DrawLine(glow, PAD, 7, PW - PAD - 40, 7);

            using (Font fTitle = new Font("微软雅黑", 13.5f, FontStyle.Bold))
            using (Font fSub = new Font("微软雅黑", 9.2f, FontStyle.Regular))
            using (Font fState = new Font("微软雅黑", 13f, FontStyle.Bold))
            using (Font fHint = new Font("微软雅黑", 8.6f, FontStyle.Regular))
            using (Font fPill = new Font("微软雅黑", 9.5f, FontStyle.Bold))
            using (Font fClose = new Font("Segoe UI", 12f, FontStyle.Regular))
            {
                g.DrawString("动态壁纸", fTitle, Brushes.White, PAD, 22);
                g.DrawString(subtitle(), fSub, new SolidBrush(Color.FromArgb(178, 160, 235)), PAD + 1, 54);

                if (hoverClose)
                    using (GraphicsPath cp = Round(closeRect, 7))
                    using (SolidBrush cb = new SolidBrush(Color.FromArgb(70, 255, 255, 255)))
                        g.FillPath(cb, cp);
                g.DrawString("✕", fClose, new SolidBrush(Color.FromArgb(hoverClose ? 235 : 150, 235, 230, 255)), closeRect.X + 4, closeRect.Y - 1);

                using (Pen div = new Pen(Color.FromArgb(58, 48, 92), 1f))
                    g.DrawLine(div, PAD, 84, PW - PAD, 84);

                DrawSwitch(g);

                string state = busy ? "切换中…" : (on ? "已开启" : "已关闭");
                Color stateColor = busy ? Color.FromArgb(240, 214, 140) : (on ? Color.FromArgb(198, 172, 255) : Color.FromArgb(150, 146, 176));
                g.DrawString(state, fState, new SolidBrush(stateColor), PAD + 122, 106);
                g.DrawString(busy ? "正在启停引擎" : (on ? cpuText : "点开关就画在桌面上"), fHint,
                    new SolidBrush(Color.FromArgb(152, 145, 182)), PAD + 123, 134);

                using (Pen div2 = new Pen(Color.FromArgb(50, 43, 80), 1f))
                    g.DrawLine(div2, PAD, 176, PW - PAD, 176);

                DrawPill(g, rainPill, "雨", rainOn, hoverRain, fPill);
                DrawPill(g, snowPill, "雪", snowOn, hoverSnow, fPill);

                string hint = "拖动标题可移动 · 雨雪碰到桌面图标会弹开";
                g.DrawString(hint, fHint, new SolidBrush(Color.FromArgb(132, 126, 162)), PAD, 256);
            }
        }

        string subtitle()
        {
            if (!on) return "静态紫波纹 · 4K";
            if (rainOn && snowOn) return "雨 + 雪 · 自带引擎，不依赖外部播放器";
            if (rainOn) return "雨 · 自带引擎渲染";
            if (snowOn) return "雪 · 自带引擎渲染";
            return "两个效果都关了";
        }

        void DrawSwitch(Graphics g)
        {
            Rectangle track = switchRect;
            using (GraphicsPath path = Round(track, track.Height / 2))
            {
                if (anim > 0.02)
                {
                    using (GraphicsPath outer = Round(new Rectangle(track.X - 3, track.Y - 3, track.Width + 6, track.Height + 6), (track.Height + 6) / 2))
                    using (Pen glow = new Pen(Color.FromArgb((int)(70 * anim), 150, 120, 255), 3f))
                        g.DrawPath(glow, outer);
                    using (LinearGradientBrush br = new LinearGradientBrush(track, Color.FromArgb(126, 96, 255), Color.FromArgb(88, 62, 210), 0f))
                        g.FillPath(br, path);
                }
                else
                {
                    using (SolidBrush br = new SolidBrush(Color.FromArgb(52, 46, 74)))
                        g.FillPath(br, path);
                }
                using (Pen border = new Pen(Color.FromArgb(anim > 0.5 ? 150 : 60, 210, 200, 255), 1f))
                    g.DrawPath(border, path);
            }

            int knobSize = track.Height - 8;
            float xOff = (float)((track.Width - knobSize - 8) * anim);
            Rectangle knob = new Rectangle(track.X + 4 + (int)xOff, track.Y + 4, knobSize, knobSize);
            using (SolidBrush shadow = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
                g.FillEllipse(shadow, knob.X + 1, knob.Y + 2, knob.Width, knob.Height);
            using (LinearGradientBrush kb = new LinearGradientBrush(knob, Color.White, Color.FromArgb(226, 220, 245), 90f))
                g.FillEllipse(kb, knob);
        }

        void DrawPill(Graphics g, Rectangle r, string label, bool active, bool hover, Font f)
        {
            using (GraphicsPath path = Round(r, r.Height / 2))
            {
                if (active)
                {
                    using (LinearGradientBrush br = new LinearGradientBrush(r, Color.FromArgb(112, 84, 236), Color.FromArgb(78, 55, 186), 0f))
                        g.FillPath(br, path);
                }
                else
                {
                    using (SolidBrush br = new SolidBrush(Color.FromArgb(hover ? 62 : 50, 44, 76)))
                        g.FillPath(br, path);
                }
                using (Pen border = new Pen(Color.FromArgb(active ? 140 : 52, 200, 190, 250), 1f))
                    g.DrawPath(border, path);
            }

            g.DrawString(label, f, new SolidBrush(active ? Color.White : Color.FromArgb(160, 152, 190)), r.X + 18, r.Y + 9);

            int kd = r.Height - 14;
            Rectangle knob = new Rectangle(r.Right - kd - 8, r.Y + 7, kd, kd);
            using (SolidBrush kb = new SolidBrush(active ? Color.White : Color.FromArgb(96, 88, 124)))
                g.FillEllipse(kb, knob);

            string tag = active ? "开" : "关";
            using (Font fTag = new Font("微软雅黑", 8.4f, FontStyle.Regular))
                g.DrawString(tag, fTag, new SolidBrush(active ? Color.FromArgb(230, 226, 255) : Color.FromArgb(126, 120, 152)),
                    knob.X - 22, r.Y + 11);
        }

        static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool cleaned = false;
            try
            {
                foreach (string a in args)
                    if (a == "--clean" || a == "-clean") cleaned = true;
            }
            catch { }

            if (cleaned)
            {
                App.RefreshWallpaper();
                App.Log("CLEAN 已手动刷新桌面壁纸层");
                return;
            }

            bool created;
            Mutex m = new Mutex(true, "DoubaoRainSnowWallpaper_SingleInstance", out created);
            if (!created) return;

            App.RefreshWallpaper();   // 上一次如果是被强杀的，先把桌面上的残帧清掉

            // 任何未处理异常都要先把桌面恢复干净，不能把最后一帧雨雪留在桌面上
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
            {
                try { if (Engine.Current != null) Engine.Current.Stop(); } catch { }
                App.RefreshWallpaper();
                App.Log("ERR 未处理异常已清理：" + e.Exception.Message);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                try { if (Engine.Current != null) Engine.Current.Stop(); } catch { }
                App.RefreshWallpaper();
                Exception ex = e.ExceptionObject as Exception;
                App.Log("ERR 崩溃已清理：" + (ex != null ? ex.Message : "unknown"));
            };
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SwitchForm());
        }
    }
}





















