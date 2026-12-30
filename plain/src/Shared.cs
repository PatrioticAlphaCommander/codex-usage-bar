using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace CodexUsageBar {
static class Json {
    public static Dictionary<string,object> Obj(object v) { return v as Dictionary<string,object> ?? new Dictionary<string,object>(); }
    public static object Get(object v,string k) { object r; return Obj(v).TryGetValue(k,out r)?r:null; }
    public static long Num(object v) { return v==null?0:Convert.ToInt64(v,CultureInfo.InvariantCulture); }
    public static string Str(object v) { return v==null?"":Convert.ToString(v,CultureInfo.InvariantCulture); }
    public static object Parse(string s) { return new JavaScriptSerializer{MaxJsonLength=16*1024*1024}.DeserializeObject(s); }
    public static string Encode(object v) { return new JavaScriptSerializer{MaxJsonLength=16*1024*1024}.Serialize(v); }
}
// 快照写入：同目录临时文件 + 原子替换，避免读到半份 JSON；写入失败不破坏上次完整文件。
static class StatusFile {
    public static void Write(string path,object value) {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            File.WriteAllText(temp,Json.Encode(value),new UTF8Encoding(false));
            if(File.Exists(path)) File.Replace(temp,path,null);
            else File.Move(temp,path);
        } finally {
            if(File.Exists(temp)) { try { File.Delete(temp); } catch {} }
        }
    }
}

