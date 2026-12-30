using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Zhaoyue;

// Front-facing chibi artwork in a 1000 by 1000 design space. The daily Q01
// sequence and user-supplied sprite skins have separate drawing paths.
internal sealed partial class DeskArt
{
    const string Outline = "#493557", SoftLine = "#806590", GoldLine = "#A6634A";
    static readonly Dictionary<string, SolidColorBrush> paints = new();
    static readonly Dictionary<(string,double), Pen> strokes = new();
    static readonly Dictionary<string, Geometry> paths = new();
    static readonly Brush Silk = Blend("#FFFBFF","#F3E8FF","#D1B7F2"),
        Hair = Blend("#FFFAFF","#F6EEFF","#DCC9FA"),
        Lilac = Blend("#F3ECFF","#C9A7ED","#AD83DF"),
        Violet = Blend("#B396FC","#8059C3","#5D408E"),
        Gold = Blend("#FFF7AD","#FFCF67","#F89D50"),
        Pink = Blend("#FFDCE2","#FFA9BF","#EE7AA4"),
        Skin = Blend("#FFF8F3","#FFEDE9","#FFDAD8"),
        Complexion = Blend("#F6A7B8","#FFF6EF","#FFF0E9");

    static DeskArt? shared;
    internal static DeskArt Load() => shared ??= new DeskArt();

    readonly DrawingGroup hairBack, fringe, ornaments, ear, tunic, collar, eye,
        table, keyboard, console, mouse, lever, glove, cuff, teacup;
    DeskArt()
    {
        hairBack = Layer(RearHair);
        fringe = Layer(Bangs);
        ornaments = Layer(Hairpin);
        ear = Layer(Ear);
        tunic = Layer(Bodice);
        collar = Layer(Bow);
        eye = Layer(Iris);
        table = Layer(Desk);
        keyboard = Layer(Keyboard);
        console = Layer(GameSurface);
        mouse = Layer(Mouse);
        lever = Layer(StickBall);
        glove = Layer(Paw);
        cuff = Layer(Cuff);
        teacup = Layer(Cup);
    }

    static DrawingGroup Layer(Action<DrawingContext> paint)
    {
        var layer = new DrawingGroup();
        using (var d = layer.Open()) paint(d);
        layer.Freeze();
        return layer;
    }

