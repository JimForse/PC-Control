// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 JimForse
// Screen, mouse and keyboard for Windows 10 and 11.
// Compiled on the user's computer by the compiler that is part of Windows, so only C# 5 works here.
#pragma warning disable 0649 // structures that Windows fills in
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Json = System.Collections.Generic.Dictionary<string, object>;

namespace PcControl
{
    /// <summary>An error whose text is meant for Claude.</summary>
    public class Problem : Exception
    {
        public Problem(string text) : base(text) { }
    }

    /// <summary>Reads requests line by line and answers them one at a time.</summary>
    public static class Helper
    {
        static readonly ConcurrentDictionary<int, bool> Cancelled = new ConcurrentDictionary<int, bool>();
        static volatile bool closing;
        static volatile int current;

        public static void Run(TextReader input, TextWriter output)
        {
            var queue = new BlockingCollection<Json>();
            // A thread of its own, so that a cancellation is noticed in the middle of the actions.
            var reader = new Thread(delegate()
            {
                var parser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                string line;
                while ((line = input.ReadLine()) != null)
                {
                    var request = parser.Deserialize<Json>(line);
                    if (request.ContainsKey("cancel")) Cancelled[(int)request["cancel"]] = true;
                    else queue.Add(request);
                }
                closing = true; // Claude was closed
                queue.CompleteAdding();
            });
            reader.IsBackground = true;
            reader.Start();

            Application.EnableVisualStyles();
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var controller = new Controller();
            foreach (var request in queue.GetConsumingEnumerable())
            {
                current = (int)request["id"];
                output.WriteLine(json.Serialize(controller.Call(request)));
                output.Flush();
            }
        }

        /// <summary>True when nobody waits for the answer to the current request any more.</summary>
        public static bool IsCancelled
        {
            get { return closing || Cancelled.ContainsKey(current); }
        }
    }

    class Controller
    {
        const int MaxEdge = 1280, MaxActions = 30;

        bool allowed;
        int monitor;      // the one in the screenshots, 0 is the main one
        Rectangle screen; // its place on the desktop in real pixels
        Size shot;        // size of the latest full screenshot, empty before the first one

        public Json Call(Json request)
        {
            var content = new List<Json>();
            bool failed = false;
            try
            {
                Desktop.UseRealPixels();
                var args = request["args"] as Json ?? new Json();
                var tool = (string)request["tool"];
                if (tool == "screenshot") Screenshot(args, content);
                else if (tool == "control") failed = Control(args, content);
                else throw new Problem("Unknown tool");
            }
            catch (Exception e)
            {
                content.Add(Text(Explain(e)));
                failed = true;
            }
            return new Json { { "id", request["id"] }, { "content", content }, { "isError", failed } };
        }

        static Json Text(string text)
        {
            return new Json { { "type", "text" }, { "text", text } };
        }

        static string Explain(Exception e)
        {
            return e is Problem ? e.Message : e.GetType().Name + ": " + e.Message;
        }

        void Allow()
        {
            if (allowed) return;
            shot = Size.Empty;
            using (var question = new Question())
            {
                var answer = question.ShowDialog();
                if (answer == DialogResult.Abort)
                    throw new Problem("The user did not answer the permission window in time");
                if (answer != DialogResult.Yes)
                    throw new Problem("The user did not allow control. Do not ask again unless they want it.");
            }
            allowed = true;
            Thread.Sleep(300); // until the window has faded out
        }

        void CheckStop()
        {
            if (Helper.IsCancelled) throw new Problem("Cancelled");
            if (!Desktop.Reachable())
                throw new Problem("Windows shows a security prompt or the lock screen, which programs can " +
                                  "neither see nor control. Ask the user to deal with it.");
            if (Mouse.InStopCorner())
            {
                allowed = false;
                throw new Problem("The user stopped control by moving the mouse to the top-left corner. " +
                                  "Do not resume unless they ask you to.");
            }
        }

        void Sleep(double seconds)
        {
            var end = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < end)
            {
                CheckStop();
                Thread.Sleep((int)Math.Min(100, Math.Max(1, (end - DateTime.UtcNow).TotalMilliseconds)));
            }
        }

        // Screenshots

