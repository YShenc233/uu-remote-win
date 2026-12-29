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
        internal readonly Color ink=Hex("182F32"), sea=Hex("056B59"), mint=Hex("D5F6E9"),
            note=Hex("506664"), paper=Hex("FFFEF8"), sun=Hex("FFE58A"), line=Hex("CFDDD6");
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
                var fill=Enabled?(hover?ControlPaint.Dark(BackColor,.06f):BackColor):Hex("DEE9E6");
                Box(g,fill,fill,0,0,Width-1,Height-1,Height*.23f);
                TextRenderer.DrawText(g,Text,Font,ClientRectangle,Enabled?ForeColor:Hex("485E58"),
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
        internal readonly Label Status,Hint,Mode;
        internal readonly string Instructions;
        readonly System.Windows.Forms.Timer feedback=new System.Windows.Forms.Timer { Interval=1800 };
        readonly Action<string> copy;
        internal Guide(float dpi,Action<string> copyText) : base(dpi)
        {
            copy=copyText;
            using(var reader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("codex.txt")))
                Instructions=reader.ReadToEnd().Trim();
            LabelAt("UU Link",69,12,121,42,26,true,ink,"Segoe UI");
            Mode=LabelAt("",198,19,210,30,13,true,sea);
            Settings=ActionAt("设置与详情",417,17,108,34,Hex("EAF1ED"),ink,13);

            Status=LabelAt("先检测 UU 服务器",69,82,296,30,18,true,ink);
            Hint=LabelAt("先完成校园网认证，再点「检测连接」。",70,113,309,24,13,false,note);
            Test=ActionAt("检测连接",391,88,132,45,sea,Color.White,15);
            LabelAt("打开网易 UU 远程，填入这三项",69,159,450,30,17,true,ink);
            LabelAt("设置  →  网络  →  代理设置  →  手动设置",70,191,452,23,14,false,note);
            LabelAt("协议",84,231,76,21,13,false,note);
            LabelAt("地址",183,231,80,21,13,false,note);
            LabelAt("端口",384,231,75,21,13,false,note);
            LabelAt("SOCKS5",83,252,83,30,18,true,ink,"Consolas");
            LabelAt("127.0.0.1",182,252,103,30,18,true,ink,"Consolas");
            LabelAt("17891",383,252,63,30,18,true,ink,"Consolas");
            Address=ActionAt("复制",295,251,57,30,mint,sea,13,Hex("F2F7F2"));
            Port=ActionAt("复制",454,251,57,30,mint,sea,13,Hex("F2F7F2"));
            Address.AccessibleName="复制地址 127.0.0.1";
            Port.AccessibleName="复制端口 17891";
            LabelAt("用户名、密码都留空。",70,296,424,22,13,false,note);
            LabelAt("在 UU 中点「检测」，通过后点「启用」",69,330,462,30,17,true,ink);
            LabelAt("刷新设备列表，确认 -100 消失。保持助手在托盘运行。",70,361,462,24,13,false,note);
            Startup=Put(new CheckBox { Text="登录时自动启动",ForeColor=ink,Font=Face(13,false) },24,420,141,34);
            Prompt=ActionAt("复制 Codex 提示词",167,418,154,38,paper,sea,13);
            Minimize=ActionAt("收起到托盘",333,418,115,38,mint,sea,13);
            Exit=ActionAt("退出",459,418,65,38,paper,note,13);
            Settings.TabIndex=100;
            feedback.Tick+=delegate { ResetCopy(); };
            Address.Click+=delegate { Copy(Address,"127.0.0.1"); };
            Port.Click+=delegate { Copy(Port,"17891"); };
            Prompt.Click+=delegate { Copy(Prompt,Instructions); };
            SetMode(0);
        }
        void ResetCopy()
        {
            feedback.Stop();
            Address.Text=Port.Text="复制";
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
            Mode.ForeColor=port==0?sea:Hex("92400E");
            Mode.Text=port==0?"直连模式  ·  备用已关":"备用已开  ·  "+port;
        }
        internal void ShowResult(bool ok)
        {
            Status.Text=ok?"能连上 UU 服务器":"暂时连不上 UU 服务器";
            Status.ForeColor=ok?sea:Hex("A33519");
            Hint.Text=ok?"接下来请到 UU 里完成设置。":"先确认校园网已认证，再重试或查看详情。";
            Test.Text=ok?"重新检测":"重试";
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.ScaleTransform(scale,scale);
            using(var edge=new Pen(line,1.3f))
            using(var dark=new Pen(ink,2.3f))
            using(var yellow=new Pen(sun,6))
            using(var foam=new SolidBrush(mint))
            using(var gold=new SolidBrush(sun))
            using(var text=new SolidBrush(ink))
            using(var font=new Font("Segoe UI",16,FontStyle.Bold,GraphicsUnit.Pixel))
            {
                dark.StartCap=dark.EndCap=LineCap.Round;
                g.DrawLine(yellow,74,47,164,45);
                g.FillEllipse(foam,23,22,23,23);
                g.FillEllipse(gold,36,22,23,23);
                g.DrawEllipse(dark,23,22,23,23);
                g.DrawEllipse(dark,36,22,23,23);
                g.DrawLine(dark,53,16,56,12);
                g.DrawLine(dark,59,20,64,18);
                g.DrawLine(edge,24,65,524,65);
                g.DrawLine(edge,24,402,524,402);
                g.DrawLine(edge,38,97,38,345);
                int i=0;
                foreach(int y in new[]{97,174,345})
                {
                    g.FillEllipse(i==0?gold:foam,24,y-14,28,28);
                    g.DrawEllipse(dark,24,y-14,28,28);
                    g.DrawString((++i).ToString(),font,text,31.3f,y-11f);
                }
                Box(g,Hex("F2F7F2"),line,70,223,454,68,11);
                foreach(int x in new[]{167,368}) g.DrawLine(edge,x,235,x,280);
            }
            g.ResetTransform();
        }
    }
}