sealed class Quota {
    public double? Five,Week;
    public long FiveReset,WeekReset;
    public DateTimeOffset Updated;
    public string Error="";
    public DateTimeOffset? FiveUpdated,WeekUpdated;
    public string FiveStatus="unknown",WeekStatus="unknown";
    public static Quota From(object result) { return From(result,null); }
    public static Quota From(object result,Quota previous) {
        object buckets=Json.Get(result,"rateLimitsByLimitId");
        object bucket=Json.Get(buckets,"codex")??Json.Get(result,"rateLimits");
        // 旧字段 Updated 仍表示“RPC 返回过”，不证明任一窗口有效；窗口有效性由下面的独立字段表达。
        Quota q=new Quota{Updated=DateTimeOffset.UtcNow};
        bool five=false,week=false;
        foreach(string key in new[]{"primary","secondary"}) {
            object window=Json.Get(bucket,key); if(window==null) continue;
            double? remaining=null; long reset=0,mins; double usedPercent;
            // 单个窗口畸形不能抛出并丢弃另一个已取得的有效窗口。
            if(!Int64.TryParse(Json.Str(Json.Get(window,"windowDurationMins")),NumberStyles.Integer,CultureInfo.InvariantCulture,out mins)) continue;
            object used=Json.Get(window,"usedPercent");
            if(used!=null&&Double.TryParse(Json.Str(used),NumberStyles.Float,CultureInfo.InvariantCulture,out usedPercent)&&usedPercent>=0&&usedPercent<=100&&
                Int64.TryParse(Json.Str(Json.Get(window,"resetsAt")),NumberStyles.Integer,CultureInfo.InvariantCulture,out reset)&&reset>0&&reset<=253402300799L) {
                remaining=Math.Max(0,Math.Min(100,100-usedPercent));
            }
            if(mins==300) { five=true; if(remaining.HasValue) { q.Five=remaining; q.FiveReset=reset; q.FiveUpdated=q.Updated; q.FiveStatus="ok"; } }
            if(mins==10080) { week=true; if(remaining.HasValue) { q.Week=remaining; q.WeekReset=reset; q.WeekUpdated=q.Updated; q.WeekStatus="ok"; } }
        }
        // 缺失窗口、空窗口或非法数值不推进该窗口的成功时间，也不失效另一个窗口。
        if(!five||q.FiveStatus!="ok") { q.Five=previous==null?null:previous.Five; q.FiveReset=previous==null?0:previous.FiveReset; q.FiveUpdated=previous==null?null:previous.FiveUpdated; q.FiveStatus="failed"; }
        if(!week||q.WeekStatus!="ok") { q.Week=previous==null?null:previous.Week; q.WeekReset=previous==null?0:previous.WeekReset; q.WeekUpdated=previous==null?null:previous.WeekUpdated; q.WeekStatus="failed"; }
        if(q.Five==null&&q.Week==null) q.Error="账号未返回这两个额度窗口";
        return q;
    }
    public void MarkFetchFailed() {
        // RPC 异常：保留旧数值与旧成功时间，状态降级为失败／上次结果。
        FiveStatus=Five.HasValue?"failed":"unknown";
        WeekStatus=Week.HasValue?"failed":"unknown";
    }
}
sealed class QuotaNetwork {
    public string Source="inherited_environment_or_direct",Proxy="",Bypass="localhost,127.0.0.1,::1";
    public bool Direct;
    public string Endpoint { get { Uri u; return Uri.TryCreate(Proxy,UriKind.Absolute,out u)?u.Scheme+"://"+u.Host+":"+u.Port:""; } }
    public static QuotaNetwork FromCommandLine(string command) {
        if(Regex.IsMatch(command??"",@"(?:^|\s)--no-proxy-server(?:\s|$)",RegexOptions.IgnoreCase))
            return new QuotaNetwork{Source="codex_direct_argument",Direct=true};
        Match match=Regex.Match(command??"",@"(?:^|\s)--proxy-server(?:=|\s+)(?:""([^""]+)""|([^\s""]+))",RegexOptions.IgnoreCase);
        if(!match.Success) return null;
        string value=match.Groups[1].Success?match.Groups[1].Value:match.Groups[2].Value;
        string proxy=Normalize(value);
        if(proxy.Length==0) throw new InvalidOperationException("无法识别 Codex 的代理启动参数");
        QuotaNetwork plan=new QuotaNetwork{Source="codex_launch_argument",Proxy=proxy};
        Match bypass=Regex.Match(command??"",@"(?:^|\s)--proxy-bypass-list(?:=|\s+)(?:""([^""]+)""|([^\s""]+))",RegexOptions.IgnoreCase);
        if(bypass.Success) {
            string list=bypass.Groups[1].Success?bypass.Groups[1].Value:bypass.Groups[2].Value;
            plan.Bypass=String.Join(",",list.Split(';').Where(s=>s.Length>0&&!s.StartsWith("<",StringComparison.Ordinal)).Select(s=>s=="[::1]"?"::1":s));
        }
        return plan;
    }
    internal static string Normalize(string value) {
        if(String.IsNullOrWhiteSpace(value)) return "";
        value=value.Trim();
        if(Regex.IsMatch(value,@"^(?:https?|socks)=",RegexOptions.IgnoreCase)) {
            string[] parts=value.Split(';');
            string entry=parts.FirstOrDefault(s=>s.StartsWith("https=",StringComparison.OrdinalIgnoreCase))??parts.FirstOrDefault(s=>s.StartsWith("http=",StringComparison.OrdinalIgnoreCase));
            if(entry==null) return ""; value=entry.Substring(entry.IndexOf('=')+1);
        }
        if(value.IndexOf("://",StringComparison.Ordinal)<0) value="http://"+value;
        Uri uri;
        if(!Uri.TryCreate(value,UriKind.Absolute,out uri)||String.IsNullOrEmpty(uri.Host)||uri.Port<=0) return "";
        if(!new[]{"http","https","socks5","socks5h"}.Contains(uri.Scheme)) return "";
        return value;
    }
    public static QuotaNetwork Discover() {
        IntPtr app=Native.FindApp(Native.GetForegroundWindow(),true);
        if(app!=IntPtr.Zero) {
            uint pid; Native.GetWindowThreadProcessId(app,out pid);
            string command="";
            // Read only the already-running Codex process's proxy launch switches.
            // Command lines and other process data are never stored in diagnostics.
            using(ManagementObjectSearcher search=new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE ProcessId="+pid))
            using(ManagementObjectCollection results=search.Get()) {
                foreach(ManagementObject entry in results) using(entry) { command=Json.Str(entry["CommandLine"]); }
            }
            QuotaNetwork explicitPlan=FromCommandLine(command);
            if(explicitPlan!=null) return explicitPlan;
        }
        foreach(string key in new[]{"HTTPS_PROXY","ALL_PROXY","HTTP_PROXY"}) {
            string value=Environment.GetEnvironmentVariable(key);
            if(!String.IsNullOrWhiteSpace(value)) return new QuotaNetwork{Source="inherited_environment",Proxy=""};
        }
        using(var settings=Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Internet Settings")) {
            if(settings!=null&&Json.Num(settings.GetValue("ProxyEnable"))==1) {
                string proxy=Normalize(Json.Str(settings.GetValue("ProxyServer")));
                if(proxy.Length>0) return new QuotaNetwork{Source="windows_system_proxy",Proxy=proxy};
            }
        }
        return new QuotaNetwork{Source="direct_or_tun"};
    }
    public void Apply(ProcessStartInfo info) {
        if(!Direct&&Proxy.Length==0) return;
        foreach(string key in new[]{"HTTP_PROXY","HTTPS_PROXY","ALL_PROXY","http_proxy","https_proxy","all_proxy"}) info.EnvironmentVariables.Remove(key);
        if(Direct) { info.EnvironmentVariables.Remove("NO_PROXY"); info.EnvironmentVariables.Remove("no_proxy"); return; }
        foreach(string key in new[]{"HTTP_PROXY","HTTPS_PROXY","ALL_PROXY"}) info.EnvironmentVariables[key]=Proxy;
        info.EnvironmentVariables["NO_PROXY"]=Bypass;
    }
    public static int RetrySeconds(int failures) { return failures<=1?5:failures==2?10:failures==3?20:30; }
}
sealed partial class Rpc:IDisposable {
    Process process;
    readonly bool experimental;
    public Rpc():this(false) {}
    public Rpc(bool useExperimental) { experimental=useExperimental; }
    int counter;
    readonly Dictionary<int,TaskCompletionSource<object>> pending=new Dictionary<int,TaskCompletionSource<object>>();
    readonly object gate=new object();
    public string NetworkSource="尚未查询",ProxyEndpoint="",Phase="";
    static string ResolveExe() {
        string env=Environment.GetEnvironmentVariable("CODEX_CLI_PATH");
        if(!String.IsNullOrEmpty(env)&&File.Exists(env)) return env;
        string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OpenAI","Codex","bin");
        if(Directory.Exists(root)) {
            string exe=Directory.GetDirectories(root).Select(d=>Path.Combine(d,"codex.exe"))
                .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if(exe!=null) return exe;
        }
        string fallback=Path.Combine(Program.Home,".sandbox-bin","codex.exe");
        if(File.Exists(fallback)) return fallback;
        throw new Exception("找不到 Codex 程序");
    }
    public Task<Quota> ReadQuota() { return ReadQuota(null); }
    public async Task<Quota> ReadQuota(Quota previous) {
        await EnsureStarted();
        return Quota.From(await Request("account/rateLimits/read",new{excludeResetCreditDetails=true}),previous);
    }
    async Task EnsureStarted() {
        if(process==null||process.HasExited) {
            Dispose();
            Phase="检测 Codex 网络设置";
            QuotaNetwork network=await Task.Run(()=>QuotaNetwork.Discover());
            NetworkSource=network.Source; ProxyEndpoint=network.Endpoint;
            ProcessStartInfo startInfo=new ProcessStartInfo {
                FileName=ResolveExe(),Arguments="app-server --stdio",WorkingDirectory=Program.Root,
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
            };
            network.Apply(startInfo);
            process=new Process{StartInfo=startInfo,EnableRaisingEvents=true};
            process.OutputDataReceived+=OnLine;
            process.Exited+=OnExit;
            // Do not retain server logs: they may contain private paths or authentication errors.
            process.ErrorDataReceived+=delegate {};
            process.Start(); process.BeginOutputReadLine(); process.BeginErrorReadLine();
            await Request("initialize",new {clientInfo=new{name="codex_usage_bar",title="Codex 额度条",version=Program.Version},capabilities=new{experimentalApi=experimental}});
            Send(new{method="initialized"});
        }
    }
    void Send(object message) {
        // Framework Process.StandardInput can inherit a legacy Windows code page.
        // JSON unicode escapes keep the transport ASCII and therefore valid UTF-8.
        StringBuilder ascii=new StringBuilder();
        foreach(char c in Json.Encode(message)) { if(c>127) ascii.Append("\\u"+((int)c).ToString("x4")); else ascii.Append(c); }
        process.StandardInput.WriteLine(ascii.ToString()); process.StandardInput.Flush();
    }
    async Task<object> Request(string method,object args,int timeoutMs=15000) {
        Phase=method=="initialize"?"初始化查询后台":"读取额度";
        int id=Interlocked.Increment(ref counter);
        TaskCompletionSource<object> tcs=new TaskCompletionSource<object>();
        lock(gate) pending[id]=tcs;
        try {
            Send(new{id=id,method=method,@params=args});
            if(await Task.WhenAny(tcs.Task,Task.Delay(timeoutMs))!=tcs.Task) throw new TimeoutException("额度接口超时");
            return await tcs.Task;
        } finally { lock(gate) pending.Remove(id); }
    }
    void OnLine(object sender,DataReceivedEventArgs args) {
        if(!Object.ReferenceEquals(sender,process)) return;
        if(args.Data==null) return;
        try {
            object message=Json.Parse(args.Data),id=Json.Get(message,"id"); if(id==null) return;
            if(experimental&&Json.Get(message,"method")!=null) {
                // A background read must never accept a login or permission prompt automatically.
                Send(new{id=id,error=new{code=-32601,message="The read-only HUD does not handle interactive requests"}});
                return;
            }
            TaskCompletionSource<object> tcs;
            lock(gate) pending.TryGetValue((int)Json.Num(id),out tcs);
            if(tcs==null) return;
            object error=Json.Get(message,"error");
            if(error!=null) tcs.TrySetException(new Exception("额度查询失败，请检查 Codex 登录或网络"));
            else tcs.TrySetResult(Json.Get(message,"result"));
        } catch {}
    }
    void OnExit(object sender,EventArgs args) {
        if(!Object.ReferenceEquals(sender,process)) return;
        lock(gate) foreach(TaskCompletionSource<object> tcs in pending.Values.ToArray()) tcs.TrySetException(new IOException("额度查询后台已退出"));
    }
    public void Dispose() {
        Process p=process; process=null;
        if(p==null) return;
        try { p.StandardInput.Close(); if(!p.WaitForExit(1500)) p.Kill(); } catch {}
        p.Dispose();
    }
}
static class Native {
    public const int SW_HIDE=0,SW_SHOWNOACTIVATE=4;
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h,out Rect r);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h,int cmd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr h,int index,IntPtr value);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h,int index);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h,uint command);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h,uint command);
    public delegate IntPtr MouseProc(int code,IntPtr message,IntPtr data);
    [DllImport("user32.dll",SetLastError=true)] public static extern IntPtr SetWindowsHookEx(int type,MouseProc proc,IntPtr module,uint thread);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr message,IntPtr data);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string module);
    [StructLayout(LayoutKind.Sequential)] public struct MouseData { public Point Point; public uint Data,Flags,Time; public IntPtr Extra; }
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags,uint dx,uint dy,uint data,UIntPtr extra);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPhysicalPoint(Point point);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc proc,IntPtr data);
    public delegate bool EnumProc(IntPtr h,IntPtr data);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    public static float Scale(IntPtr h) { try { return GetDpiForWindow(h)/96f; } catch { return 1f; } }
    public static bool IsAboveWindow(IntPtr window,IntPtr other) {
        if(window==IntPtr.Zero||other==IntPtr.Zero||window==other) return false;
        IntPtr previous=GetWindow(other,3); // GW_HWNDPREV, toward the front of the Z order.
        for(int i=0;previous!=IntPtr.Zero&&i<2048;i++,previous=GetWindow(previous,3))
            if(previous==window) return true;
        return false;
    }
    public static bool EnsureAboveOwner(IntPtr window,IntPtr owner) {
        if(window==IntPtr.Zero||owner==IntPtr.Zero||!IsWindowVisible(window)||!IsWindowVisible(owner)||IsAboveWindow(window,owner)) return false;
        // Cross-process ownership alone does not prevent Electron from moving
        // its main window above the overlay. Insert directly before the owner,
        // retaining any menus/candidates already ahead of it. Never adopt the
        // topmost group by inserting after a topmost window.
        IntPtr after=GetWindow(owner,3);
        if(after==IntPtr.Zero||(GetWindowLongPtr(after,-20).ToInt64()&8)!=0) after=IntPtr.Zero; // HWND_TOP, ordinary group.
        return SetWindowPos(window,after,0,0,0,0,0x10|0x1|0x2|0x200);
    }
    public static bool IsAppWindow(IntPtr h,bool includeMinimized) {
        Rect r;
        return IsWindowVisible(h)&&(IsIconic(h)?includeMinimized:GetWindowRect(h,out r)&&r.Right-r.Left>420&&r.Bottom-r.Top>300);
    }
    public static IntPtr FindApp(IntPtr preferred) { return FindApp(preferred,false); }
    public static IntPtr FindApp(IntPtr preferred,bool includeMinimized) {
        Dictionary<int,bool> ids=new Dictionary<int,bool>();
        foreach(Process p in Process.GetProcessesByName("ChatGPT").Concat(Process.GetProcessesByName("Codex"))) {
            // Store apps can deny MainModule access even when their HWND is accessible.
            // Select by executable name, then require a visible top-level application-sized HWND.
            ids[p.Id]=true;
            p.Dispose();
        }
        IntPtr found=IntPtr.Zero;
        EnumWindows(delegate(IntPtr h,IntPtr d) {
            uint pid; GetWindowThreadProcessId(h,out pid);
            if(ids.ContainsKey((int)pid)&&IsAppWindow(h,includeMinimized)) {
                if(h==preferred) { found=h; return false; }
                if(found==IntPtr.Zero) found=h;
            }
            return true;
        },IntPtr.Zero);
        return found;
    }
}
// Installed only while a menu is open. No mouse history is stored, no keyboard
// input is observed, and every click is passed through unchanged to its target.
sealed class OutsideMenuClick:IDisposable {
    readonly ContextMenuStrip menu;
    readonly Native.MouseProc callback;
    IntPtr hook;
    bool queued;
    internal int Seen,Downs,Outside,Errors;
    public OutsideMenuClick(ContextMenuStrip m) {
        menu=m; callback=OnMouse;
        hook=Native.SetWindowsHookEx(14,callback,Native.GetModuleHandle(null),0);
        if(hook==IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }
    static bool InsideMenu(ToolStripDropDown current,Point point,IntPtr hitRoot) {
        // The low-level hook supplies physical coordinates. A system-DPI-aware
        // WinForms popup can report scaled Bounds on a different monitor.
        if(current.Visible&&((current.IsHandleCreated&&current.Handle==hitRoot)||current.Bounds.Contains(point))) return true;
        foreach(ToolStripItem item in current.Items) {
            ToolStripDropDownItem child=item as ToolStripDropDownItem;
            if(child!=null&&child.HasDropDownItems&&child.DropDown.Visible&&InsideMenu(child.DropDown,point,hitRoot)) return true;
        }
        return false;
    }
    IntPtr OnMouse(int code,IntPtr message,IntPtr data) {
        Seen++;
        int msg=message.ToInt32();
        if(code>=0&&!queued&&(msg==0x201||msg==0x204||msg==0x207||msg==0x20b)) {
            Downs++;
            try {
                Native.MouseData mouse=(Native.MouseData)Marshal.PtrToStructure(data,typeof(Native.MouseData));
                IntPtr hitRoot=Native.GetAncestor(Native.WindowFromPhysicalPoint(mouse.Point),2);
                if(menu.Visible&&!InsideMenu(menu,mouse.Point,hitRoot)) {
                    Outside++;
                    queued=true;
                    menu.BeginInvoke((Action)delegate { if(menu.Visible) menu.Close(); });
                }
            } catch { Errors++; }
        }
        return Native.CallNextHookEx(IntPtr.Zero,code,message,data);
    }
    public void Dispose() { if(hook!=IntPtr.Zero) { Native.UnhookWindowsHookEx(hook); hook=IntPtr.Zero; } }
}

sealed class HudLiveRectCss {
    public double X,Y,Width,Height;
    public HudLiveRectCss() { }
    public HudLiveRectCss(double x,double y,double width,double height) { X=x; Y=y; Width=width; Height=height; }
}

sealed class HudLiveGeometrySnapshot {
    public string ConversationKey="";
    public bool Valid;
    public string Reason="geometry_missing";
    public int TargetPid;
    public bool TargetMatches;
    public double ViewportWidth,ViewportHeight;
    public HudLiveRectCss[] ProtectedAreas=new HudLiveRectCss[0];
    public DateTimeOffset ObservedAtUtc;
    public double AgeSeconds;
    public bool ImeActive;
}

static class HudLiveGeometry {
    public const string FileName="geometry.json";
    const int MaxRects=64;
    const int MaxBytes=256*1024;
    const double MaxAgeSeconds=5d;
    const double MaxFutureSeconds=2d;
    const double ViewportTolerancePx=4d;

