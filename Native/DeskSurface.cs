using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Zhaoyue;

internal sealed partial class DeskArt
{
    static void Desk(DrawingContext d)
    {
        // The far edge is the cat's side. Near edge shifts left and widens.
        Fill(d,Violet,"M32 917 L80 693 Q83 665 117 665 H919 Q954 665 956 691 L970 923 Q972 971 926 971 H69 Q23 971 32 917Z",Rim(Outline,11));
        Fill(d,Lilac,"M32 908 L78 686 Q84 661 115 661 H919 Q953 661 954 685 L969 901 Q972 944 926 944 H72 Q24 944 32 908Z",Rim(Outline,10));
        Fill(d,Blend("#6C5591","#574273"),"M57 897 L96 697 Q101 681 119 681 H912 Q932 681 932 701 L944 900 Q947 922 926 922 H81 Q53 922 57 897Z",Rim("#FFF0D7",7));
        Line(d,"M79 932 H305 M334 932 H382 M742 932 H926","#F8E3FF",5);
        Line(d,"M164 957 H414 M607 957 H862","#F5BB74",5);
        Star(d,504,956,13,Gold);
        Dot(d,Ink("#FFFBDB"),472,956,4,4);
        Dot(d,Ink("#FFFBDB"),536,956,4,4);
        for(int x=875;x<924;x+=22) Dot(d,Ink(x==875?"#FFDA89":"#EAD5FF"),x,957,6,5);
    }