        void Screenshot(Json args, List<Json> content)
        {
            Allow();
            CheckStop();
            var region = Value(args, "region") as System.Collections.IList;
            if (region != null)
            {
                if (shot.IsEmpty) throw new Problem("Take a full screenshot before asking for a region");
                if (region.Count != 4) throw new Problem("region needs 4 numbers");
                double kx = (double)screen.Width / shot.Width, ky = (double)screen.Height / shot.Height;
                var box = Rectangle.FromLTRB(
                    (int)(Convert.ToInt32(region[0]) * kx), (int)(Convert.ToInt32(region[1]) * ky),
                    Math.Min(screen.Width, (int)(Convert.ToInt32(region[2]) * kx)),
                    Math.Min(screen.Height, (int)(Convert.ToInt32(region[3]) * ky)));
                if (box.X < 0 || box.Y < 0 || box.Width < 16 || box.Height < 16)
                    throw new Problem("Region is empty, too small or off the screen");
                box.Offset(screen.Location);
                Size ignored;
                content.Add(Picture(box, out ignored));
                return;
            }

            var monitors = Desktop.Monitors();
            if (Value(args, "monitor") != null)
            {
                int wanted = Convert.ToInt32(args["monitor"]);
                if (wanted < 1 || wanted > monitors.Count)
                    throw new Problem("There is no monitor " + wanted + ", monitors: " + monitors.Count);
                monitor = wanted - 1;
            }
            if (monitor >= monitors.Count) monitor = 0; // it was unplugged
            screen = monitors[monitor];
            content.Add(Picture(screen, out shot));
            string size = "Size: " + shot.Width + "x" + shot.Height;
            if (monitors.Count > 1) size += ", monitor " + (monitor + 1) + " of " + monitors.Count;
            content.Add(Text(size));
        }

