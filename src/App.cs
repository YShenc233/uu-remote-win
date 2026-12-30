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

[assembly: System.Reflection.AssemblyVersion("0.5.0.0")]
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
        internal readonly Label Probe,Last,Error,Advice;
        internal readonly CheckBox Backup;
        internal readonly NumericUpDown Port;
        internal readonly Button Back,Apply,Check,Releases,Inspect;
        internal readonly Label UpdateState;
        internal Details(float dpi):base(dpi)
        {
            LabelAt("设置与详情",24,11,320,41,21,true,ink);
            Back=ActionAt("返回",427,14,95,34,mint,sea);
            LabelAt("主接口检测",24,146,315,26,15,true,ink);
            Inspect=ActionAt("逐项检测",411,140,111,33,mint,sea);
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
            LabelAt("最近的客户端请求",24,203,493,26,15,true,ink);
            Last=LabelAt("还没有收到客户端请求",24,229,496,26,13,false,note);
            Last.AutoEllipsis=true;
            Advice=LabelAt("点「逐项检测」对比 UU 官网与四个接口。",24,252,498,28,13,false,note);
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

    // Reports contain only the fixed service names, stage, response status,
    // elapsed milliseconds and count. Never put local IPs or usernames on the clipboard.
    internal sealed class Checks : Sheet
    {
        internal readonly Button Back,Retry,Copy;
        internal readonly Label Summary,Hint;
        readonly Label[] rows=new Label[Diagnostics.Hosts.Length+1];
        readonly Action<string> copy;
        string header;

        internal Checks(float dpi,Action<string> copyText):base(dpi)
        {
            copy=copyText;
            LabelAt("UU 接口检测",24,11,300,41,21,true,ink);
            Back=ActionAt("返回",427,14,95,34,mint,sea);
            Summary=LabelAt("",24,66,500,30,16,true,ink);
            Hint=LabelAt("",24,95,500,26,13,false,note);
            for(int i=0;i<rows.Length;i++)
            {
                int y=133+54*i;
                bool website=i==Diagnostics.Hosts.Length;
                LabelAt(Diagnostics.Target(i),24,y,390,22,15,true,ink,"Consolas");
                if(website) LabelAt("官网对照",459,y,65,22,13,true,note);
                rows[i]=LabelAt("",24,y+22,500,22,14,false,note);
            }
            Copy=ActionAt("复制诊断结果",24,417,166,41,mint,sea);
            Retry=ActionAt("重新检测",361,417,161,41,sea,paper);
            Copy.Click+=delegate {
                if(!Copy.Enabled) return;
                try { copy(Report()); Copy.Text="已复制"; }
                catch(ExternalException) { Copy.Text="复制失败，请重试"; }
            };
            Clear();
        }
        internal string Report()
        {
            var text=new System.Text.StringBuilder();
            text.AppendLine(header).AppendLine(Summary.Text);
            for (int i=0;i<rows.Length;i++)
                text.Append(Diagnostics.Target(i)).Append("   ").AppendLine(rows[i].Text);
            return text.ToString();
        }
        internal void Clear()
        {
            header="";
            Copy.Enabled=false;
            Copy.Text="复制诊断结果";
            Summary.Text=Diagnostics.Reason(Phase.Changed);
            Hint.Text=Diagnostics.Advice(Phase.Changed);
            foreach(var row in rows) {row.Text="待检测";row.ForeColor=note;}
        }
        internal void BeginRun(int port)
        {
            Clear();
            string mode=port==0?"直连模式":"备用已开";
            header="UU Link "+Updates.Current+" · "+mode+" · "+DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            Summary.Text=mode+"  ·  正在逐项检测…";
            Hint.Text="同时检查四个接口和官网。报告不含账号、设备码或本机地址。";
            Back.Enabled=Retry.Enabled=false;
        }
        internal void SetRow(int i,ProbeResult result)
        {
            rows[i].ForeColor=result.Ok?sea:Hex("FFB5A7");
            rows[i].Text=result.Detail;
        }
        internal void Finish(ProbeResult[] results)
        {
            Back.Enabled=Retry.Enabled=true;
            if(results==null) { Clear();return; }
            foreach(var result in results)
                if(result.Stage==Phase.Changed) { Clear();return; }
            int passed=Diagnostics.CountPassed(results);
            bool site=results[Diagnostics.Hosts.Length].Ok;
            Summary.Text=passed+" / "+Diagnostics.Hosts.Length+" 个接口可达  ·  "+
                (site?"官网可达":"官网未通过")+"  ·  "+DateTime.Now.ToString("HH:mm:ss");
            Hint.Text=passed==Diagnostics.Hosts.Length?"请在 UU 远程中检测并刷新设备列表，确认客户端已上线。":
                site?"官网有回应。请复制检测结果，反馈未通过的接口和失败阶段。":
                "请查看各项的失败阶段。仅凭检测结果无法判断校园网认证状态。";
            Copy.Enabled=true;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using(var pen=new Pen(line))
                foreach(int y in new[]{59,126,180,234,288,342,396})
                    e.Graphics.DrawLine(pen,Px(24),Px(y),Px(524),Px(y));
        }
    }

    class PanelWindow : Form
    {
        readonly Bridge bridge;
        readonly Guide guide;
        readonly Details details;
        readonly Checks checks;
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
            checks=new Checks(dpi,Clipboard.SetText) { Visible=false };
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
            Controls.Add(checks);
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
            bridge.NetworkChanged+=InvalidateResult;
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
            details.Inspect.Click+=async delegate {
                AutoScrollPosition=Point.Empty;
                details.Visible=false;
                checks.Visible=true;
                await TestAll();
            };
            checks.Retry.Click+=async delegate { await TestAll(); };
            checks.Back.Click+=delegate { checks.Visible=false;SwitchPage(true); };
            Shown+=delegate { if(startInTray) Hide(); else guide.Test.Select(); };
            FormClosing+=delegate(object sender,FormClosingEventArgs e) {
                if(!exiting && e.CloseReason==CloseReason.UserClosing)
                { e.Cancel=true; Hide(); }
            };
            FormClosed+=delegate {
                timer.Dispose();
                trayIcon.Visible=false; trayIcon.Dispose(); menu.Dispose();
                bridge.NetworkChanged-=InvalidateResult;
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
                details.Last.Text="还没有收到客户端请求";
                checks.Clear();
                details.Advice.Text="请返回主界面重新检测。";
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

        void InvalidateResult()
        {
            if(IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)delegate{
                    if(IsDisposed) return;
                    guide.SetMode(bridge.FallbackPort);
                    guide.Status.Text=Diagnostics.Reason(Phase.Changed);
                    guide.Status.ForeColor=guide.ink;
                    guide.Test.Text="重新检测";
                    details.Probe.Text="等待在当前网络重新检测";
                    details.Advice.Text=Diagnostics.Advice(Phase.Changed);
                    details.Last.Text="还没有收到客户端请求";
                    checks.Clear();
                });
            }
            catch(InvalidOperationException) { }
        }

        async Task<ProbeResult> CheckHost(int i,NetworkState initial)
        {
            ProbeResult result;
            try
            {
                result=await Task.Run(()=>bridge.Probe(Diagnostics.Target(i)));
            }
            catch(Exception)
            {
                var trace=new Diagnostics();
                trace.Reach(Phase.Unknown);
                result=new ProbeResult(trace,0);
            }
            if(!IsDisposed && initial==bridge.CurrentNetwork) checks.SetRow(i,result);
            return result;
        }

        async Task TestAll()
        {
            if(!checks.Retry.Enabled) return;
            var initial=bridge.CurrentNetwork;
            checks.BeginRun(bridge.FallbackPort);
            var jobs=new Task<ProbeResult>[Diagnostics.Hosts.Length+1];
            for(int i=0;i<jobs.Length;i++) jobs[i]=CheckHost(i,initial);
            var results=await Task.WhenAll(jobs);
            if(IsDisposed) return;
            checks.Finish(initial==bridge.CurrentNetwork ? results : null);
            if(initial==bridge.CurrentNetwork)
            {
                ShowProbe(results[0]);
                guide.ShowResult(Diagnostics.CountPassed(results)==Diagnostics.Hosts.Length,Diagnostics.Summary(results));
            }
            checks.Back.Select();
        }

        void ShowProbe(ProbeResult result)
        {
            details.Probe.Text=DateTime.Now.ToString("HH:mm:ss")+"   "+result.Detail;
            details.Advice.Text=Diagnostics.Advice(result.Stage);
            guide.ShowResult(result.Ok,result.Headline);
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
                var initial=bridge.CurrentNetwork;
                ProbeResult state=await Task.Run(()=>bridge.Probe());
                if(IsDisposed || initial!=bridge.CurrentNetwork) return;
                ShowProbe(state);
            }
            catch(Exception e)
            {
                if(IsDisposed) return;
                details.Probe.Text=DateTime.Now.ToString("HH:mm:ss")+"   "+e.GetType().Name;
                details.Advice.Text="检测未完成。请重试，若仍失败请提供上方错误类型。";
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
