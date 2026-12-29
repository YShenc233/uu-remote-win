using System;
using System.Drawing;
using System.Windows.Forms;

namespace UULink
{
    internal static class Ui
    {
        static void Require(bool result,string reason)
        {
            if(!result) throw new Exception(reason);
        }

        static void Layout(Sheet sheet)
        {
            foreach(Control c in sheet.Controls)
            {
                Require(sheet.ClientRectangle.Contains(c.Bounds),"Bounds: "+c.Text);
                if(!(c is Label || c is Button || c is CheckBox)) continue;
                int width=TextRenderer.MeasureText(c.Text,c.Font,Size.Empty,TextFormatFlags.SingleLine).Width;
                if(c is CheckBox) width+=sheet.Px(20);
                Require(width<=c.Width && c.Font.Height<=c.Height,"Text: "+c.Text+" "+width+" / "+c.Width);
            }
        }

        [STAThread]
        static int Main()
        {
            try { Run(); return 0; }
            catch(Exception e) { Console.WriteLine(e.GetType().Name+" "+e.Message); return 1; }
        }
        static void Reject(Action action)
        {
            try { action(); }
            catch(System.IO.InvalidDataException) { return; }
            throw new Exception("Unexpected release accepted");
        }
        static Version FromJson(string json)
        {
            using(var stream=new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)))
                return Updates.ReadRelease(stream);
        }
        static void Run()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Require(App.SameStartup(@"C:\Tools\UULink.exe --tray",@"c:\tools\uulink.exe --tray"),"Windows path case");
            Require(!App.SameStartup(@"C:\A\UULink.exe --tray",@"C:\B\UULink.exe --tray"),"Other startup path");
            string json=@"{""tag_name"":""v0.10.0"",""draft"":false,""prerelease"":false}";
            Require(FromJson(json)>Updates.Parse("v0.9.9"),"Numeric version ordering");
            Require(Updates.ReadLocation("https://github.com/YShenc233/uu-remote-win/releases/tag/v0.3.0")
                ==new Version(0,3,0),"Release redirect");
            Reject(()=>Updates.Parse("v1.0.0-beta"));
            Reject(()=>Updates.ReadLocation("https://example.org/releases/tag/v9.9.9"));
            Reject(()=>FromJson(json.Replace("false","true")));
            Console.WriteLine("PASS: stable version, ordering, preview and origin");
            foreach(int dpi in new[]{96,120,144,192})
            {
                string copied=null;
                using(var page=new Guide(dpi,s=>copied=s))
                using(var settings=new Details(dpi))
                {
                    page.CreateControl();
                    settings.CreateControl();
                    Layout(page);
                    page.ShowResult(false);
                    Layout(page);
                    Require(page.Test.Text=="重试","Failure recovery");
                    page.ShowResult(true);
                    Require(page.Test.Text=="重新检测","Retry recovery");
                    page.SetMode(65535);
                    Require(page.Mode.Text.Contains("65535"),"Saved mode visible");
                    page.Address.PerformClick();
                    Require(copied=="127.0.0.1","Copy host");
                    page.Port.PerformClick();
                    Require(copied==Bridge.Port.ToString(),"Copy port");
                    Layout(page);
                    page.Prompt.PerformClick();
                    Require(copied.Contains("SOCKS5") && copied.Contains("SHA256SUMS.txt")
                        && copied.Contains("127.0.0.1") && copied.Contains("17891"),"Embedded instructions");
                    Layout(page);
                    Control first=page.GetNextControl(null,true);
                    while(first!=null && !first.TabStop) first=page.GetNextControl(first,true);
                    Require(first==page.Test,"First tab stop");
                    int p;
                    settings.LoadPort(0);
                    Require(!settings.Port.Enabled && settings.ReadPort(out p) && p==0,"Default direct");
                    settings.Backup.Checked=true;
                    settings.Port.Value=Bridge.Port;
                    Require(!settings.ReadPort(out p),"Self loop");
                    Layout(settings);
                    settings.LoadPort(7897);
                    Require(settings.Port.Enabled && settings.ReadPort(out p) && p==7897,"Restore");
                    settings.Backup.Checked=false;
                    Require(settings.ReadPort(out p) && p==0,"Return to direct");
                    Console.WriteLine("UI PASS at "+dpi+" DPI");
                }
            }
        }
    }
}
