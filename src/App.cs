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

[assembly: System.Reflection.AssemblyVersion("0.4.0.0")]
namespace UULink
{
    static class App
    {
        internal const string Title = "UU Link 连接助手";
        internal const string Product = @"Software\UULinkWin";
        internal const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        internal const string LaunchName = "UULinkWin";
        internal static bool SameStartup(string expected, object saved)
        {
            return String.Equals(expected,saved as string,StringComparison.OrdinalIgnoreCase);
        }
        const string ShowEvent = @"Local\UULinkWin.Show.17891";

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
        internal static void DarkCaption(Form form)
        {
            if(SystemInformation.HighContrast) return;
            int enabled=1;
            // DWMWA_USE_IMMERSIVE_DARK_MODE. Older Windows versions ignore unsupported attributes.
            DwmSetWindowAttribute(form.Handle,20,ref enabled,sizeof(int));
        }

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

    internal sealed class Details : Sheet
    {
        internal readonly Label Probe,Last,Error;
        internal readonly CheckBox Backup;
        internal readonly NumericUpDown Port;
        internal readonly Button Back,Apply,Check,Releases;
        internal readonly Label UpdateState;
        internal Details(float dpi):base(dpi)
        {
            LabelAt("设置与详情",24,11,320,41,21,true,ink);
            Back=ActionAt("返回",427,14,95,34,mint,sea);
            LabelAt("最近一次检测",24,146,493,26,15,true,ink);
            LabelAt("当前版本   v"+Updates.Current,24,70,268,26,15,true,ink);
            UpdateState=LabelAt("点击检查 GitHub 最新正式版",24,96,283,24,13,false,note);
            Check=ActionAt("检查更新",316,77,107,37,sea,paper);
            Releases=ActionAt("发布页",434,77,88,37,mint,sea);
            Check.Click+=async delegate { await CheckUpdates(); };
            Releases.Click+=delegate {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Updates.Page) { UseShellExecute=true }); }
                catch(Exception) { MessageBox.Show(this,Updates.Page,"请手动打开发布页"); }
            };
            Probe=LabelAt("还没有检测",24,172,493,26,14,false,note);
            LabelAt("最近一次连接记录",24,203,493,26,15,true,ink);
            Last=LabelAt("暂无连接记录",24,229,496,26,13,false,note);
            Last.AutoEllipsis=true;
            LabelAt("HTTP 404 也可能表示接口可达。请在 UU 中确认是否已上线。",24,252,498,28,13,false,note);
            Backup=Put(new CheckBox { Text="允许使用本机 SOCKS5 备用端口" },28,302,343,36);
            Port=Put(new NumericUpDown { Minimum=1, Maximum=65535, Value=7897,
                AccessibleName="备用端口", BackColor=mint, ForeColor=ink, Enabled=false },395,307,123,33);
            Backup.CheckedChanged+=delegate { Port.Enabled=Backup.Checked; };
            LabelAt("只用校园网时请关闭。开启后，连接较慢时会尝试另一项本机服务，",24,342,500,23,13,false,note);
            LabelAt("该服务可见目标域名。UU 远程里的端口始终填 17891。",24,367,500,23,13,false,note);
            Error=LabelAt("",24,410,344,50,13,true,Hex("FFB5A7"));
            Apply=ActionAt("保存设置",382,415,140,42,sea,paper);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using(var pen=new Pen(line))
                foreach(int y in new[]{59,132,291,400}) e.Graphics.DrawLine(pen,Px(24),Px(y),Px(524),Px(y));
        }
        internal async Task CheckUpdates()
        {
            if(!Check.Enabled) return;
            Check.Enabled=false;
            UpdateState.ForeColor=note;
            UpdateState.Text="正在查询 GitHub…";
            try
            {
                Version latest=await Task.Run(()=>Updates.Latest());
                if(IsDisposed) return;
                UpdateState.ForeColor=sea;
                UpdateState.Text=latest>Updates.Current ? "发现 v"+latest+"，请到发布页下载" :
                    latest==Updates.Current ? "已是最新正式版" : "当前版本高于已发布版本";
            }
            catch(Exception)
            {
                if(IsDisposed) return;
                UpdateState.ForeColor=Hex("FFB5A7");
                UpdateState.Text="查询失败，请重试或打开发布页";
            }
            finally { if(!IsDisposed) Check.Enabled=true; }
        }

        internal void LoadPort(int saved)
        {
            Error.Text="";
            Backup.Checked=saved!=0;
            Port.Value=saved==0?7897:saved;
        }
        internal bool ReadPort(out int value)
        {
            value=Backup.Checked?(int)Port.Value:0;
            Error.Text=value==Bridge.Port?"备用端口不能填 17891。":"";
            return value!=Bridge.Port;
        }
    }

    class PanelWindow : Form
    {
        readonly Bridge bridge;
        readonly Guide guide;
        readonly Details details;
        readonly NotifyIcon trayIcon;
        readonly System.Windows.Forms.Timer timer;
        bool exiting,updating;
        readonly string command = "\"" + Application.ExecutablePath + "\" --tray";

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr handle);

        static Icon Mark()
        {
            using (var bmp = new Bitmap(64,64))
            using (var g = Graphics.FromImage(bmp))
            using (var pen = new Pen(Color.FromArgb(152,220,207),7))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var dark = new SolidBrush(Color.FromArgb(20,28,43)))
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
            Text=App.Title;
            Icon=Mark();
            AutoScaleMode=AutoScaleMode.None;
            float dpi;
            using(var g=CreateGraphics()) dpi=g.DpiX;
            guide=new Guide(dpi,Clipboard.SetText);
            details=new Details(dpi) { Visible=false };
            BackColor=guide.BackColor;
            AutoScroll=true;
            FormBorderStyle=FormBorderStyle.FixedSingle;
            MaximizeBox=false;
            StartPosition=FormStartPosition.CenterScreen;
            App.DarkCaption(this);
            var work=Screen.FromHandle(Handle).WorkingArea;
            int h=Math.Min(guide.Height,work.Height-guide.Px(58));
            ClientSize=new Size(Math.Min(work.Width-24,guide.Width+
                (h<guide.Height?SystemInformation.VerticalScrollBarWidth:0)),h);
            Controls.Add(guide);
            Controls.Add(details);
            int saved=0;
            using(var key=Registry.CurrentUser.OpenSubKey(App.Product))
                if(key!=null) Int32.TryParse(Convert.ToString(key.GetValue("FallbackPort",0)),out saved);
            if(saved<0 || saved>65535 || saved==Bridge.Port) saved=0;
            guide.SetMode(saved);
            using(var key=Registry.CurrentUser.OpenSubKey(App.Run))
                guide.Startup.Checked=key!=null && App.SameStartup(command,key.GetValue(App.LaunchName));

            var menu=new ContextMenuStrip();
            menu.Items.Add("打开 UU Link",null,(s,e)=>ShowPanel());
            menu.Items.Add("退出",null,(s,e)=>Quit());
            trayIcon=new NotifyIcon { Icon=Icon,Text=App.Title,ContextMenuStrip=menu };
            trayIcon.DoubleClick+=delegate { ShowPanel(); };
            bridge=new Bridge(Report) { FallbackPort=saved };
            bridge.Start();
            trayIcon.Visible=true;
            timer=new System.Windows.Forms.Timer { Interval=400 };
            timer.Tick+=delegate { if(signal.WaitOne(0)) ShowPanel(); };
            timer.Start();
            guide.Startup.CheckedChanged+=delegate { SaveStartup(); };
            guide.Test.Click+=async delegate { await Test(); };
            guide.Minimize.Click+=delegate { Hide(); };
            guide.Exit.Click+=delegate { Quit(); };
            guide.Settings.Click+=delegate {
                details.LoadPort(bridge.FallbackPort);
                SwitchPage(true);
            };
            details.Back.Click+=delegate { SwitchPage(false); };
            details.Apply.Click+=delegate { SavePort(); };
            Shown+=delegate { if(startInTray) Hide(); else guide.Test.Select(); };
            FormClosing+=delegate(object sender,FormClosingEventArgs e) {
                if(!exiting && e.CloseReason==CloseReason.UserClosing)
                { e.Cancel=true; Hide(); }
            };
            FormClosed+=delegate {
                timer.Dispose();
                trayIcon.Visible=false; trayIcon.Dispose(); menu.Dispose();
                bridge.Dispose();
            };
        }

        void SwitchPage(bool settings)
        {
            AutoScrollPosition=Point.Empty;
            guide.Visible=!settings;
            details.Visible=settings;
            if(settings) details.Back.Select(); else guide.Test.Select();
        }

        void Report(string message)
        {
            if(!IsHandleCreated || IsDisposed) return;
            try { BeginInvoke((Action)(()=>details.Last.Text=DateTime.Now.ToString("HH:mm:ss")+"   "+message)); }
            catch(InvalidOperationException) { }
        }

        void SavePort()
        {
            int value;
            if(!details.ReadPort(out value)) return;
            if(value!=bridge.FallbackPort)
            {
                try
                {
                    using(var key=Registry.CurrentUser.CreateSubKey(App.Product))
                        key.SetValue("FallbackPort",value,RegistryValueKind.DWord);
                }
                catch(Exception) { details.Error.Text="无法保存设置，仍使用原有模式。"; return; }
                bridge.FallbackPort=value;
                guide.SetMode(value);
                guide.Status.ForeColor=guide.ink;

                guide.Status.Text="模式已更改，请重新检测";
                guide.Test.Text="检测连接";
                details.Probe.Text="模式已更改，等待检测";
            }
            SwitchPage(false);
        }

        void SaveStartup()
        {
            if(updating) return;
            try
            {
                using(var key=Registry.CurrentUser.CreateSubKey(App.Run))
                {
                    if(guide.Startup.Checked) key.SetValue(App.LaunchName,command);
                    else if(App.SameStartup(command,key.GetValue(App.LaunchName)))
                        key.DeleteValue(App.LaunchName,false);
                }
            }
            catch(Exception)
            {
                updating=true; guide.Startup.Checked=!guide.Startup.Checked; updating=false;
                MessageBox.Show(this,"无法保存登录启动设置。",App.Title);
            }
        }

        async Task Test()
        {
            guide.Test.Enabled=guide.Settings.Enabled=false;
            guide.Status.ForeColor=guide.ink;
            guide.Status.Text="正在检测…";
            guide.Signal(3);
            guide.Test.Text="检测中…";
            try
            {
                string state=await Task.Run(()=>Bridge.Probe(Bridge.Port));
                if(IsDisposed) return;
                details.Probe.Text=DateTime.Now.ToString("HH:mm:ss")+"   "+state;
                guide.ShowResult(true);
            }
            catch(Exception e)
            {
                if(IsDisposed) return;
                details.Probe.Text=DateTime.Now.ToString("HH:mm:ss")+"   "+e.GetType().Name;
                guide.ShowResult(false);
            }
            finally
            {
                if(!IsDisposed) guide.Test.Enabled=guide.Settings.Enabled=true;
            }
        }

        void ShowPanel() { Show(); WindowState=FormWindowState.Normal; Activate(); }
        void Quit()
        {
            if(MessageBox.Show("若 UU 远程仍在使用助手，请先恢复原代理设置，否则会断开连接。\n确定退出 UU Link 吗？",
                App.Title,MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)
                !=DialogResult.OK) return;
            exiting=true; Close();
        }
    }
}
