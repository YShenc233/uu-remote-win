using Microsoft.Win32;
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace UULink
{
    static class App
    {
        internal const string Title = "UU Link · Windows";
        internal const string Product = @"Software\UULinkWin";
        internal const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        internal const string LaunchName = "UULinkWin";
        const string ShowEvent = @"Local\UULinkWin.Show.17891";

        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool first;
            using (var signal = new EventWaitHandle(false,EventResetMode.AutoReset,ShowEvent,out first))
            {
                if (!first) { signal.Set(); return 0; }
                try
                {
                    bool tray = Array.IndexOf(args,"--tray") >= 0;
                    using (var panel = new PanelWindow(signal,tray))
                        Application.Run(panel);
                    return 0;
                }
                catch (Exception e)
                {
                    MessageBox.Show(e is SocketException ?
                        "无法在 127.0.0.1:17891 启动。请检查其他连接助手是否已占用该端口。" :
                        "启动失败 · " + e.Message,Title,MessageBoxButtons.OK,MessageBoxIcon.Warning);
                    return 1;
                }
            }
        }
    }

    class PanelWindow : Form
    {
        readonly Color ink = Color.FromArgb(20,40,65);
        readonly Color muted = Color.FromArgb(73,95,116);
        readonly Color ocean = Color.FromArgb(0,108,106);
        readonly Color pale = Color.FromArgb(225,245,242);
        readonly Bridge bridge;
        readonly Label result;
        readonly Label last;
        readonly NumericUpDown port;
        readonly CheckBox backup;
        readonly CheckBox auto;
        readonly Button check;
        readonly NotifyIcon trayIcon;
        readonly System.Windows.Forms.Timer timer;
        bool exiting;
        bool updating;
        readonly string command = "\"" + Application.ExecutablePath + "\" --tray";

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr handle);

        static Icon Mark()
        {
            using (var bmp = new Bitmap(64,64))
            using (var g = Graphics.FromImage(bmp))
            using (var pen = new Pen(Color.FromArgb(102,239,205),7))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var dark = new SolidBrush(Color.FromArgb(14,41,64)))
                    g.FillEllipse(dark,0,0,64,64);
                pen.StartCap=pen.EndCap=LineCap.Round;
                g.DrawArc(pen,11,18,27,27,45,270);
                g.DrawArc(pen,26,18,27,27,225,270);
                IntPtr handle = bmp.GetHicon();
                try { using (Icon i=Icon.FromHandle(handle)) return (Icon)i.Clone(); }
                finally { DestroyIcon(handle); }
            }
        }

        internal PanelWindow(EventWaitHandle signal, bool startInTray)
        {
            Text = App.Title;
            Icon = Mark();
            BackColor = Color.White;
            ForeColor = ink;
            Font = new Font("Microsoft YaHei UI",10f);
            AutoScaleDimensions = new SizeF(96,96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(512,426);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;

            TextAt("UU Link",24,14,200,40,20,true,ink);
            Label online = TextAt("●   正在监听",366,23,118,30,10,true,ocean);
            online.TextAlign = ContentAlignment.MiddleCenter;
            online.BackColor = pale;
            TextAt("在 UU 远程 → 设置 → 网络 → 手动设置中填写",25,62,470,27,10,false,muted);
            Label endpoint = TextAt("  SOCKS5      127.0.0.1      17891",26,96,460,54,15,true,ink);
            endpoint.BackColor = Color.FromArgb(241,246,250);
            endpoint.Font = new Font("Consolas",15f,FontStyle.Bold);

            int saved = 0;
            using (var key = Registry.CurrentUser.OpenSubKey(App.Product))
            {
                if (key != null) Int32.TryParse(Convert.ToString(key.GetValue("FallbackPort",0)),out saved);
            }
            if (saved < 0 || saved > 65535 || saved == Bridge.Port) saved=0;
            backup = new CheckBox { Text="直连失败时使用本机 SOCKS5 备用端口", Checked=saved!=0 };
            Place(backup,26,163,342,32);
            port = new NumericUpDown { Minimum=1,Maximum=65535,Value=saved==0?7897:saved,Enabled=saved!=0 };
            Place(port,383,166,102,32);
            auto = new CheckBox { Text="登录 Windows 时启动并最小化到托盘" };
            using (var key = Registry.CurrentUser.OpenSubKey(App.Run))
                auto.Checked = key != null && command.Equals(key.GetValue(App.LaunchName));
            Place(auto,26,201,450,32);

            result = TextAt("等待检测",26,247,462,29,12,true,ink);
            last = TextAt("仅转发 UU 相关 HTTPS 连接",26,278,462,27,9,false,muted);
            last.AutoEllipsis=true;
            check = MakeButton("检测连接",26,320,172,ocean,Color.White);
            Button hide = MakeButton("收起到托盘",211,320,145,pale,ocean);
            Button quit = MakeButton("退出",369,320,117,Color.FromArgb(241,246,250),muted);
            TextAt("退出前，请先将 UU 远程改回“不使用代理”。",26,379,465,30,9,false,muted);
            var menu = new ContextMenuStrip();
            menu.Items.Add("打开 UU Link",null,(s,e)=>ShowPanel());
            menu.Items.Add("退出",null,(s,e)=>Quit());
            trayIcon = new NotifyIcon { Icon=Icon, Text=App.Title, ContextMenuStrip=menu };
            trayIcon.DoubleClick += (s,e)=>ShowPanel();

            bridge = new Bridge(Report) { FallbackPort=saved };
            bridge.Start();
            trayIcon.Visible=true;
            timer = new System.Windows.Forms.Timer { Interval=400 };
            timer.Tick += delegate { if (signal.WaitOne(0)) ShowPanel(); };
            timer.Start();
            backup.CheckedChanged += delegate { SavePort(); };
            port.ValueChanged += delegate { if (backup.Checked) SavePort(); };
            auto.CheckedChanged += delegate { SaveStartup(); };
            check.Click += async delegate { await Test(); };
            hide.Click += delegate { Hide(); };
            quit.Click += delegate { Quit(); };
            Shown += delegate { if (startInTray) Hide(); };
            FormClosing += delegate(object sender,FormClosingEventArgs e) {
                if (!exiting && e.CloseReason == CloseReason.UserClosing)
                { e.Cancel=true; Hide(); }
            };
            FormClosed += delegate {
                timer.Dispose();
                trayIcon.Visible=false; trayIcon.Dispose(); menu.Dispose();
                bridge.Dispose();
            };
        }

        void Place(Control item,int x,int y,int width,int height)
        {
            item.SetBounds(x,y,width,height);
            Controls.Add(item);
        }

        Label TextAt(string text,int x,int y,int w,int h,float size,bool bold,Color color)
        {
            var label = new Label { Text=text, ForeColor=color, TextAlign=ContentAlignment.MiddleLeft,
                Font=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular) };
            Place(label,x,y,w,h);
            return label;
        }

        Button MakeButton(string text,int x,int y,int w,Color fill,Color fg)
        {
            var button = new Button { Text=text, BackColor=fill, ForeColor=fg,
                FlatStyle=FlatStyle.Flat, Cursor=Cursors.Hand };
            button.FlatAppearance.BorderSize=0;
            Place(button,x,y,w,43);
            return button;
        }

        void Report(string message)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try { BeginInvoke((Action)(()=>last.Text=DateTime.Now.ToString("HH:mm:ss")+"   "+message)); }
            catch (InvalidOperationException) { }
        }

        void SavePort()
        {
            if (updating) return;
            int value=backup.Checked?(int)port.Value:0;
            if (value == Bridge.Port)
            {
                result.Text="备用端口不能与监听端口相同";
                updating=true;
                port.Value=bridge.FallbackPort == 0 ? 7897 : bridge.FallbackPort;
                updating=false;
                return;
            }
            port.Enabled=backup.Checked;
            bridge.FallbackPort=value;
            result.Text="设置已更新，请重新检测";
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(App.Product))
                    key.SetValue("FallbackPort",value,RegistryValueKind.DWord);
            }
            catch (Exception) { result.Text="设置仅在本次运行有效"; }
        }

        void SaveStartup()
        {
            if (updating) return;
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(App.Run))
                {
                    if (auto.Checked) key.SetValue(App.LaunchName,command);
                    else if (command.Equals(key.GetValue(App.LaunchName)))
                        key.DeleteValue(App.LaunchName,false);
                }
            }
            catch (Exception)
            {
                updating=true; auto.Checked=!auto.Checked; updating=false;
                result.Text="无法保存登录启动设置";
            }
        }

        async Task Test()
        {
            check.Enabled=backup.Enabled=port.Enabled=false;
            result.ForeColor=ink;
            result.Text="正在验证 UU 接口的证书和 HTTP 响应…";
            try
            {
                string state=await Task.Run(()=>Bridge.Probe(Bridge.Port));
                result.ForeColor=ocean;
                result.Text="接口可达   ·   "+state;
            }
            catch (Exception e)
            {
                result.ForeColor=Color.FromArgb(170,65,30);
                result.Text="检测失败   ·   "+e.GetType().Name;
            }
            finally { check.Enabled=backup.Enabled=true; port.Enabled=backup.Checked; }
        }

        void ShowPanel() { Show(); WindowState=FormWindowState.Normal; Activate(); }
        void Quit() { exiting=true; Close(); }
    }
}