    static void Label(DrawingContext d,string name,double x,double y,double size,Brush color)
    {
        // Legends face the player, including the directional ABXY cluster.
        var text = new FormattedText(name,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal),
            size,color,1);
        Place(d,x,y,180);
        d.DrawText(text,new Point(-text.Width*.5,-text.Height*.5));
        d.Pop();
    }

    static void Keyboard(DrawingContext d)
    {
        // Lunar mouse mat with a stitched rim.
        Fill(d,Ink("#3C274C"),"M100 892 L190 718 Q199 700 225 700 H409 Q446 700 435 735 L395 886 Q388 910 361 910 H128 Q92 910 100 892Z");
        Fill(d,Blend("#D0AEF3","#FFF0D7","#F7CEE6"),"M106 876 L188 710 Q196 693 222 693 H410 Q444 693 435 725 L394 881 Q388 900 360 900 H130 Q94 900 106 876Z",Rim(Outline,6));
        Line(d,"M142 877 L217 718 L408 718 L368 880 H176","#FCF6FF",6);
        Moon(d,261,788,1.15,12);
        Star(d,352,757,19,Ink("#FFFFFF"));
        Star(d,207,844,21,Ink("#FFFFFF"));
        // Shear the keyboard and its cap labels together to preserve the plane.
        d.PushTransform(new MatrixTransform(1,0,-.18,1,470,700));
        Box(d,Ink("#3E294E"),-3,10,452,207,23,Rim("#3A284E",6));
        Box(d,Violet,0,0,446,205,21,Rim(Outline,7));
        Box(d,Ink("#C89CE2"),4,0,438,187,18,Rim("#FFDCA0",5));
        string[] rows={" ","MNBVCXZ","LKJHGFDSA","OIUYTREWQ"};
        for(int row=0;row<4;row++)
        for(int col=0;col<9;col++)
        {
            if (row==0 && col is >=3 and <=6) continue;
            int n=row==0 && col==2 ? 5:1;
            double x=14+47*col, y=10+43*row, width=47*n-5;
            bool accent = row==1 && col==6 || row==2 && col>=5 && col<=7;
            Brush top = n>1 ? Gold : accent ? Ink("#FFD6DF")
                : col is 0 or 8 ? Ink("#DECEFF") : Silk;
            Box(d,Ink("#745289"),x,y+5,width,37,8,Rim("#755581",4));
            Box(d,top,x,y,width,34,7,Rim("#614671",4));
            if (row==0 && n>1) Line(d,"M170 28 H263","#B47C5F",5);
            else if(row==0 || row==1 && col>=7)
                Star(d,x+21,y+17,11,Ink("#8459AD"));
            else Label(d,rows[row][col].ToString(),x+21,y+16,24,Ink("#634675"));
        }
        d.Pop();
        Star(d,909,800,17,Gold);
        Star(d,914,846,9,Ink("#FFEFED"));
    }

    static void Mouse(DrawingContext d)
    {
        Dot(d,Ink("#4C745280"),0,15,63,74);
        Box(d,Lilac,-57,-67,114,148,49,Rim(Outline,8));
        Box(d,Silk,-56,-73,112,137,49,Rim(Outline,7));
        Line(d,"M-51 7 Q0 -3 51 7 M0 6 V61","#825C95",5);
        Box(d,Violet,-9,10,18,31,9,Rim(Outline,4));
        Line(d,"M-42 62 Q0 90 42 62","#FFE79E",5);
    }

    static void Cup(DrawingContext d)
    {
        // Small jasmine tea cup on the outer corner, clear of the mouse travel.
        Dot(d,Ink("#54406A"),1,54,79,22);
        Dot(d,Lilac,0,42,83,27,Rim(Outline,7));
        Dot(d,Silk,0,38,77,22,Rim("#FFF6DF",5));
        Dot(d,Lilac,-57,-9,30,28,Rim(Outline,7));
        Dot(d,Ink("#52405E"),-60,-8,14,12);
        Fill(d,Silk,"M-56 -40 Q-60 42 -6 42 Q58 49 56 -40Z",Rim(Outline,8));
        Dot(d,Silk,0,-40,56,24,Rim(Outline,8));
        Dot(d,Ink("#C27653"),0,-38,44,14);
        Dot(d,Ink("#EAAB68"),-3,-36,38,10);
        Line(d,"M-30 -39 Q-20 -46 -6 -44","#FFF7D7",4);
        Blossom(d,0,6,.5,10);
    }

    void Keys(DrawingContext d, DeskPose p, ContactPoint left, ContactPoint right)
    {
        // The light follows the rounded fingertip target, never the key identity.
        var x=right.Device.X;
        if (right.Press>.02)
        {
            d.PushOpacity(right.Press);
            d.PushTransform(new MatrixTransform(1,0,-.18,1,470,700));
            int col=(int)Math.Round((x-485)/47);
            Box(d,Gold,14+47*col,96,42,37,8,Rim("#FFF9D0",6));
            d.Pop(); d.Pop();
        }
        Dot(d,Ink("#53472C63"),right.Palm.X-6,822,64,22);
        Place(d,left.Device.X,left.Device.Y,10+p.MouseX*7,.89,.9);
        d.DrawDrawing(mouse);
        if (p.Left>.1)
        {
            d.PushOpacity(p.Left);
            Line(d,"M17 50 Q34 49 40 31","#FFBD51",9);
            d.Pop();
        }
        d.Pop();
        Place(d,121,753,-3,.76,.76);
        d.DrawDrawing(teacup);
        d.Pop();
        if(p.Amount("sleep")>.7) return;
        for(int i=0;i<2;i++)
        {
            double t=(p.Time*.47+.5*i)%1;
            d.PushOpacity(.72*Math.Sin(Math.PI*t));
            Place(d,103+15*i+Math.Cos(t*5)*10,705-68*t,0,.8,.85);
            Line(d,"M0 0 C18 -12 -19 -18 1 -36","#FFF9FC",7);
            d.Pop(); d.Pop();
        }
    }

    static readonly (ushort Id,int X,int Y,string Name,string Color)[] Buttons = [
        (0x1000,398,744,"A","#CDF4D9"),(0x2000,339,789,"B","#FFBDCA"),
        (0x4000,457,789,"X","#BFDFFF"),(0x8000,398,833,"Y","#FFE4A1")];
    static readonly (ushort Id,int X,int Y,double Rotation)[] Directions = [
        (1,610,835,180),(2,610,743,0),(4,660,789,90),(8,560,789,-90)];
    static readonly (ushort Id,int X,string Name)[] Triggers = [
        (0,222,"RT"),(0x200,401,"RB"),(0x100,594,"LB"),(0,777,"LT")];

    static void GameSurface(DrawingContext d)
    {
        Fill(d,Blend("#DBC0F3","#FFF6FD","#EDDFFF"),"M90 886 L170 710 Q176 695 209 695 H898 Q915 695 915 713 L927 889 Q927 910 901 910 H111 Q81 910 90 886Z",Rim("#745386",6));
        Line(d,"M181 714 H365 M664 714 H901 M111 892 H154 M851 892 H908","#FFFCFF",7);
        foreach(var b in Buttons)
        {
            Dot(d,Ink("#755083"),b.X,b.Y+6,28,23,Rim(Outline,5));
            Dot(d,Ink(b.Color),b.X,b.Y,28,23,Rim(Outline,5));
            Label(d,b.Name,b.X,b.Y,27,Ink(Outline));
        }
        Place(d,610,789);
        Fill(d,Violet,"M-25 -64 H25 V-23 H76 V23 H25 V68 H-25 V23 H-76 V-23 H-25Z",Rim(Outline,7));
        Dot(d,Ink("#6F48A0"),0,0,21,20);
        d.Pop();
        foreach(var arrow in Directions)
        {
            Place(d,arrow.X,arrow.Y,arrow.Rotation);
            Fill(d,Silk,"M0 -11 L13 9 H-13Z");
            d.Pop();
        }
        foreach(var b in Triggers)
        {
            Box(d,Ink("#745089"),b.X-59,867,118,38,10,Rim(Outline,5));
            Box(d,b.Id==0?Lilac:Silk,b.X-59,860,118,38,10,Rim(Outline,5));
            Label(d,b.Name,b.X,879,26,Ink(Outline));
        }
        Star(d,503,882,19,Gold,Rim("#72455E",5));
        for (int i=0;i<2;i++)
        {
            double x=i==0 ? 237:756;
            Dot(d,Violet,x,828,65,30,Rim(Outline,7));
            Dot(d,Ink("#413156"),x,824,51,20,Rim("#FFDA99",5));
        }
        Moon(d,876,757,.56,9);
        Star(d,148,840,20,Gold,Rim("#9C617D",6));
        Star(d,889,818,15,Violet);
    }

    static void StickBall(DrawingContext d)
    {
        Dot(d,Blend("#F6D9FF","#AC79E3","#7345A7"),0,0,51,47,Rim(Outline,8));
        Line(d,"M-34 10 Q-28 32 -6 33","#E6B4F6",6);
        Dot(d,Ink("#FFF5FD"),25,17,9,6);
    }

    void Pads(DrawingContext d, DeskPose p, ContactPoint left, ContactPoint right)
    {
        foreach(var b in Buttons)
            if ((b.Id&p.Pad.Buttons)!=0)
                Dot(d,Ink("#99FFF17E"),b.X,b.Y+3,29,24,Rim("#FFB337",9));
        foreach(var arrow in Directions)
            if ((arrow.Id&p.Pad.Buttons)!=0)
            {
                Place(d,arrow.X,arrow.Y,arrow.Rotation);
                Fill(d,Gold,"M0 -16 L18 12 H-18Z",Rim("#FFFDDE",4));
                d.Pop();
            }
        foreach(var b in Triggers)
        {
            double pressure=b.Id==0 ? (b.X>500 ? p.Pad.LT : p.Pad.RT) : ((b.Id&p.Pad.Buttons)!=0?1:0);
            if (pressure<.015) continue;
            Box(d,Ink("#42FFB023"),b.X-56,859,112,41,10,Rim("#F79534",6));
            Box(d,Gold,b.X-51,894,102*pressure,8,4);
        }
        void Stick(ContactPoint hand, int x, int mask)
        {
            var pivot=new Point(x,824);
            if ((mask&p.Pad.Buttons)!=0)
                Dot(d,Ink("#40FFFCC9"),x,823,63,29,Rim("#FFBE39",8));
            d.DrawLine(Rim(Outline,36),pivot,hand.Device);
            d.DrawLine(Rim("#B3A7D6",23),pivot,hand.Device);
            d.DrawLine(Rim("#FFF9FF",9),pivot-new Vector(5,0),hand.Device-new Vector(5,0));
            Place(d,hand.Device.X,hand.Device.Y,0,.92,.92);
            d.DrawDrawing(lever);
            d.Pop();
        }
        Stick(left,237,0x80);
        Stick(right,756,0x40);
    }
}
