using System;
using System.Drawing;
using System.IO;
using System.Text;

namespace CodexUsageBar {
// Coordinates describe the available client area, not desktop pixels; window moves and DPI changes remain bounded.
sealed class HudPosition {
    public double X,Y;
    public static Rectangle Clamp(Rectangle host,Size size,Point point,int margin) {
        int left=host.Left+margin,top=host.Top+margin;
        return new Rectangle(Math.Max(left,Math.Min(point.X,host.Right-margin-size.Width)),
            Math.Max(top,Math.Min(point.Y,host.Bottom-margin-size.Height)),size.Width,size.Height);
    }
    public static HudPosition From(Rectangle host,Rectangle rect,int margin) {
        return new HudPosition {X=Fraction(rect.Left-host.Left-margin,host.Width-2*margin-rect.Width),
            Y=Fraction(rect.Top-host.Top-margin,host.Height-2*margin-rect.Height)};
    }
    static double Fraction(int offset,int free) {return free<=0?0:Math.Max(0,Math.Min(1,(double)offset/free));}
    public Rectangle Map(Rectangle host,Size size,int margin) {
        return Clamp(host,size,new Point(host.Left+margin+(int)Math.Round(Math.Max(0,host.Width-2*margin-size.Width)*X),
            host.Top+margin+(int)Math.Round(Math.Max(0,host.Height-2*margin-size.Height)*Y)),margin);
    }
    public static bool Safe(Rectangle host,Rectangle rect,Rectangle[] protectedAreas,int margin) {
        Rectangle inner=Rectangle.Inflate(host,-margin,-margin);
        if(!inner.Contains(rect))return false;
        foreach(Rectangle area in protectedAreas)if(rect.IntersectsWith(area))return false;
        return true;
    }
    public static HudPosition Load(string path) {
        if(!File.Exists(path))return null;
        var obj=Json.Obj(Json.Parse(File.ReadAllText(path)));
        if(Json.Num(Json.Get(obj,"schemaVersion"))!=1)throw new InvalidDataException("Invalid HUD position schema");
        if(!(Json.Get(obj,"manual") is bool))throw new InvalidDataException("Invalid HUD position mode");
        if(!(bool)Json.Get(obj,"manual"))return null;
        if(!obj.ContainsKey("x")||!obj.ContainsKey("y"))throw new InvalidDataException("Missing HUD coordinates");
        double x=Convert.ToDouble(obj["x"],System.Globalization.CultureInfo.InvariantCulture),
            y=Convert.ToDouble(obj["y"],System.Globalization.CultureInfo.InvariantCulture);
        if(Double.IsNaN(x)||Double.IsInfinity(x)||Double.IsNaN(y)||Double.IsInfinity(y)||x<0||x>1||y<0||y>1)
            throw new InvalidDataException("Invalid HUD position");
        return new HudPosition{X=x,Y=y};
    }
    public static void Save(string path,HudPosition value) {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp=path+".tmp";
        File.WriteAllText(temp,Json.Encode(new {schemaVersion=1,manual=value!=null,x=value==null?0:value.X,y=value==null?0:value.Y}),new UTF8Encoding(false));
        if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
    }
}
}
