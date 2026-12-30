using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace UULink
{
    // Logical pixels, scaled once at the system DPI. Keep native keyboard and UIA buttons.
    internal class Sheet : Panel
    {
        internal static Color Hex(string value) { return ColorTranslator.FromHtml("#"+value); }
        internal readonly Color ink=Hex("F2F8FF"), sea=Hex("98DCCF"), mint=Hex("25334A"),
            note=Hex("A5B9D2"), paper=Hex("141C2B"), line=Hex("31415B");
        internal readonly float scale;
        internal int Px(int n) { return (int)Math.Round(n*scale); }
        internal Sheet(float dpi)
        {
            scale=dpi/96f;
            BackColor=paper;
            ForeColor=ink;
            Size=new Size(Px(548),Px(478));
            DoubleBuffered=true;
            Font=Face(14,false);
        }
        internal Font Face(float size,bool bold,string family="Microsoft YaHei UI")
        {
            return new Font(family,size*scale,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
        }
        internal T Put<T>(T c,int x,int y,int w,int h) where T:Control
        {
            c.SetBounds(Px(x),Px(y),Px(w),Px(h));
            c.TabIndex=Controls.Count;
            Controls.Add(c);
            return c;
        }
        internal Label LabelAt(string text,int x,int y,int w,int h,float size,bool bold,
            Color color,string family="Microsoft YaHei UI")
        {
            return Put(new Label { Text=text, TextAlign=ContentAlignment.MiddleLeft,
                Font=Face(size,bold,family), ForeColor=color,BackColor=Color.Transparent,
                UseMnemonic=false },x,y,w,h);
        }
        internal Button ActionAt(string text,int x,int y,int w,int h,Color bg,Color fg,int size=14,Color surface=default(Color))
        {
            return Put(new Key { Surface=surface, Text=text, BackColor=bg, ForeColor=fg, Font=Face(size,true),
                FlatStyle=FlatStyle.Flat, Cursor=Cursors.Hand, UseVisualStyleBackColor=false },x,y,w,h);
        }

        internal static void Box(Graphics g,Color fill,Color border,float x,float y,float w,float h,float r)
        {
            using(var path=new GraphicsPath())
            using(var brush=new SolidBrush(fill))
            using(var pen=new Pen(border,1.25f))
            {
                float d=2*r;
                path.AddArc(x,y,d,d,180,90);
                path.AddArc(x+w-d,y,d,d,270,90);
                path.AddArc(x+w-d,y+h-d,d,d,0,90);
                path.AddArc(x,y+h-d,d,d,90,90);
                path.CloseFigure();
                g.FillPath(brush,path);
                if (border!=fill) g.DrawPath(pen,path);
            }
        }
        sealed class Key : Button
        {
            internal Color Surface;
            bool hover;
            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover=true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover=false; Invalidate(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g=e.Graphics;
                g.Clear(Surface.IsEmpty?Parent.BackColor:Surface);
                g.SmoothingMode=SmoothingMode.AntiAlias;
                var fill=Enabled?(hover?ControlPaint.Light(BackColor,.12f):BackColor):Hex("30435C");
                Box(g,fill,fill,0,0,Width-1,Height-1,Height*.23f);
                TextRenderer.DrawText(g,Text,Font,ClientRectangle,Enabled?ForeColor:Hex("C2DAFA"),
                    TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
                if(Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-4,-4),ForeColor,fill);
            }
        }
    }

    internal sealed class Guide : Sheet
    {
        internal readonly Button Test,Settings,Prompt,Minimize,Exit,Address,Port;
        internal readonly CheckBox Startup;
        internal readonly Label Status,Mode;
        internal readonly string Instructions;
        readonly System.Windows.Forms.Timer feedback=new System.Windows.Forms.Timer { Interval=1800 };
        readonly Action<string> copy;
        internal readonly Button Help;
        int bars;
        internal Guide(float dpi,Action<string> copyText) : base(dpi)
        {
            copy=copyText;
            using(var reader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("codex.txt")))
                Instructions=reader.ReadToEnd().Trim();

            LabelAt("UU Link",23,13,90,37,18,true,ink,"Segoe UI");
            LabelAt("杭电校园网",117,17,119,30,13,false,ink);
            Settings=ActionAt("设置与详情",415,16,110,34,paper,ink,13);
            Settings.TabIndex=100;
            Status=LabelAt("检测 UU 服务器",22,142,504,36,22,true,ink);
            Mode=LabelAt("",22,180,504,26,14,false,sea);
            Status.TextAlign=Mode.TextAlign=ContentAlignment.MiddleCenter;
            Test=ActionAt("检测连接",190,222,168,42,sea,paper,16);
            Help=ActionAt("如何配置  →",212,274,124,30,paper,ink,13);
            for(int i=0;i<3;i++)
                LabelAt(new[]{"协议类型","代理地址","端口"}[i],30+165*i,322,150,24,13,false,note)
                    .TextAlign=ContentAlignment.MiddleCenter;
            LabelAt("SOCKS5",30,355,150,36,16,true,ink,"Consolas").TextAlign=ContentAlignment.MiddleCenter;
            Address=ActionAt(HostText,195,355,150,36,mint,sea,14);
            Port=ActionAt(PortText,360,355,150,36,mint,sea,14);
            Address.AccessibleName="复制地址 127.0.0.1";
            Port.AccessibleName="复制端口 17891";
            Startup=Put(new CheckBox{Text="登录时自动启动",ForeColor=ink,Font=Face(13,false)},26,422,146,36);
            Prompt=ActionAt("复制 Codex 提示词",174,422,147,36,paper,ink,13);
            Minimize=ActionAt("收起到托盘",334,422,114,36,mint,ink,13);
            Exit=ActionAt("退出",455,422,70,36,paper,ink,13);
            Help.Click+=delegate {
                using(var window=new Form { Text="如何配置 UU 远程", StartPosition=FormStartPosition.CenterParent,
                    FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,
                    BackColor=paper,AutoScaleMode=AutoScaleMode.None,ShowInTaskbar=false,AutoScroll=true })
                using(var instructions=new Sheet(dpi))
                {
                    instructions.Size=new Size(Px(500),Px(362));
                    instructions.LabelAt("在网易 UU 远程里配置",23,16,455,36,21,true,ink);
                    instructions.LabelAt("01    检测 UU 主接口",23,67,451,26,15,true,sea);
                    instructions.LabelAt("确认 i-HDU 能上网，在助手点「检测连接」。",23,95,451,23,14,false,ink);
                    instructions.LabelAt("02    设置 → 网络 → 代理设置 → 手动设置",23,132,451,26,15,true,sea);
                    instructions.LabelAt("选择 SOCKS5，地址填 127.0.0.1，端口填 17891。",23,160,451,24,14,false,ink);
                    instructions.LabelAt("用户名和密码都留空。",23,185,451,23,14,false,ink);
                    instructions.LabelAt("03    在 UU 中检测并启用",23,222,451,26,15,true,sea);
                    instructions.LabelAt("刷新设备列表，确认 -100 消失。保持助手在托盘运行。",23,250,451,24,14,false,ink);
                    Button close=instructions.ActionAt("知道了",351,301,124,39,sea,paper);
                    close.DialogResult=DialogResult.OK;
                    window.AcceptButton=window.CancelButton=close;
                    App.DarkCaption(window);
                    window.ClientSize=new Size(instructions.Width,Math.Min(instructions.Height,Screen.FromControl(this).WorkingArea.Height-Px(50)));
                    window.Controls.Add(instructions);
                    window.ShowDialog(this);
                }
            };
            feedback.Tick+=delegate { ResetCopy(); };
            Address.Click+=delegate { Copy(Address,"127.0.0.1"); };
            Port.Click+=delegate { Copy(Port,"17891"); };
            Prompt.Click+=delegate { Copy(Prompt,Instructions); };
            SetMode(0);
        }
        const string HostText="127.0.0.1  复制",PortText="17891  复制";

        void ResetCopy()
        {
            feedback.Stop();
            Address.Text=HostText; Port.Text=PortText;
            Prompt.Text="复制 Codex 提示词";
        }
        void Copy(Button key,string value)
        {
            ResetCopy();
            try { copy(value); key.Text="已复制"; }
            catch(System.Runtime.InteropServices.ExternalException) { key.Text="请重试"; }
            feedback.Start();
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing) feedback.Dispose();
            base.Dispose(disposing);
        }
        internal void SetMode(int port)
        {
            Mode.ForeColor=port==0?sea:Hex("FFCA79");
            Mode.Text=port==0?"直连模式":"备用已开  ·  "+port;
            Signal(0);
        }
        internal void Signal(int count)
        {
            bars=count;
            Invalidate(new Rectangle(Px(239),Px(74),Px(70),Px(58)));
        }
        internal void ShowResult(bool ok,string message=null)
        {
            Status.Text=message??(ok?"UU 服务器可达":"检测失败，请查看详情");
            Status.ForeColor=ok?ink:Hex("FFB5A7");
            Signal(ok?5:-1);
            Test.Text=ok?"重新检测":"重试";
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g=e.Graphics;
            var saved=g.Save();
            g.ScaleTransform(scale,scale);
            using(var pen=new Pen(line))
            using(var fill=new SolidBrush(sea))
            using(var off=new SolidBrush(Hex("425773")))
            {
                foreach(int y in new[]{61,310,404}) g.DrawLine(pen,24,y,524,y);
                for(int i=0;i<5;i++) g.FillRectangle(i<bars?fill:off,244+i*13,116-9*i,8,11+9*i);
                if(bars<0)
                {
                    pen.Width=3;
                    pen.Color=Hex("FFB5A7");
                    g.DrawLine(pen,241,127,305,77);
                }
            }
            g.Restore(saved);
        }
    }
}
