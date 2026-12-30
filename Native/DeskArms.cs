using System;
using System.Windows;
using System.Windows.Media;

namespace Zhaoyue;

internal sealed partial class DeskArt
{
    // One attachment point for the control and its hand. The screen-left
    // attachment belongs to the player's right hand in both layouts.
    internal readonly record struct ContactPoint(Point Device, Point Palm, double Press);
    internal static ContactPoint Contact(DeskPose p, bool left)
    {
        double press = left ? p.Left : p.Right;
        double wave = p.Amount("bye")*(left ? 1 : 0);
        double lift = 24*p.Amount("happy") + wave*(60+10*Math.Sin(p.Time*14))
            + p.Amount("stretch")*24 + p.Amount("lift")*19;
        if (p.Game)
        {
            var (x,y,trigger)=p.Grip(left);
            double pressed = Math.Max(press,trigger);
            var ball = new Point((left ? 235 : 772)+38*x,738+27*y+5*pressed);
            return new(ball,ball+new Vector(left?6:-6,-15-2*pressed-lift*.36),pressed);
        }
        if (left)
        {
            var mouse = new Point(294+59*p.MouseX-9*p.MouseY,793+31*p.MouseY);
            var palm = mouse + new Vector(5+wave*12*Math.Cos(p.Time*14),-19+press*10-lift);
            return new(mouse,palm,press);
        }
        var key = new Point(630+91*p.Reach,813);
        double travel = 51*press;
        double rest = 17*p.Amount("sleep") - 14*p.Amount("thinking");
        return new(key,new Point(key.X+10,740+travel+rest-lift+2*Math.Sin(p.Time*3.4)),press);
    }

    static void Paw(DrawingContext d)
    {
        // The thumb is on the inside. Three soft fingertip lobes overlap the control.
        Fill(d,Skin,"M-35 -48 C-54 -32 -59 -5 -56 13 C-55 31 -39 34 -30 23 C-31 42 -10 48 -1 31 C2 52 27 49 30 26 L35 10 C49 27 71 16 58 -5 L33 -42 Q1 -63 -35 -48Z",Rim("#633D56",7));
        Fill(d,Ink("#FFD2D1"),"M-49 -29 Q-3 -10 47 -19 L28 -42 H-40Z");
        Line(d,"M-31 23 L-30 14 M-2 31 L0 19 M31 25 L31 16","#9A5566",4.8);
        Line(d,"M-43 -5 L-34 -9 M-18 -6 L-8 -9","#FFFDF9",7);
        Line(d,"M-48 11 L-47 17 M-21 25 L-17 27 M8 31 L12 32","#FFB5BA",4.5);
    }

    static void Cuff(DrawingContext d)
    {
        // Scalloped hem and embroidered ribbon are part of the same sleeve.
        Fill(d,Silk,"M-60 -34 L-62 -9 Q-73 12 -48 13 Q-37 27 -20 12 Q-3 28 13 12 Q30 24 44 10 Q70 10 61 -9 L58 -34 Q0 -19 -60 -34Z",Rim(Outline,7));
        Fill(d,Violet,"M-63 -43 Q0 -21 63 -43 L64 -13 Q0 9 -64 -13Z",Rim(Outline,6));
        Line(d,"M-57 -34 Q0 -14 57 -34","#FFDC8B",5);
        Star(d,-12,-19,22,Gold,Rim("#714760",6));
        Dot(d,Ink("#FFFAF5"),-42,-24,4,4);
        Dot(d,Ink("#FFFAF5"),19,-22,4,4);
    }

    static Vector Perpendicular(Vector direction) => new(direction.Y,-direction.X);
    static Vector Direction(double degrees)
    {
        double a=degrees*Math.PI/180;
        return new(-Math.Sin(a),Math.Cos(a));
    }

    void Sleeve(DrawingContext d, DeskPose p, bool left, Vector body, ContactPoint hand)
    {
        int side=left ? -1 : 1;
        var shoulder=new Point(500+side*76,568)+body;
        Vector span=hand.Palm-shoulder;
        double slope=Math.Atan2(-span.X,span.Y)*180/Math.PI;
        double angle = Math.Clamp(slope*.49+(left ? 4 : -4),-36,36);
        if(left) angle+=p.Amount("bye")*13*Math.Sin(14*p.Time);
        var axis=Direction(angle);
        var wrist=hand.Palm-40*axis;
        Vector delta=wrist-shoulder;
        double length=delta.Length;
        var normal=Perpendicular(delta/length);
        var hem=Perpendicular(axis);
        // The elbow only steers the two tangent handles. There is no hinge
        // sprite, joint disc, or independent forearm to expose at full stretch.
        double bend=Math.Clamp((250-length)*.31,7,31);
        var control1=shoulder+delta*.36+normal*(side*bend);
        var control2=wrist-axis*(length*.37);
        Point A(double x) => shoulder+normal*x;
        Point B(double x) => control1+normal*x;
        Point C(double x) => control2+hem*x;
        Point D(double x) => wrist+hem*x;
        var cloth=new StreamGeometry();
        using(var g=cloth.Open())
        {
            g.BeginFigure(A(-33),true,true);
            g.BezierTo(B(-38),C(-69),D(-61),true,true);
            g.QuadraticBezierTo(wrist+axis*11,D(61),true,true);
            g.BezierTo(C(69),B(38),A(33),true,true);
            g.QuadraticBezierTo(shoulder-(delta/length)*54,A(-33),true,true);
        }
        d.DrawGeometry(Silk,Rim(Outline,8),cloth);
        var folds=new StreamGeometry();
        using(var g=folds.Open())
        {
            g.BeginFigure(A(-side*27),true,true);
            g.BezierTo(B(-side*32),C(-side*65),D(-side*55),false,true);
            g.LineTo(D(-side*13),false,true);
            g.QuadraticBezierTo(C(-side*37),B(-side*14),false,true);
            g.LineTo(C(-side*5),false,true);
            g.QuadraticBezierTo(B(4),A(-side*27),false,true);
        }
        d.PushClip(cloth);
        d.DrawGeometry(Lilac,null,folds);
        d.DrawLine(Rim("#FFFFFE",8),B(side*15),C(side*33));
        d.Pop();
        Place(d,hand.Palm.X,hand.Palm.Y,angle,-side,1-.06*hand.Press);
        d.DrawDrawing(glove);
        d.Pop();
        Place(d,wrist.X,wrist.Y,angle,-side,1);
        d.DrawDrawing(cuff);
        d.Pop();
    }
}
