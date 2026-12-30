using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace CodexUsageBar {
static class Program {
    internal const string Version="1.0.0";
    internal static readonly string Root=AppDomain.CurrentDomain.BaseDirectory;
    internal static readonly string Home=Environment.GetEnvironmentVariable("CODEX_HOME")??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    internal static void Init() {
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch(EntryPointNotFoundException) { Native.SetProcessDPIAware(); }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
    }
    [STAThread] static int Main() {
        bool created;
        using (var single=new Mutex(true,@"Local\CodexPlainQuota.HP.v1",out created)) {
            if (!created) return 0;
            Init();
            IntPtr client=Native.FindApp(Native.GetForegroundWindow(),true);
            if (client==IntPtr.Zero) {
                MessageBox.Show("请先打开 Codex，再启动额度简版。","Codex 额度简版",MessageBoxButtons.OK,MessageBoxIcon.Information);
                return 1;
            }
            using(var window=new PlainWindow(client)) {
                window.FormClosed+=delegate { Application.ExitThread(); };
                window.Start();
                Application.Run();
            }
            return 0;
        }
    }
}

static class Placement {
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h,out Native.Rect rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h,ref Point point);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string cls,string title);
    internal static Rectangle Client(IntPtr owner) {
        Native.Rect r; Point origin=Point.Empty;
        if (!GetClientRect(owner,out r) || !ClientToScreen(owner,ref origin)) return Rectangle.Empty;
        return new Rectangle(origin.X,origin.Y,r.Right-r.Left,r.Bottom-r.Top);
    }
    internal static Rectangle Original(IntPtr owner) {
        IntPtr h=FindWindow(null,"Codex HUD Live");
        Native.Rect rect;
        if (h==IntPtr.Zero || !Native.IsWindowVisible(h) || Native.GetWindow(h,4)!=owner ||
            !Native.GetWindowRect(h,out rect)) return Rectangle.Empty;
        return Rectangle.FromLTRB(rect.Left,rect.Top,rect.Right,rect.Bottom);
    }
    internal static Rectangle[] Obstacles(Rectangle client,float scale,HudLiveGeometrySnapshot snapshot,Rectangle old) {
        Rectangle view; Rectangle[] obstacles; string reason;
        if (!HudLiveGeometry.TryMap(snapshot,client,scale,out view,out obstacles,out reason)) {
            // Without the bridge leave room for title bar, controls and composer.
            int bottom=PanelLayout.Round(154*scale);
            obstacles=new[] { new Rectangle(client.X,client.Y,client.Width,PanelLayout.Round(88*scale)),
                new Rectangle(client.X,client.Bottom-bottom,client.Width,bottom) };
        }
        var list=new List<Rectangle>(obstacles);
        if (!old.IsEmpty) {
            int gap=PanelLayout.Round(8*scale);
            list.Add(Rectangle.Inflate(old,gap,gap));
        }
        return list.ToArray();
    }
    internal static Rectangle Find(Rectangle host,Size size,Rectangle[] protect,int margin,HudPosition saved) {
        if (saved!=null) {
            var chosen=saved.Map(host,size,margin);
            if (HudPosition.Safe(host,chosen,protect,margin)) return chosen;
        }
        var ys=new List<int>{host.Bottom-margin-size.Height, host.Top+margin};
        var xs=new List<int>{host.Right-margin-size.Width, host.Left+margin};
        foreach (var b in protect) {
            ys.Add(b.Top-size.Height); ys.Add(b.Bottom);
            xs.Add(b.Left-size.Width); xs.Add(b.Right);
        }
        xs.Sort((a,b)=>b.CompareTo(a)); ys.Sort((a,b)=>b.CompareTo(a));
        foreach (int x in xs) foreach (int y in ys) {
            var rect=new Rectangle(x,y,size.Width,size.Height);
            if (HudPosition.Safe(host,rect,protect,margin)) return rect;
        }
        return Rectangle.Empty;
    }
}