    public static HudLiveGeometrySnapshot Read(string sessionDir,int expectedPid,DateTimeOffset now) {
        HudLiveGeometrySnapshot snapshot=new HudLiveGeometrySnapshot();
        string path=Path.Combine(sessionDir,FileName);
        string text;
        try {
            FileInfo info=new FileInfo(path);
            if(!info.Exists) { snapshot.Reason="geometry_missing"; return snapshot; }
            if(info.Length>MaxBytes) { snapshot.Reason="geometry_too_large"; return snapshot; }
            using(FileStream stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(StreamReader reader=new StreamReader(stream,new UTF8Encoding(false),true)) text=reader.ReadToEnd();
        } catch(FileNotFoundException) { snapshot.Reason="geometry_missing"; return snapshot; }
        catch(DirectoryNotFoundException) { snapshot.Reason="geometry_missing"; return snapshot; }
        catch(IOException) { snapshot.Reason="geometry_unreadable"; return snapshot; }
        catch(UnauthorizedAccessException) { snapshot.Reason="geometry_unreadable"; return snapshot; }

        object parsed;
        try { parsed=Json.Parse(text); } catch { snapshot.Reason="geometry_malformed"; return snapshot; }
        Dictionary<string,object> root=parsed as Dictionary<string,object>;
        if(root==null) { snapshot.Reason="geometry_malformed"; return snapshot; }

        double schema;
        if(!TryNumber(Json.Get(root,"schemaVersion"),out schema)||schema!=1d) { snapshot.Reason="geometry_schema_mismatch"; return snapshot; }
        double pid;
        if(!TryNumber(Json.Get(root,"targetPid"),out pid)||pid!=expectedPid) { snapshot.Reason="geometry_pid_mismatch"; return snapshot; }
        snapshot.TargetPid=(int)pid;
        snapshot.TargetMatches=true;

        string observedText=Json.Get(root,"observedAtUtc") as string;
        if(String.IsNullOrEmpty(observedText)) { snapshot.Reason="geometry_time_missing"; return snapshot; }
        if(!Regex.IsMatch(observedText,"(Z|[+-]\\d{2}:\\d{2})$",RegexOptions.CultureInvariant)) { snapshot.Reason="geometry_time_invalid"; return snapshot; }
        DateTimeOffset observed;
        if(!DateTimeOffset.TryParse(observedText,CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out observed)) {
            snapshot.Reason="geometry_time_invalid";
            return snapshot;
        }
        snapshot.ObservedAtUtc=observed.ToUniversalTime();
        snapshot.AgeSeconds=(now.ToUniversalTime()-snapshot.ObservedAtUtc).TotalSeconds;
        if(snapshot.AgeSeconds>MaxAgeSeconds) { snapshot.Reason="geometry_stale"; return snapshot; }
        if(snapshot.AgeSeconds<-MaxFutureSeconds) { snapshot.Reason="geometry_future"; return snapshot; }

        object valid=Json.Get(root,"valid");
        if(!(valid is bool)||!(bool)valid) { snapshot.Reason="geometry_invalid_flag"; return snapshot; }

        // 输入状态只作诊断，不触发隐藏或恢复延迟。
        object ime=Json.Get(root,"imeActive");
        if(ime!=null&&!(ime is bool)) { snapshot.Reason="geometry_ime_invalid"; return snapshot; }
        snapshot.ImeActive=ime is bool&&(bool)ime;
        string chat=Json.Get(root,"conversationKey") as string;
        if(chat!=null&&chat.Length==64&&Regex.IsMatch(chat,"^[0-9a-f]{64}$",RegexOptions.CultureInvariant))snapshot.ConversationKey=chat;

        object viewport=Json.Get(root,"viewport");
        if(!(viewport is Dictionary<string,object>)) { snapshot.Reason="geometry_viewport_invalid"; return snapshot; }
        double width,height;
        if(!TryNumber(Json.Get(viewport,"width"),out width)||!TryNumber(Json.Get(viewport,"height"),out height)||
            width<=0d||height<=0d||width>100000d||height>100000d) {
            snapshot.Reason="geometry_viewport_invalid";
            return snapshot;
        }
        snapshot.ViewportWidth=width;
        snapshot.ViewportHeight=height;

        object areas=Json.Get(root,"protectedAreas");
        object[] array=areas as object[];
        if(array==null) { snapshot.Reason="geometry_rects_missing"; return snapshot; }
        if(array.Length>MaxRects) { snapshot.Reason="geometry_too_many_rects"; return snapshot; }
        List<HudLiveRectCss> rects=new List<HudLiveRectCss>();
        foreach(object item in array) {
            if(!(item is Dictionary<string,object>)) { snapshot.Reason="geometry_rect_invalid"; return snapshot; }
            double x,y,w,h;
            if(!TryNumber(Json.Get(item,"x"),out x)||!TryNumber(Json.Get(item,"y"),out y)||
                !TryNumber(Json.Get(item,"width"),out w)||!TryNumber(Json.Get(item,"height"),out h)||
                x<0d||y<0d||w<0d||h<0d||x+w>width+0.01d||y+h>height+0.01d) {
                snapshot.Reason="geometry_rect_invalid";
                return snapshot;
            }
            rects.Add(new HudLiveRectCss(x,y,w,h));
        }
        snapshot.ProtectedAreas=rects.ToArray();
        snapshot.Valid=true;
        snapshot.Reason="fresh";
        return snapshot;
    }

    public static bool TryMap(HudLiveGeometrySnapshot geometry,Rectangle clientScreen,double scale,
        out Rectangle viewportScreen,out Rectangle[] protectedScreen,out string reason) {
        viewportScreen=Rectangle.Empty; protectedScreen=new Rectangle[0]; reason="";
        if(geometry==null||!geometry.Valid) { reason="geometry_invalid"; return false; }
        if(scale<=0d||Double.IsNaN(scale)||Double.IsInfinity(scale)) { reason="dpi_invalid"; return false; }
        int viewportWidth=Round(geometry.ViewportWidth*scale);
        int viewportHeight=Round(geometry.ViewportHeight*scale);
        if(viewportWidth<=0||viewportHeight<=0) { reason="viewport_invalid"; return false; }
        if(Math.Abs(clientScreen.Width-viewportWidth)>ViewportTolerancePx) { reason="viewport_width_mismatch"; return false; }
        if(viewportHeight>clientScreen.Height+ViewportTolerancePx) { reason="viewport_exceeds_client"; return false; }
        // 右下对齐；顶部差额由原生 menu/title 造成，不在本函数补造内容。
        int originX=clientScreen.Right-viewportWidth;
        int originY=clientScreen.Bottom-viewportHeight;
        viewportScreen=new Rectangle(originX,originY,viewportWidth,viewportHeight);
        List<Rectangle> mapped=new List<Rectangle>();
        foreach(HudLiveRectCss rect in geometry.ProtectedAreas) {
            int left=originX+Round(rect.X*scale);
            int top=originY+Round(rect.Y*scale);
            int right=originX+Round((rect.X+rect.Width)*scale);
            int bottom=originY+Round((rect.Y+rect.Height)*scale);
            if(right<left) { int swap=left; left=right; right=swap; }
            if(bottom<top) { int swap=top; top=bottom; bottom=swap; }
            mapped.Add(new Rectangle(left,top,Math.Max(0,right-left),Math.Max(0,bottom-top)));
        }
        protectedScreen=mapped.ToArray();
        return true;
    }

    static int Round(double value) {
        return (int)Math.Round(value,MidpointRounding.AwayFromZero);
    }

    static bool TryNumber(object value,out double number) {
        number=0d;
        if(value==null) return false;
        try {
            if(value is double) number=(double)value;
            else if(value is float) number=(float)value;
            else if(value is decimal) number=(double)(decimal)value;
            else {
                IConvertible convertible=value as IConvertible;
                if(convertible==null) return false;
                number=convertible.ToDouble(CultureInfo.InvariantCulture);
            }
        } catch { return false; }
        return !Double.IsNaN(number)&&!Double.IsInfinity(number);
    }
}


}