    static Color ColorOf(string hex) => (Color)ColorConverter.ConvertFromString(hex)!;
    static Brush Ink(string hex)
    {
        if (!paints.TryGetValue(hex, out var brush))
        {
            brush = new SolidColorBrush(ColorOf(hex));
            brush.Freeze();
            paints.Add(hex, brush);
        }
        return brush;
    }
    static Brush Blend(params string[] colors)
    {
        var brush = new LinearGradientBrush {StartPoint = new(.46,0), EndPoint = new(.54,1)};
        for (int i=0; i<colors.Length; i++)
            brush.GradientStops.Add(new(ColorOf(colors[i]),i/(double)(colors.Length-1)));
        brush.Freeze();
        return brush;
    }
    static Pen Rim(string hex = Outline, double width = 8)
    {
        if (!strokes.TryGetValue((hex,width),out var pen))
        {
            pen = new Pen(Ink(hex),width) { LineJoin = PenLineJoin.Round,
                StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            strokes.Add((hex,width),pen);
        }
        return pen;
    }
    static Geometry PathOf(string data)
    {
        if (!paths.TryGetValue(data, out var path))
        {
            path = Geometry.Parse(data);
            path.Freeze();
            paths.Add(data,path);
        }
        return path;
    }

    static void Fill(DrawingContext d, Brush brush, string shape, Pen? line = null) =>
        d.DrawGeometry(brush,line,PathOf(shape));
    static void Line(DrawingContext d, string shape, string color, double width) =>
        d.DrawGeometry(null,Rim(color,width),PathOf(shape));
    static void Dot(DrawingContext d, Brush brush, double x, double y, double rx, double ry, Pen? line = null) =>
        d.DrawEllipse(brush,line,new(x,y),rx,ry);
    static void Box(DrawingContext d, Brush brush, double x, double y, double width, double height, double radius, Pen? line = null) =>
        d.DrawRoundedRectangle(brush,line,new Rect(x,y,width,height),radius,radius);
    // Local X axis is across the hand, Y axis runs from the wrist to the fingers.
    static void Place(DrawingContext d, double x, double y, double angle = 0, double sx = 1, double sy = 1)
    {
        double a = angle * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        d.PushTransform(new MatrixTransform(c*sx,s*sx,-s*sy,c*sy,x,y));
    }
    static void Star(DrawingContext d,double x,double y,double r,Brush color,Pen? line=null)
    {
        Place(d,x,y,0,r/30,r/30);
        Fill(d,color,"M0 -32 Q4 -6 27 0 Q4 5 0 32 Q-5 5 -27 0 Q-5 -6 0 -32Z",line);
        d.Pop();
    }
    static void Blossom(DrawingContext d, double x, double y, double scale, double angle)
    {
        Place(d,x,y,angle,scale,scale);
        for (int i=0; i<5;i++)
        {
            d.PushTransform(new RotateTransform(i*72));
            Fill(d,Silk,"M-6 2 C-32 -13 -17 -49 1 -35 C19 -46 29 -13 6 2Z",Rim("#815577",4));
            Line(d,"M0 -9 L1 -18","#E8A39C",4);
            d.Pop();
        }
        Dot(d,Gold,0,0,10,10,Rim("#995445",4));
        Dot(d,Ink("#FFF9D5"),-2,-3,4,4);
        d.Pop();
    }
    static void Moon(DrawingContext d, double x,double y,double scale,double angle)
    {
        Place(d,x,y,angle,scale,scale);
        Fill(d,Gold,"M20 -52 C-28 -81 -83 -28 -53 27 C-26 76 48 66 57 9 C35 51 -29 36 -28 -9 Q-27 -44 20 -52Z",Rim("#854D5A",6));
        Line(d,"M-44 -20 Q-38 -36 -26 -41 M-35 34 L-29 38","#FFFADB",7);
        Star(d,16,-10,23,Ink("#FFF297"),Rim("#B26947",5));
        d.Pop();
    }

    internal void Draw(DrawingContext d, DeskPose p)
    {
        if (DeskLayeredArt.TryLoad() is { } layered)
        {
            layered.Draw(d, p);
            return;
        }
        double rest = p.Amount("sleep"), breathe = Math.Sin(p.Time*2.6);
        double dx = 14*p.Turn + 3*Math.Sin(p.Time*1.5);
        double dy = 3*breathe + 3*Math.Max(p.Left,p.Right) + 35*rest - .65*p.Lift;
        double angle = 4*p.Turn + 5*p.Amount("curious") - 4*p.Amount("listen") + 4*rest
            + 2*p.Amount("shy") + Math.Sin(1.9*p.Time)*.95 + 3*p.Amount("nuzzle")*Math.Sin(6*p.Time);
        double nod = 27*rest - 10*p.Amount("listen") + 6*p.Amount("shy") + 4*p.Amount("grumpy");
        var head = new TransformGroup();
        head.Children.Add(new RotateTransform(angle,500,487));
        // Leave room for the upper ear at full steering lock during a head tilt.
        head.Children.Add(new TranslateTransform(dx,Math.Max(dy+nod,Math.Abs(angle)*5.5-25)));
        d.PushTransform(new ScaleTransform(.16,.16));
        d.PushTransform(head);
        d.DrawDrawing(hairBack);
        d.Pop();
        var body = new Vector(dx*.55,dy*.72);
        Place(d,body.X,body.Y);
        d.DrawDrawing(tunic);
        d.Pop();

        d.DrawDrawing(table);
        d.DrawDrawing(p.Game ? console : keyboard);
        var left = Contact(p,true);
        var right = Contact(p,false);
        if (p.Game) Pads(d,p,left,right);
        else Keys(d,p,left,right);
        Sleeve(d,p,true,body,left);
        Sleeve(d,p,false,body,right);
        Place(d,body.X,body.Y);
        d.DrawDrawing(collar);
        d.Pop();
        d.PushTransform(head);
        Portrait(d,p);
        d.Pop();
        Reactions(d,p);
        d.Pop();
    }
}