        static Json Picture(Rectangle area, out Size size)
        {
            double k = Math.Min(1.0, (double)MaxEdge / Math.Max(area.Width, area.Height));
            size = new Size((int)Math.Round(area.Width * k), (int)Math.Round(area.Height * k));
            using (var full = Desktop.Capture(area))
            using (var small = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb))
            using (var stream = new MemoryStream())
            {
                using (var g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(full, new Rectangle(Point.Empty, size));
                }
                var quality = new EncoderParameters(1);
                quality.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 85L);
                foreach (var codec in ImageCodecInfo.GetImageEncoders())
                    if (codec.FormatID == ImageFormat.Jpeg.Guid) small.Save(stream, codec, quality);
                return new Json
                {
                    { "type", "image" }, { "mimeType", "image/jpeg" },
                    { "data", Convert.ToBase64String(stream.ToArray()) }
                };
            }
        }

        // Actions

        bool Control(Json args, List<Json> content)
        {
            var actions = Value(args, "actions") as System.Collections.IList;
            if (actions == null || actions.Count == 0 || actions.Count > MaxActions)
                throw new Problem("Pass 1 to " + MaxActions + " actions");
            Allow();
            var notes = new List<string>();
            bool failed = false;
            int number = 0;
            try
            {
                foreach (object action in actions)
                {
                    number++;
                    CheckStop();
                    var note = Act((Json)action);
                    if (note != null && !notes.Contains(note)) notes.Add(note);
                    Thread.Sleep(80);
                }
                content.Add(Text("Done: " + actions.Count + " action(s)"));
            }
            catch (Exception e)
            {
                content.Add(Text("Stopped at action " + number + " of " + actions.Count + ": " + Explain(e)));
                failed = true;
            }
            foreach (var note in notes) content.Add(Text("Note: " + note));
            // After the user stopped control nothing more is done, not even a picture.
            if (allowed && !false.Equals(Value(args, "screenshot")))
            {
                try
                {
                    Sleep(0.6);
                    Screenshot(new Json(), content);
                }
                catch (Exception e) // still report which actions were done
                {
                    content.Add(Text("No screenshot: " + Explain(e)));
                    failed = true;
                }
            }
            return failed;
        }

        /// <summary>Carries out one action. Returns a note for Claude or null.</summary>
        string Act(Json a)
        {
            var type = Value(a, "type") as string;
            var button = Value(a, "button") as string ?? "left";
            switch (type)
            {
                case "move":
                    Mouse.Move(Position(a, "x", "y"));
                    break;
                case "click":
                    Point at = Pointed(a);
                    for (int i = Number(a, "count", 1, 1, 3); i > 0; i--)
                    {
                        Mouse.Button(button, true, at);
                        Thread.Sleep(30);
                        Mouse.Button(button, false, at);
                        Thread.Sleep(50);
                    }
                    break;
                case "drag":
                    Point to = Position(a, "to_x", "to_y"), from = Pointed(a), now = from;
                    Mouse.Button(button, true, from);
                    try
                    {
                        for (int i = 1; i <= 15; i++)
                        {
                            now = Mouse.Move(new Point(from.X + (to.X - from.X) * i / 15,
                                                       from.Y + (to.Y - from.Y) * i / 15));
                            Thread.Sleep(20);
                        }
                    }
                    finally
                    {
                        Mouse.Button(button, false, now);
                    }
                    break;
                case "scroll":
                    Pointed(a);
                    for (int i = Number(a, "amount", 3, 1, 30); i > 0; i--)
                    {
                        Mouse.Wheel(Value(a, "direction") as string ?? "down");
                        Thread.Sleep(30);
                    }
                    break;
                case "type":
                    var text = Value(a, "text") as string;
                    if (string.IsNullOrEmpty(text)) throw new Problem("type needs text");
                    Desktop.CheckAccess(Desktop.ActiveWindow());
                    Keyboard.Type(text, CheckStop);
                    break;
                case "key":
                    var keys = Value(a, "keys") as string;
                    if (string.IsNullOrEmpty(keys)) throw new Problem("key needs keys");
                    Desktop.CheckAccess(Desktop.ActiveWindow());
                    return Keyboard.Press(keys);
                case "wait":
                    double seconds = Value(a, "seconds") == null ? 1 : Convert.ToDouble(a["seconds"]);
                    Sleep(Math.Min(10, Math.Max(0, seconds)));
                    break;
                default:
                    throw new Problem("Unknown action: " + type);
            }
            return null;
        }

        /// <summary>Points the mouse at the place given in the action, or leaves it. Returns the place.</summary>
        Point Pointed(Json a)
        {
            Point at = Mouse.Position;
            if (a.ContainsKey("x") || a.ContainsKey("y"))
            {
                at = Mouse.Move(Position(a, "x", "y"));
                Thread.Sleep(50); // time for the program to notice it
                CheckStop();
            }
            Desktop.CheckAccess(Mouse.WindowAt(at));
            return at;
        }

        /// <summary>Screenshot pixels -> real pixels of the desktop.</summary>
        Point Position(Json a, string kx, string ky)
        {
            if (Value(a, kx) == null || Value(a, ky) == null)
                throw new Problem(a["type"] + " needs " + kx + " and " + ky);
            if (shot.IsEmpty) throw new Problem("Take a screenshot first");
            if (!Desktop.Monitors().Contains(screen))
                throw new Problem("The display settings changed, so positions are no longer valid. " +
                                  "Take a new screenshot.");
            int x = Convert.ToInt32(a[kx]), y = Convert.ToInt32(a[ky]);
            if (x < 0 || y < 0 || x >= shot.Width || y >= shot.Height)
                throw new Problem("(" + x + ", " + y + ") is outside the " +
                                  shot.Width + "x" + shot.Height + " screenshot");
            return new Point(screen.X + (int)((x + 0.5) * screen.Width / shot.Width),
                             screen.Y + (int)((y + 0.5) * screen.Height / shot.Height));
        }

        static object Value(Json from, string name)
        {
            object value;
            return from.TryGetValue(name, out value) ? value : null;
        }

        static int Number(Json from, string name, int usual, int min, int max)
        {
            var value = Value(from, name);
            return value == null ? usual : Math.Min(max, Math.Max(min, Convert.ToInt32(value)));
        }
    }

    /// <summary>The permission window.</summary>
    class Question : Form
    {
        const int Patience = 45; // seconds; Claude gives up after a minute, and PowerShell needs time to start
        readonly DateTime end = DateTime.UtcNow.AddSeconds(Patience);
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 200 };

        public Question()
        {
            Text = "PC Control";
            Font = new Font("Segoe UI", 10);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var yes = new Button { Text = "Allow / Разрешить", DialogResult = DialogResult.Yes, AutoSize = true };
            var no = new Button { Text = "Do not allow / Не разрешать", DialogResult = DialogResult.No, AutoSize = true };
            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill
            };
            buttons.Controls.Add(no);
            buttons.Controls.Add(yes);
            var all = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(12) };
            all.Controls.Add(new Label
            {
                AutoSize = true,
                Margin = new Padding(3, 3, 3, 15),
                Text = "Claude wants to see the screen and control the mouse and keyboard.\n" +
                       "Allow until Claude is closed?\n\n" +
                       "Emergency stop: move the mouse to the top left corner of the screen.\n\n\n" +
                       "Claude хочет видеть экран и управлять мышкой и клавиатурой.\n" +
                       "Разрешить до закрытия Claude?\n\n" +
                       "Экстренная остановка: уведите мышку в левый верхний угол экрана."
            });
            all.Controls.Add(buttons);
            Controls.Add(all);
            CancelButton = no;
            ActiveControl = no; // so that a key pressed by chance does not allow anything
            timer.Tick += delegate
            {
                if (Helper.IsCancelled || DateTime.UtcNow > end) DialogResult = DialogResult.Abort;
            };
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // Claude starts this program hidden, and Windows applies that to its first window too.
            Desktop.Show(Handle);
            Activate();
            timer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            timer.Dispose();
            base.Dispose(disposing);
        }
    }

    static class Desktop
    {
        /// <summary>
        /// Without this Windows would pretend that the screen has fewer pixels when its scale is
        /// not 100%, and pictures and positions would not match the real screen.
        /// </summary>
        public static void UseRealPixels()
        {
            SetThreadDpiAwarenessContext(new IntPtr(-4)); // per monitor, version 2
        }

        /// <summary>Places of the monitors in real pixels, the main one first.</summary>
        public static List<Rectangle> Monitors()
        {
            var list = new List<Rectangle>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr m, IntPtr dc, ref Rect r, IntPtr data)
            {
                list.Add(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
                return true;
            }, IntPtr.Zero);
            list.Sort(delegate(Rectangle a, Rectangle b)
            {
                if (a.Location.IsEmpty != b.Location.IsEmpty) return a.Location.IsEmpty ? -1 : 1;
                return a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y);
            });
            return list;
        }

        public static Bitmap Capture(Rectangle area)
        {
            // Without Graphics of .NET: there the text pointer, which inverts what is under it, comes out white.
            IntPtr desktop = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(desktop);
            IntPtr picture = CreateCompatibleBitmap(desktop, area.Width, area.Height), old = SelectObject(dc, picture);
            bool copied = BitBlt(dc, 0, 0, area.Width, area.Height, desktop, area.X, area.Y, 0x00CC0020);
            DrawPointer(dc, area);
            SelectObject(dc, old);
            DeleteDC(dc);
            ReleaseDC(IntPtr.Zero, desktop);
            try
            {
                if (!copied) throw new Problem("Windows did not give a picture of the screen");
                return Image.FromHbitmap(picture);
            }
            finally
            {
                DeleteObject(picture);
            }
        }

        static void DrawPointer(IntPtr dc, Rectangle area)
        {
            var pointer = new CursorInfo { Size = Marshal.SizeOf(typeof(CursorInfo)) };
            IconInfo icon;
            if (!GetCursorInfo(ref pointer) || pointer.Flags != 1 || !GetIconInfo(pointer.Cursor, out icon)) return;
            DeleteObject(icon.Mask);
            DeleteObject(icon.Color);
            DrawIconEx(dc, pointer.Position.X - area.X - icon.HotspotX, pointer.Position.Y - area.Y - icon.HotspotY,
                       pointer.Cursor, 0, 0, 0, IntPtr.Zero, 3);
        }

        /// <summary>False while Windows shows a security prompt or the lock screen.</summary>
        public static bool Reachable()
        {
            IntPtr desktop = OpenInputDesktop(0, false, 1);
            if (desktop == IntPtr.Zero) return false;
            CloseDesktop(desktop);
            return !Locked();
        }

        /// <summary>The picture with the clock is still on the user's desktop, unlike the password prompt.</summary>
        static bool Locked()
        {
            IntPtr info;
            int size;
            if (!WTSQuerySessionInformation(IntPtr.Zero, -1, 25, out info, out size)) return false;
            int state = Marshal.ReadInt32(info, 16); // WTSINFOEX, SessionFlags: 0 is locked, 1 is not
            WTSFreeMemory(info);
            return state == 0;
        }

        public static void Show(IntPtr window)
        {
            ShowWindow(window, 5);
            SetForegroundWindow(window);
        }

        /// <summary>
        /// Windows silently drops input for programs with more rights than this one has.
        /// </summary>
        public static void CheckAccess(IntPtr window)
        {
            int id;
            GetWindowThreadProcessId(window, out id);
            IntPtr process = OpenProcess(0x1000, false, id);
            if (process == IntPtr.Zero) return; // unknown, so just try
            try
            {
                if (Level(process) > Level(GetCurrentProcess()))
                    throw new Problem("This window belongs to a program that runs as administrator, and Windows " +
                                      "ignores input sent to it. Ask the user to do this step.");
            }
            finally
            {
                CloseHandle(process);
            }
        }

        /// <summary>Integrity level of a process: the higher, the more rights.</summary>
        static int Level(IntPtr process)
        {
            IntPtr token;
            if (!OpenProcessToken(process, 8, out token)) return int.MaxValue;
            IntPtr buffer = Marshal.AllocHGlobal(256);
            try
            {
                int size;
                if (!GetTokenInformation(token, 25, buffer, 256, out size)) return int.MaxValue;
                IntPtr sid = Marshal.ReadIntPtr(buffer);
                return Marshal.ReadInt32(GetSidSubAuthority(sid, Marshal.ReadByte(GetSidSubAuthorityCount(sid)) - 1));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                CloseHandle(token);
            }
        }

        struct Rect { public int Left, Top, Right, Bottom; }
        struct CursorInfo { public int Size, Flags; public IntPtr Cursor; public Point Position; }
        struct IconInfo { public bool IsIcon; public int HotspotX, HotspotY; public IntPtr Mask, Color; }
        delegate bool MonitorFound(IntPtr monitor, IntPtr dc, ref Rect place, IntPtr data);

        [DllImport("user32")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorFound found, IntPtr data);
        [DllImport("user32")] static extern bool GetCursorInfo(ref CursorInfo info);
        [DllImport("user32")] static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
        [DllImport("user32")] static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int width, int height, int step, IntPtr brush, int flags);
        [DllImport("user32")] static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
        [DllImport("gdi32")] static extern IntPtr SelectObject(IntPtr dc, IntPtr handle);
        [DllImport("gdi32")] static extern bool DeleteObject(IntPtr handle);
        [DllImport("gdi32")] static extern bool BitBlt(IntPtr to, int x, int y, int width, int height, IntPtr from, int fromX, int fromY, int how);
        [DllImport("wtsapi32", EntryPoint = "WTSQuerySessionInformationW")] static extern bool WTSQuerySessionInformation(IntPtr server, int session, int what, out IntPtr info, out int size);
        [DllImport("wtsapi32")] static extern void WTSFreeMemory(IntPtr info);
        [DllImport("user32")] static extern IntPtr OpenInputDesktop(int flags, bool inherit, int access);
        [DllImport("user32")] static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32", EntryPoint = "GetForegroundWindow")] public static extern IntPtr ActiveWindow();
        [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32")] static extern bool ShowWindow(IntPtr window, int how);
        [DllImport("user32")] static extern int GetWindowThreadProcessId(IntPtr window, out int process);
        [DllImport("kernel32")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32")] static extern IntPtr OpenProcess(int access, bool inherit, int id);
        [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("advapi32")] static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
        [DllImport("advapi32")] static extern bool GetTokenInformation(IntPtr token, int what, IntPtr buffer, int length, out int size);
        [DllImport("advapi32")] static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
        [DllImport("advapi32")] static extern IntPtr GetSidSubAuthority(IntPtr sid, int index);
    }

    static class Mouse
    {
        const int Corner = 2;

        public static Point Position
        {
            get
            {
                Point at;
                if (!GetCursorPos(out at)) throw new Problem("Windows does not tell where the mouse is");
                return at;
            }
        }

        /// <summary>The user stops everything by moving the mouse to the corner of a monitor.</summary>
        public static bool InStopCorner()
        {
            return IsStopCorner(Position);
        }

        static bool IsStopCorner(Point at)
        {
            return Desktop.Monitors().Exists(delegate(Rectangle m)
            {
                return m.Contains(at) && at.X - m.X <= Corner && at.Y - m.Y <= Corner;
            });
        }

        /// <summary>Returns the place, which is not the given one in a stop corner.</summary>
        public static Point Move(Point to)
        {
            if (IsStopCorner(to)) to.Offset(Corner + 1, Corner + 1); // that is the user's signal, not ours
            Send(to, 0);
            for (int i = 0; i < 20; i++)
            {
                if (Position == to) return to;
                Thread.Sleep(5);
            }
            SetCursorPos(to.X, to.Y);
            return to;
        }

        /// <summary>The place is part of the event, so that a nudge of the user's hand does not spoil the click.</summary>
        public static void Button(string name, bool down, Point at)
        {
            // Windows swaps the buttons of left-handed users itself, so undo that.
            if (GetSystemMetrics(23) != 0) name = name == "left" ? "right" : name == "right" ? "left" : name;
            int flag = name == "left" ? 0x0002 : name == "right" ? 0x0008 : 0x0020;
            Send(at, down ? flag : flag * 2);
        }

        static void Send(Point at, int flags)
        {
            // Places are fractions of the whole desktop with all its monitors. Aim at the middle of the pixel.
            int left = GetSystemMetrics(76), top = GetSystemMetrics(77);
            long width = GetSystemMetrics(78), height = GetSystemMetrics(79);
            Input.SendMouse((int)(((at.X - left) * 2L + 1) * 32768 / width), (int)(((at.Y - top) * 2L + 1) * 32768 / height),
                            0, flags | 0x0001 | 0x4000 | 0x8000);
        }

        public static void Wheel(string direction)
        {
            bool vertical = direction == "up" || direction == "down";
            int step = direction == "up" || direction == "right" ? 120 : -120;
            Input.SendMouse(0, 0, step, vertical ? 0x0800 : 0x1000);
        }

        [DllImport("user32")] static extern bool GetCursorPos(out Point at);
        [DllImport("user32")] static extern bool SetCursorPos(int x, int y);
        [DllImport("user32")] static extern int GetSystemMetrics(int index);
        [DllImport("user32", EntryPoint = "WindowFromPoint")] public static extern IntPtr WindowAt(Point at);
    }

    static class Keyboard
    {
        const int Shift = 0x10, Ctrl = 0x11, Alt = 0x12;
        const int LongText = 200; // characters; longer text is pasted, that is faster

        static readonly Dictionary<string, int> Names = new Dictionary<string, int>
        {
            { "ctrl", Ctrl }, { "control", Ctrl }, { "shift", Shift }, { "alt", Alt }, { "altgr", 0xA5 },
            { "win", 0x5B }, { "windows", 0x5B }, { "super", 0x5B }, { "cmd", 0x5B }, { "meta", 0x5B },
            { "enter", 0x0D }, { "return", 0x0D }, { "tab", 0x09 }, { "space", 0x20 }, { "backspace", 0x08 },
            { "esc", 0x1B }, { "escape", 0x1B }, { "delete", 0x2E }, { "del", 0x2E }, { "insert", 0x2D },
            { "ins", 0x2D }, { "home", 0x24 }, { "end", 0x23 }, { "pageup", 0x21 }, { "prior", 0x21 },
            { "pgup", 0x21 }, { "pagedown", 0x22 }, { "next", 0x22 }, { "pgdn", 0x22 }, { "left", 0x25 },
            { "up", 0x26 }, { "right", 0x27 }, { "down", 0x28 }, { "arrowleft", 0x25 }, { "arrowup", 0x26 },
            { "arrowright", 0x27 }, { "arrowdown", 0x28 }, { "capslock", 0x14 }, { "numlock", 0x90 },
            { "scrolllock", 0x91 }, { "pause", 0x13 }, { "printscreen", 0x2C }, { "print", 0x2C },
            { "prtsc", 0x2C }, { "menu", 0x5D }, { "apps", 0x5D }, { "volumemute", 0xAD },
            { "volumedown", 0xAE }, { "volumeup", 0xAF }, { "playpause", 0xB3 }
        };
        static readonly Dictionary<string, char> Signs = new Dictionary<string, char>
        {
            { "plus", '+' }, { "minus", '-' }, { "equal", '=' }, { "comma", ',' }, { "period", '.' }, { "slash", '/' }
        };
        // Keys of a US keyboard other than letters: what they type and their codes.
        const string UsPlain = "`1234567890-=[]\\;',./", UsShift = "~!@#$%^&*()_+{}|:\"<>?";
        static readonly int[] UsKeys =
        {
            0xC0, 0x31, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x30, 0xBD, 0xBB, 0xDB, 0xDD, 0xDC,
            0xBA, 0xDE, 0xBC, 0xBE, 0xBF
        };

        public static void Type(string text, Action checkStop)
        {
            text = text.Replace("\r\n", "\n");
            // Typed one by one, line breaks would send a chat message in pieces and Tab would leave the field.
            if (text.Length > LongText || text.IndexOfAny(new[] { '\n', '\r', '\t' }) >= 0)
            {
                Copy(text.Replace("\n", "\r\n"));
                Press("ctrl+v");
                Thread.Sleep(300); // let the program read the clipboard before the next key
                return;
            }
            // Windows takes characters directly, whatever the keyboard layout is.
            for (int i = 0; i < text.Length; i++)
            {
                if (i % 10 == 0) checkStop();
                Input.SendKey(0, text[i], 0x0004);
                Input.SendKey(0, text[i], 0x0004 | 0x0002);
                Thread.Sleep(10);
            }
        }

        static void Copy(string text)
        {
            using (var owner = new Control())
            {
                for (int i = 0; !OpenClipboard(owner.Handle); i++)
                {
                    if (i == 20) throw new Problem("Another program keeps the clipboard busy");
                    Thread.Sleep(50);
                }
                EmptyClipboard();
                IntPtr done = SetClipboardData(13, Marshal.StringToHGlobalUni(text)); // 13: Unicode text
                CloseClipboard();
                if (done == IntPtr.Zero) throw new Problem("Windows refused to put text on the clipboard");
            }
        }

        /// <summary>Presses keys together. Returns a note if a character was pressed by position.</summary>
        public static string Press(string combination)
        {
            combination = combination.Trim();
            var names = (combination == "+" ? "plus" : combination.Replace("++", "+plus")).Split('+');
            bool shortcut = names.Length > 1;
            IntPtr layout = ActiveLayout();
            var keys = new List<int>();
            string note = null;
            foreach (var part in names)
            {
                string name = part.Trim();
                char sign;
                if (name.Length == 1) sign = shortcut ? char.ToLowerInvariant(name[0]) : name[0];
                else if (!Signs.TryGetValue(name.ToLowerInvariant(), out sign))
                {
                    Add(keys, Code(name));
                    continue;
                }
                var found = Find(sign, layout);
                if (!shortcut && found == null)
                    note = "'" + sign + "' is not on the active keyboard layout: its key was pressed by " +
                           "position and gave another character. Use type for text.";
                // Letters and digits have the same codes on all layouts. For other keys of a shortcut programs go
                // by the place on a US keyboard when the layout has no Latin letters.
                if (shortcut && (sign < 128 && char.IsLetterOrDigit(sign) || Find('a', layout) == null)) found = null;
                found = found ?? FindUs(sign);
                if (found == null) throw new Problem("No key for '" + sign + "' on this keyboard. Use type for text.");
                foreach (int key in found) Add(keys, key);
            }
            int down = 0;
            try
            {
                for (; down < keys.Count; down++)
                {
                    Send(keys[down], layout, false);
                    Thread.Sleep(20);
                }
            }
            finally
            {
                while (down-- > 0)
                {
                    Send(keys[down], layout, true);
                    Thread.Sleep(10);
                }
            }
            return note;
        }

        static void Add(List<int> keys, int key)
        {
            if (!keys.Contains(key)) keys.Add(key);
        }

        static int Code(string name)
        {
            string plain = name.ToLowerInvariant();
            if (plain.EndsWith("_l") || plain.EndsWith("_r")) plain = plain.Substring(0, plain.Length - 2);
            plain = plain.Replace("_", "").Replace("-", "").Replace(" ", "");
            int code, number;
            if (Names.TryGetValue(plain, out code)) return code;
            if (plain.StartsWith("f") && int.TryParse(plain.Substring(1), out number) && number >= 1 && number <= 24)
                return 0x6F + number;
            throw new Problem("Unknown key: '" + name + "'");
        }

        /// <summary>Keys that type a character on a layout, or null if the layout does not have it.</summary>
        static List<int> Find(char sign, IntPtr layout)
        {
            short found = VkKeyScanEx(sign, layout);
            if (found == -1 || (found & 0xFF) == 0) return null;
            var keys = new List<int>();
            if ((found & 0x100) != 0) keys.Add(Shift);
            if ((found & 0x200) != 0) keys.Add(Ctrl);
            if ((found & 0x400) != 0) keys.Add(Alt);
            keys.Add(found & 0xFF);
            return keys;
        }

        static List<int> FindUs(char sign)
        {
            char upper = char.ToUpperInvariant(sign);
            if (upper >= 'A' && upper <= 'Z')
                return sign == upper ? new List<int> { Shift, upper } : new List<int> { upper };
            int i = UsPlain.IndexOf(sign), j = UsShift.IndexOf(sign);
            return i >= 0 ? new List<int> { UsKeys[i] } : j >= 0 ? new List<int> { Shift, UsKeys[j] } : null;
        }

        static IntPtr ActiveLayout()
        {
            // Windows ascribes a console window to the program in it, which has no layout. Its input window is right.
            IntPtr window = Desktop.ActiveWindow(), input = ImmGetDefaultIMEWnd(window);
            int process;
            IntPtr layout = GetKeyboardLayout(GetWindowThreadProcessId(input == IntPtr.Zero ? window : input, out process));
            return layout != IntPtr.Zero ? layout : GetKeyboardLayout(0);
        }

        static void Send(int key, IntPtr layout, bool up)
        {
            // Arrows and the like share their codes with the number pad and need this mark to differ from it.
            bool extended = key >= 0x21 && key <= 0x28 || key >= 0x2C && key <= 0x2E || key >= 0x5B && key <= 0x5D ||
                            key == 0x90 || key == 0xA5 || key >= 0xAD && key <= 0xB3;
            Input.SendKey(key, MapVirtualKeyEx(key, 0, layout), (extended ? 0x0001 : 0) | (up ? 0x0002 : 0));
        }

        [DllImport("user32")] static extern bool OpenClipboard(IntPtr window);
        [DllImport("user32")] static extern bool EmptyClipboard();
        [DllImport("user32")] static extern IntPtr SetClipboardData(int format, IntPtr data);
        [DllImport("user32")] static extern bool CloseClipboard();
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern short VkKeyScanEx(char sign, IntPtr layout);
        [DllImport("user32")] static extern int MapVirtualKeyEx(int code, int how, IntPtr layout);
        [DllImport("user32")] static extern IntPtr GetKeyboardLayout(int thread);
        [DllImport("imm32")] static extern IntPtr ImmGetDefaultIMEWnd(IntPtr window);
        [DllImport("user32")] static extern int GetWindowThreadProcessId(IntPtr window, out int process);
    }

    static class Input
    {
        struct MouseData { public int X, Y, Wheel, Flags, Time; public IntPtr Extra; }
        struct KeyData { public short Key, Scan; public int Flags, Time; public IntPtr Extra; }

        [StructLayout(LayoutKind.Explicit)]
        struct Data
        {
            [FieldOffset(0)] public MouseData Mouse;
            [FieldOffset(0)] public KeyData Key;
        }

        struct Event { public int Type; public Data Data; }

        public static void SendMouse(int x, int y, int wheel, int flags)
        {
            var e = new Event { Type = 0 };
            e.Data.Mouse = new MouseData { X = x, Y = y, Wheel = wheel, Flags = flags };
            Send(e);
        }

        public static void SendKey(int key, int scan, int flags)
        {
            var e = new Event { Type = 1 };
            e.Data.Key = new KeyData { Key = (short)key, Scan = unchecked((short)scan), Flags = flags };
            Send(e);
        }

        static void Send(Event e)
        {
            if (SendInput(1, new[] { e }, Marshal.SizeOf(typeof(Event))) != 1)
                throw new Problem("Windows refused the input");
        }

        [DllImport("user32")] static extern int SendInput(int count, Event[] events, int size);
    }
}
