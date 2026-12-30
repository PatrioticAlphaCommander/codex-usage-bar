using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace CodexUsageBar {
enum Mode { Line, Summary, Details }

// All dimensions are logical pixels. Text is drawn at the output DPI.
sealed class PanelLayout {
    internal sealed class Cell {
        internal Rectangle Box;
        internal string Text;
        internal bool Right,Dim;
        internal int Pixels;
        internal bool Strong;
    }
    internal readonly List<Cell> Cells=new List<Cell>();
    internal readonly Size Size;
    internal readonly string Help,Key;
    internal readonly float Scale;
    internal readonly Mode Mode;
    internal int Clipped;
    static readonly Color Ink=Color.FromArgb(247,248,250), Muted=Color.FromArgb(190,194,201);
    internal static Color Paper { get { return SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(32,33,36); } }
    internal static int Round(double n) {return (int)Math.Round(n,MidpointRounding.AwayFromZero);}
    internal int P(int logical) {return Round(logical*Scale);}
    void Add(int x,int y,int w,int h,string text,int pixels,bool right,bool dim,bool strong) {
        Cells.Add(new Cell {Box=Rectangle.FromLTRB(P(x),P(y),P(x+w),P(y+h)),Text=text,
            Pixels=pixels,Right=right,Dim=dim,Strong=strong});
    }
    static string ShortTime(string s) {
        return Regex.Replace(s,@"^(\d+)月(\d+)日 ","$1/$2 ");
    }
    static string Reset(Metric m,Reading r) {
        if (!m.Has) return r.Pending?"查询中":r.Failed?"查询失败":"暂无数据";
        if (m.Status=="waiting") return "待刷新";
        if (m.Old || m.Status!="live") return "上次结果";
        return m.Meta=="未知"?"重置时间未知":ShortTime(m.Meta)+" 重置";
    }
    void Limit(string label,Metric m,Reading r,int y) {
        bool small=Mode==Mode.Line;
        int x=small?8:11;
        int gap=small?29:46;
        int number=small?43:51;
        Add(x,y,gap,24,label,small?12:13,false,true,false);
        Add(x+gap,y,number,24,m.Has?m.Value+"%":"—",small?16:18,false,false,true);
        int left=x+gap+number;
        Add(left,y,(small?184:224)-x-left,24,Reset(m,r),small?12:13,true,true,false);
    }
    static string Detail(Metric m,string start) {
        if (!m.Meta.StartsWith(start)) return "—";
        return m.Meta.Substring(start.Length).Trim();
    }
    static string Rate(Metric m) {return m.Has && !m.Old?m.Value+"/s":"—";}
    void Pair(int y,string a,string b,string c,string d) {
        Add(11,y,29,20,a,12,false,true,false);
        Add(40,y,65,20,b,13,true,false,false);
        Add(119,y,29,20,c,12,false,true,false);
        Add(148,y,65,20,d,13,true,false,false);
    }
    internal PanelLayout(Reading data,Mode selected,float scale) {
        Mode=selected; Scale=scale;
        bool one=selected==Mode.Line;
        bool details=selected==Mode.Details;
        int offset=data.Five.Has?22:0;
        bool note=data.LocalNote.Length>0;
        int height=one?28:(details?178:74)+offset+(note?19:0);
        Size=new Size(P(one?184:224),P(height));
        Limit(one?"周余":"周剩余",data.Week,data,one?2:4);
        if(!one) {
            if(data.Five.Has)Limit("5 小时",data.Five,data,26);
            int y=28+offset;
            Add(11,y,31,20,"今日",13,false,true,false);
            Add(43,y,64,20,data.Today.Value,14,true,false,true);
            Add(119,y,25,20,"API",12,false,true,false);
            Add(144,y,69,20,data.Price.Value,14,true,false,true);
            int row=y+21;
            if(data.SpeedNote.Length>0) {
                Add(11,row,99,20,"输入 / 输出均速",12,false,true,false);
                Add(112,row,101,20,data.SpeedNote,12,true,true,false);
            } else {
                Add(11,row,41,20,data.Previous?"上轮入":"入速",12,false,true,false);
                Add(52,row,55,20,Rate(data.InRate),13,true,false,false);
                Add(119,row,41,20,data.Previous?"上轮出":"出速",12,false,true,false);
                Add(160,row,53,20,Rate(data.OutRate),13,true,false,false);
            }
            if(details) {
                Pair(73+offset,"输入",data.Input.Value,"输出",data.Output.Value);
                Pair(93+offset,"普通",Detail(data.Input,"普通 "),"推理",Detail(data.Output,"推理 "));
                Pair(113+offset,"缓存",data.Cache.Value,"命中",Detail(data.Cache,"命中率 "));
                Add(11,133+offset,99,20,data.InRate.Meta,12,false,true,false);
                Add(111,133+offset,102,20,data.OutRate.Meta,12,true,true,false);
                Add(11,153+offset,35,20,"模型",12,false,true,false);
                Add(46,153+offset,167,20,data.Price.Meta,13,true,false,false);
            }
            if(note)Add(11,height-23,202,19,data.LocalNote,12,false,true,false);
        }
        string first=data.Week.Has?"周额度剩余 "+data.Week.Value+"%　"+(data.Week.Old?"上次结果　":"")+"重置 "+data.Week.Meta:Reset(data.Week,data);
        Help=first+(data.Five.Has?"\n5 小时剩余 "+data.Five.Value+"%　"+(data.Five.Old?"上次结果　":"")+"重置 "+data.Five.Meta:"")+
            (data.Hint==""?"":"\n"+data.Hint)+(note?"\n"+data.LocalNote:"")+
            "\n单击"+(details?"收起":"展开")+"，按住拖动，右键切换显示或退出";
        Key=String.Join("\n",Cells.ConvertAll(c=>c.Text).ToArray())+"|"+Size.ToString()+"|"+selected+"|"+Help;
    }
    internal void Paint(Graphics g) {
        Clipped=0;
        g.Clear(Paper);
        Color ink=SystemInformation.HighContrast?SystemColors.WindowText:Ink;
        Color muted=SystemInformation.HighContrast?SystemColors.WindowText:Muted;
        const TextFormatFlags flags=TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding|
            TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.PreserveGraphicsClipping;
        foreach (Cell c in Cells) {
            var style=c.Strong?FontStyle.Bold:FontStyle.Regular;
            string face=c.Strong?"Segoe UI":"Microsoft YaHei UI";
            for (int size=c.Pixels;size>=11;--size) {
                using (Font font=new Font(face,size*Scale,style,GraphicsUnit.Pixel)) {
                    var length=TextRenderer.MeasureText(g,c.Text,font,new Size(4096,512),flags&~TextFormatFlags.VerticalCenter);
                    bool fits=length.Width<=c.Box.Width && length.Height<=c.Box.Height;
                    if (!fits && size>11) continue;
                    if (!fits) Clipped++;
                    TextRenderer.DrawText(g,c.Text,font,c.Box,c.Dim?muted:ink,Paper,
                        flags|(c.Right?TextFormatFlags.Right:TextFormatFlags.Left)|TextFormatFlags.EndEllipsis);
                    break;
                }
            }
        }
    }
}
}