sealed class PlainWindow: Form {
    readonly IntPtr owner;
    readonly uint pid;
    readonly Feed feed=new Feed();
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer { Interval=250 };
    readonly ContextMenuStrip menu=new ContextMenuStrip();
    readonly ToolTip help=new ToolTip { InitialDelay=650,ReshowDelay=150,AutoPopDelay=10000,ShowAlways=true,UseAnimation=false,UseFading=false };
    readonly string options=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexPlainQuota","layout.json");
    OutsideMenuClick outside;
    HudPosition manual;
    PanelLayout layout;
    bool one,details,down,drag;
    Point mouse,origin;
    Rectangle host,slop;
    Rectangle[] protect=new Rectangle[0];
    int margin;
    internal PlainWindow(IntPtr ownerHandle) {
        owner=ownerHandle;
        Native.GetWindowThreadProcessId(owner,out pid);
        Text="Codex 额度简版";
        FormBorderStyle=FormBorderStyle.None; ShowInTaskbar=false; AutoScaleMode=AutoScaleMode.None;
        StartPosition=FormStartPosition.Manual; MinimizeBox=false; MaximizeBox=false; ControlBox=false;
        DoubleBuffered=true; BackColor=PanelLayout.Paper; Cursor=Cursors.Hand;
        AccessibleName=Text; AccessibleRole=AccessibleRole.PushButton;
        try {
            if (File.Exists(options)) {
                manual=HudPosition.Load(options);
                one=true.Equals(Json.Get(Json.Parse(File.ReadAllText(options)),"oneLine"));
            }
        } catch (Exception) { manual=null; }
        menu.ShowImageMargin=false;
        var toggle=menu.Items.Add("展开明细",null,delegate{ Toggle(); });
        var compact=menu.Items.Add("仅显示额度",null,delegate{one=!one;details=false;Save();UpdateWindow();});
        menu.Items.Add("恢复默认位置",null,delegate{manual=null;Save();UpdateWindow();});
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出简版",null,delegate{ BeginInvoke((Action)Close); });
        menu.Opening+=delegate {
            toggle.Text=details?"收起明细":"展开明细";
            compact.Text=one?(feed.Current.FromHud?"显示今日用量":"恢复标准尺寸"):"仅显示额度";
            help.Hide(this);
        };
        menu.Opened+=delegate {
            try { outside=new OutsideMenuClick(menu); } catch(System.ComponentModel.Win32Exception) { }
        };
        menu.Closed+=delegate { StopMenuWatch(); };
        timer.Tick+=delegate { UpdateWindow(); };
    }
    internal void Start() {
        Native.SetWindowLongPtr(Handle,-8,owner);
        timer.Start();
    }
    void StopMenuWatch() { if (outside!=null) { outside.Dispose(); outside=null; } }
    void Save() {
        try { StatusFile.Write(options,new {schemaVersion=1,manual=manual!=null,
            x=manual==null?0:manual.X,y=manual==null?0:manual.Y,oneLine=one}); }
        catch (IOException) {} catch(UnauthorizedAccessException) {}
    }
    protected override bool ShowWithoutActivation {get{return true;}}
    protected override CreateParams CreateParams {
        get {
            var cp=base.CreateParams;
            cp.ExStyle|=0x08000000|0x80; // NOACTIVATE | TOOLWINDOW
            cp.ExStyle&=~(0x8|0x40000);
            return cp;
        }
    }
    protected override void WndProc(ref Message m) {
        if (m.Msg==0x21) { m.Result=new IntPtr(3); return; } // MA_NOACTIVATE
        base.WndProc(ref m);
    }
    void HidePanel() {
        if (menu.Visible) menu.Close();
        if (Visible) {help.Hide(this); Hide();}
    }
    void UpdateWindow() {
        if (IsDisposed || Disposing) return;
        uint actual;
        Native.GetWindowThreadProcessId(owner,out actual);
        if (actual!=pid || pid==0) {Close();return;}
        IntPtr fg=Native.GetAncestor(Native.GetForegroundWindow(),2);
        if (!Native.IsWindowVisible(owner) || Native.IsIconic(owner) ||
            (fg!=owner && fg!=Handle && !(menu.Visible && fg==menu.Handle))) { HidePanel(); return; }
        if (down || menu.Visible) return;
        Rectangle client=Placement.Client(owner);
        host=Rectangle.Intersect(client,Screen.FromHandle(owner).WorkingArea);
        if (host.IsEmpty) {HidePanel();return;}
        float s=Native.Scale(owner); if (s<0.5f || s>8) s=1;
        margin=PanelLayout.Round(14*s);
        var now=DateTimeOffset.UtcNow;
        feed.Poll(pid,owner,now);
        var dir=feed.Hud.Session;
        var geometry=dir==null?null:HudLiveGeometry.Read(dir,(int)pid,now);
        protect=Placement.Obstacles(client,s,geometry,Placement.Original(owner));
        Mode desired=details?Mode.Details:one?Mode.Line:Mode.Summary;
        var page=new PanelLayout(feed.Current,desired,s);
        Rectangle rect=Placement.Find(host,page.Size,protect,margin,manual);
        if (rect.IsEmpty && desired!=Mode.Line) {
            page=new PanelLayout(feed.Current,Mode.Line,s);
            rect=Placement.Find(host,page.Size,protect,margin,manual);
        }
        if (rect.IsEmpty) {HidePanel();return;}
        bool redraw=layout==null || layout.Key!=page.Key;
        layout=page;
        if (rect!=Bounds) Bounds=rect;
        if (redraw) {
            AccessibleDescription=page.Help;
            if (help.GetToolTip(this)!=page.Help) help.SetToolTip(this,page.Help);
            Invalidate();
        }
        if (!Visible) Show();
        Native.EnsureAboveOwner(Handle,owner);
    }
    void Toggle() {details=!details; help.Hide(this);UpdateWindow();}
    protected override void OnMouseDown(MouseEventArgs e) {
        base.OnMouseDown(e);
        if (e.Button!=MouseButtons.Left) return;
        mouse=Cursor.Position; origin=Location;
        Size size=SystemInformation.DragSize;
        slop=new Rectangle(mouse.X-size.Width/2,mouse.Y-size.Height/2,size.Width,size.Height);
        down=true; Capture=true; help.Hide(this);
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        if (!down) return;
        Point p=Cursor.Position;
        if (!drag && slop.Contains(p)) return;
        drag=true; Cursor=Cursors.SizeAll;
        var rect=HudPosition.Clamp(host,Size,new Point(origin.X+p.X-mouse.X,origin.Y+p.Y-mouse.Y),margin);
        if (HudPosition.Safe(host,rect,protect,margin)) Location=rect.Location;
    }
    protected override void OnMouseCaptureChanged(EventArgs e) {
        base.OnMouseCaptureChanged(e);
        if (down && !Capture) { down=drag=false; Cursor=Cursors.Hand; }
    }
    protected override void OnMouseUp(MouseEventArgs e) {
        base.OnMouseUp(e);
        if (e.Button==MouseButtons.Right) {
            int above=Top-host.Top, below=host.Bottom-Bottom;
            var direction=above>=menu.GetPreferredSize(Size.Empty).Height || above>=below
                ? ToolStripDropDownDirection.AboveLeft : ToolStripDropDownDirection.BelowLeft;
            menu.Show(this,e.Location,direction);
            return;
        }
        if (!down || e.Button!=MouseButtons.Left) return;
        bool move=drag;
        down=drag=false; Capture=false; Cursor=Cursors.Hand;
        if (move) {
            if (Location!=origin && HudPosition.Safe(host,Bounds,protect,margin)) {
                manual=HudPosition.From(host,Bounds,margin); Save();
            }
        } else Toggle();
    }
    protected override void OnPaint(PaintEventArgs e) { if (layout!=null) layout.Paint(e.Graphics); }
    protected override void Dispose(bool disposing) {
        if (disposing) {
            timer.Dispose(); StopMenuWatch(); menu.Dispose(); help.Dispose(); feed.Dispose();
        }
        base.Dispose(disposing);
    }
}
}
