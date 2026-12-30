using System;
using System.Windows;
using System.Windows.Media;

namespace Zhaoyue;

internal sealed partial class DeskArt
{
    static void RearHair(DrawingContext d)
    {
        // One silhouette from crown to the two loose locks behind her shoulders.
        Fill(d,Hair,"M190 376 C144 224 292 87 487 91 C728 76 847 245 807 392 C820 485 853 562 902 546 Q887 589 841 589 Q857 633 906 648 Q824 693 806 742 L220 744 Q162 667 105 676 Q139 661 163 588 Q121 610 79 576 Q139 578 151 492Z",Rim());
        Fill(d,Lilac,"M162 552 Q183 597 218 593 Q176 657 130 667 Q168 672 221 672 L783 673 Q840 635 843 619 Q817 611 805 553 Q778 607 789 634 L754 626 Q725 556 732 406 L253 410 Q295 558 232 609 Q204 604 162 552Z");
        Fill(d,Ink("#9673B7"),"M216 437 Q366 317 752 400 Q718 524 776 660 Q706 639 684 587 L687 698 L317 698 Q278 629 316 572 Q280 641 213 661 Q257 557 216 437Z");
        Line(d,"M162 581 Q188 556 182 523 M213 663 Q263 626 258 560 M779 647 Q752 621 757 567 M862 640 Q817 629 812 585",SoftLine,5);
    }

    // Left as seen by the viewer. The opposite ear is a mirrored articulated layer.
    static void Ear(DrawingContext d)
    {
        Fill(d,Hair,"M176 283 C136 232 132 117 146 58 Q150 36 172 44 C260 66 345 111 377 164 L199 301Z",Rim(Outline,10));
        Fill(d,Ink("#FFFFFF"),"M156 156 Q138 111 157 51 Q252 75 313 125 L244 110Z");
        Fill(d,Pink,"M181 94 Q245 110 315 175 L193 258 Q156 181 168 100 Q170 89 181 94Z",Rim("#965F80",6));
        Fill(d,Ink("#D8799D"),"M174 103 Q219 125 250 168 Q206 149 176 202 Q165 152 174 103Z");
        Fill(d,Silk,"M178 265 Q156 227 159 200 Q169 214 181 215 Q166 193 184 156 Q186 170 199 178 Q196 161 218 145 Q219 164 234 178 Q238 158 256 160 L254 187 Q280 202 278 229 L231 267Z",Rim("#996481",5));
        Line(d,"M184 240 Q180 223 200 205 M206 198 L216 183","#E6BFDA",6);
        Line(d,"M145 72 Q137 155 157 210",Outline,7);
    }

    static void Bodice(DrawingContext d)
    {
        Fill(d,Silk,"M351 676 L372 600 Q392 570 444 560 L453 519 L546 519 L555 560 Q608 569 629 604 L656 696Z",Rim());
        Fill(d,Ink("#FFE1DF"),"M446 559 L457 521 L545 521 L553 557 L499 626Z",Rim("#AB6789",5));
        Fill(d,Violet,"M403 582 L448 556 L501 620 L552 556 L597 582 L537 676 H470Z",Rim());
        Fill(d,Silk,"M396 586 L421 572 L499 642 L575 572 L607 589 L524 697 H477 Z",Rim("#79608C",6));
        Line(d,"M411 587 L501 677 L584 590","#E5A450",7);
        Fill(d,Lilac,"M358 643 Q401 619 439 633 L468 685 H365Z M643 650 Q616 617 570 639 L543 686 H639Z");
    }

    static void Bow(DrawingContext d)
    {
        Fill(d,Violet,"M472 601 L447 659 L472 650 L488 664 L507 613 L533 666 L549 651 L575 662 L540 597Z",Rim(Outline,7));
        Fill(d,Violet,"M499 591 Q457 556 429 567 Q409 576 424 599 Q409 638 453 626 L500 610 L552 626 Q592 635 577 599 Q592 564 562 564 Q537 562 499 591Z",Rim(Outline,8));
        Line(d,"M439 581 Q466 586 475 595 M524 597 Q550 580 567 582","#E2C7FF",7);
        Line(d,"M446 614 L471 605 M534 606 L550 613","#573876",5);
        Dot(d,Gold,500,601,30,29,Rim(Outline,7));
        Dot(d,Violet,500,601,20,20,Rim("#AC6357",4));
        Star(d,500,601,15,Ink("#FFF2BB"));
        Star(d,501,645,14,Gold,Rim("#975546",6));
    }

    static void Iris(DrawingContext d)
    {
        Dot(d,Blend("#4E316D","#945BCD","#FFB7E3"),0,0,59,69,Rim("#422943",8));
        Fill(d,Ink("#583379"),"M-54 -12 Q-52 -61 0 -66 Q53 -59 55 -12 Q1 -41 -54 -12Z");
        Dot(d,Ink("#653284"),1,-2,27,42);
        Fill(d,Ink("#E0A6FF"),"M-45 20 Q-1 54 48 14 Q20 87 -26 47Z");
        Fill(d,Ink("#FFDFDE"),"M-37 39 Q-12 57 28 39 Q9 69 -13 56 Q-27 54 -37 39Z");
        Line(d,"M-46 6 Q-44 25 -32 30 M32 30 Q43 21 46 7","#CC84E1",6);
        Dot(d,Ink("#FFFDFF"),-23,-25,20,20);
        Dot(d,Ink("#FFF3FA"),23,28,12,11);
        Dot(d,Ink("#FFF6FF"),-32,18,6,6);
        Star(d,24,-17,13,Ink("#FFEEBA"));
        Dot(d,Ink("#FFFFFF"),-2,46,5,4);
    }

    // Bangs, cheek layers and the cowlick follow the head. The inner contours
    // stop above the lashes so the gaze still reads at 160 logical pixels.
    static void Bangs(DrawingContext d)
    {
        Fill(d,Hair,"M163 344 Q152 253 233 175 C291 120 381 82 480 89 Q678 76 792 245 Q833 298 838 370 Q853 462 899 466 Q886 494 838 493 Q856 534 881 543 Q862 568 810 559 Q822 613 750 650 Q777 614 747 567 Q723 542 713 487 Q704 452 736 398 Q725 355 688 312 Q663 280 617 245 Q634 252 661 332 Q592 325 547 271 Q540 328 575 368 Q453 352 433 276 Q421 326 368 370 Q355 350 356 308 Q288 324 250 394 Q284 475 242 533 Q204 572 243 623 Q185 616 176 565 Q131 582 90 537 Q143 530 154 465 Q113 496 77 464 Q144 453 163 344Z",Rim(Outline,10));
        Fill(d,Lilac,"M165 347 Q147 441 96 467 Q126 477 162 452 Q138 513 109 540 Q163 516 188 446 Q193 517 160 536 Q201 535 217 510 Q240 477 221 399 Q208 371 231 321 Q203 348 183 393Z");
        Fill(d,Lilac,"M769 317 Q799 369 786 414 Q783 441 827 476 Q798 472 780 458 Q802 541 865 545 Q817 573 776 525 Q795 598 767 627 Q778 568 736 538 Q700 481 758 419Z");
        Fill(d,Lilac,"M257 379 Q288 329 342 306 Q375 276 383 215 Q392 300 368 354 Q409 321 423 280 Q413 236 444 188 Q470 314 551 357 Q466 344 437 261 L429 264 Q417 325 372 357 Q362 341 361 298 Q284 319 257 379Z");
        Fill(d,Ink("#D0B8EF"),"M514 160 Q548 236 599 258 L571 248 Q594 293 647 321 Q581 311 542 255 Q536 317 566 357 Q485 304 514 160Z");
        Fill(d,Ink("#E5D6FA"),"M635 195 Q735 230 801 388 Q761 344 729 325 L754 377 L690 322 Q645 298 619 230 L660 258Z");
        Line(d,"M303 226 Q248 264 235 347 M327 288 Q353 259 359 222 M423 277 Q406 215 456 159 M538 250 Q528 203 501 174 M635 254 Q699 296 710 346 M754 256 Q787 291 792 331",SoftLine,6);
        Line(d,"M463 100 Q348 113 293 174 M516 99 Q589 98 653 134","#FFFEFF",13);
        Fill(d,Ink("#FFFFFF"),"M220 253 Q244 195 326 167 L299 203 L331 200 Q315 216 288 223 Q279 231 261 228 Q242 253 220 253Z M384 179 Q408 143 460 138 L421 181Z M551 157 Q579 144 628 179 Q579 177 561 181Z");
        Dot(d,Ink("#FFFFFF"),237,274,11,10);
        Dot(d,Ink("#FFFFFF"),342,192,11,13);
        Star(d,652,206,25,Ink("#FFFFFF"));
        Line(d,"M178 483 Q188 450 182 417 M803 481 Q824 511 834 510","#FFF6FF",7);
        // Soft side locks overlap the face and hide the shoulder attachment.
        Fill(d,Hair,"M259 297 Q211 365 249 437 Q269 460 306 466 Q297 485 263 484 Q272 529 329 531 Q313 562 281 573 Q310 585 340 567 Q329 623 257 628 Q181 582 201 504 Q180 516 152 497 Q212 468 199 404 Q193 341 238 295",Rim(Outline,8));
        Fill(d,Lilac,"M218 377 Q206 462 285 471 L251 475 Q259 535 314 535 Q287 551 247 531 Q254 592 320 585 Q278 651 229 597 Q255 606 268 581 Q189 548 218 377Z");
        Line(d,"M251 470 Q206 410 224 378 M246 511 Q259 537 290 541",SoftLine,5);
        Fill(d,Hair,"M750 320 Q775 405 689 462 Q702 484 733 477 Q706 525 654 523 Q674 550 711 552 Q696 570 668 573 Q717 620 760 562 Q816 505 772 454 Q803 463 823 442 Q782 415 780 353",Rim(Outline,8));
        Fill(d,Lilac,"M774 390 Q772 454 710 466 Q733 475 752 454 Q733 515 673 528 Q702 545 736 525 Q715 570 689 575 Q745 597 763 538 Q782 497 752 477 Q777 465 774 390Z");
        Line(d,"M751 478 Q742 510 717 528 M208 547 Q211 571 231 583","#FAF2FF",6);
        Fill(d,Silk,"M469 114 Q429 39 531 40 C607 37 615 103 575 112 Q602 56 528 67 Q480 76 485 118",Rim(Outline,8));
        Line(d,"M479 76 Q489 55 527 54","#FFFFFF",6);
    }

    static void Hairpin(DrawingContext d)
    {
        // Long violet bow with gold piping and Q01's right-side crescent.
        Fill(d,Violet,"M779 284 C857 339 834 424 906 471 L855 462 L835 495 Q782 399 793 322 L752 338 L747 280Z",Rim());
        Line(d,"M809 321 Q821 417 872 452","#F5C58C",6);
        Fill(d,Violet,"M770 276 Q800 186 868 236 Q893 252 869 274 Q879 333 821 316 Q886 356 840 384 Q803 405 775 315Z",Rim(Outline,9));
        Line(d,"M790 271 Q834 244 855 255 M795 289 Q825 287 842 303 M804 330 L828 358","#E1C6FF",9);
        Moon(d,724,228,1.20,7);
        Blossom(d,793,267,1.13,-10);
        Blossom(d,745,305,.73,13);
        Blossom(d,817,316,.61,24);
        Star(d,768,173,24,Gold,Rim("#99595C",6));
    }

    static void Braid(DrawingContext d)
    {
        Fill(d,Hair,"M683 492 Q737 495 744 536 Q767 574 723 600 Q746 648 675 659 Q637 648 661 601 Q616 592 647 543Z",Rim());
        Fill(d,Lilac,"M662 529 Q674 565 719 575 L689 592 Q632 578 662 529Z M720 590 Q678 614 681 651 Q723 641 720 590Z");
        Line(d,"M731 536 Q711 562 679 550 M655 572 Q727 594 718 621 M676 642 Q665 615 695 597",SoftLine,5);
        Blossom(d,694,613,.82,-20);
    }

    void Eyes(DrawingContext d, DeskPose p)
    {
        double happy = p.Amount("happy"), frown = p.Amount("grumpy"), focus = p.Amount("thinking");
        double shy = p.Amount("shy"), ask = p.Amount("curious") + p.Amount("peek");
        double shut = Math.Clamp(Math.Max(p.Blink ? 1 : p.Lid,Math.Max(p.Amount("sleep")*1.6,
            Math.Max(shy*1.22,(happy+p.Amount("stretch")+p.Amount("nuzzle"))*1.5))),0,1);
        double gazeX = (p.Game ? -6*p.Pad.RX - 3*p.Pad.LX : p.MouseX*9) + 1.8*Math.Sin(1.3*p.Time);
        double gazeY = 3 - 7*p.Amount("listen") - 7*focus + 3*Math.Max(p.Left,p.Right) + 3*(p.Game ? p.Pad.RY : p.MouseY);
        for (int side=-1;side<=1;side+=2)
        {
            Place(d,500+side*130,409,0,-side,.95);
            Place(d,0,-90+6*frown+side*10*ask,13*frown-6*shy);
            Line(d,"M-46 4 Q-21 -16 17 -7","#986781",8);
            d.Pop();

            if (shut < .96)
            {
                Place(d,0,shut*27,0,1,(1-shut)*(1-.21*focus-.19*frown));
                const string eyeShape = "M-73 -35 C-39 -86 38 -82 70 -38 C81 -1 67 62 14 70 C-51 82 -88 41 -73 -35Z";
                Fill(d,Ink("#FFFEFA"),eyeShape);
                d.PushClip(PathOf(eyeShape));
                Place(d,5-side*gazeX,-2+gazeY,0,-side,.94);
                d.DrawDrawing(eye);
                d.Pop(); d.Pop();
                Line(d,"M-70 22 Q-66 49 -36 58 M48 54 Q61 47 65 37","#AC6375",6);
                Place(d,0,0,frown*10,-1,1);
                Fill(d,Ink("#422942"),"M-75 -23 Q-54 -88 45 -76 Q76 -72 103 -89 L90 -67 L112 -65 Q110 -52 91 -45 Q85 -16 72 10 Q72 -52 7 -53 Q-42 -54 -75 -23Z");
                d.Pop(); d.Pop();
            }
            else
            {
                Line(d,happy+shy>.5 ? "M-66 24 Q-12 -40 51 15 M-63 22 L-83 14" :
                    "M-66 5 Q-15 45 53 8 M-66 5 L-82 0",Outline,13);
            }
            d.Pop();
        }
    }

    void Portrait(DrawingContext d, DeskPose p)
    {
        double rest=p.Amount("sleep"), joy=p.Amount("happy"), shy=p.Amount("shy"), pout=p.Amount("grumpy");
        double flutter = Math.Sin(13*p.Seconds)*(p.Amount("ears")+joy*.65+p.Amount("listen")*.48);
        double sway = Math.Sin(2.6*p.Time)*1.4;
        for (int side=-1;side<=1;side+=2)
        {
            d.PushTransform(new RotateTransform(side*(9*flutter+13*rest+sway),500+side*226,221));
            if (side==1) d.PushTransform(new ScaleTransform(-1,1,500,0));
            d.DrawDrawing(ear);
            if (side==1) d.Pop();
            d.Pop();
        }
        Braid(d);
        Fill(d,Complexion,"M241 340 C241 200 375 154 501 149 Q748 153 757 358 C780 509 619 559 507 557 C375 556 238 523 241 390Z",Rim(Outline,10));
        for(int side=-1;side<=1;side+=2)
        {
            Place(d,500+side*159,481,0,1+.16*shy,1+.17*joy);
            Dot(d,Ink("#64FF94A5"),0,0,52,19);
            d.PushOpacity(.68+.3*(joy+shy));
            Line(d,"M-19 -4 L-25 6 M-1 -6 L-8 7 M16 -4 L11 6","#EF728C",5);
            d.Pop(); d.Pop();
        }
        Eyes(d,p);
        Dot(d,Ink("#FFB3AB"),500,451,5,3.5);
        double talking = p.Amount("talk")*(p.Mouth<0 ? .44+.48*Math.Sin(18*p.Time):p.Mouth);
        double open = Math.Max(joy,Math.Max(talking,.36*p.Amount("curious")));
        Place(d,501,494+3*rest);
        if (open>.14)
        {
            Place(d,0,0,0,.7+open*.3,.32+open*.68);
            Fill(d,Ink("#A84464"),"M-28 -7 Q-5 2 28 -7 Q21 30 0 29 Q-20 29 -28 -7Z",Rim("#682D50",6));
            Fill(d,Ink("#FF95A1"),"M-16 12 Q-2 3 16 12 Q8 26 -1 26 Q-12 25 -16 12Z");
            d.Pop();
        }
        else if (rest>.55) Dot(d,Ink("#B46274"),0,0,10,7);
        else Line(d,pout>.4 ? "M-23 8 Q-14 -7 -3 1 Q10 -7 23 8" :
            "M-26 0 Q-13 14 0 2 Q13 14 26 0","#7C3951",7);
        d.Pop();
        d.DrawDrawing(fringe);
        d.PushTransform(new RotateTransform(4*Math.Sin(p.Time*3)-5*p.Turn,780,305));
        Line(d,"M769 307 L761 408 M786 319 L790 370","#955457",8);
        Line(d,"M769 307 L761 408 M786 319 L790 370","#FFCB70",4);
        Star(d,790,374,15,Gold,Rim(GoldLine,7));
        Moon(d,761,413,.38,20);
        d.Pop();
        d.DrawDrawing(ornaments);
    }

    static void Reactions(DrawingContext d, DeskPose p)
    {
        double bounce=9*Math.Sin(p.Time*5);
        void Badge(string type,double amount,double x,double y)
        {
            if (amount<=.01) return;
            Place(d,x,y+bounce,-10,amount,amount);
            if (type=="spark") Star(d,0,0,46,Gold,Rim("#FFFBF0",5));
            else if(type=="heart") Fill(d,Pink,"M0 35 C-93 -23 -22 -64 0 -28 C36 -63 81 -13 0 35Z",Rim("#FFF6F4",8));
            else if (type=="!")
            {
                Line(d,"M0 -48 L0 4","#FFFAF4",28);
                Line(d,"M0 -48 L0 4","#F39643",15);
                Dot(d,Gold,0,33,11,11,Rim("#FFFBF8",7));
            }
            else
            {
                string shape = type=="?" ? "M-28 -21 C-27 -77 57 -58 21 -20 Q-2 -10 0 5" : "M-21 -27 H23 L-20 22 H24";
                Line(d,shape,"#FFF6FF",24);
                Line(d,shape,"#9364C7",12);
                if (type=="?") Dot(d,Violet,0,36,11,11,Rim("#FFFBF8",6));
            }
            d.Pop();
        }
        Badge("spark",p.Amount("happy"),88,307); Badge("spark",p.Amount("happy"),919,180);
        Badge("heart",p.Amount("shy")+p.Amount("bye")+p.Amount("nuzzle"),94,346);
        Badge("!",p.Amount("ears")+p.Amount("listen"),85,285);
        Badge("?",p.Amount("curious")+p.Amount("peek"),925,177);
        Badge("z",p.Amount("sleep")*.61,886,215); Badge("z",p.Amount("sleep"),936,146);
        if (p.Amount("thinking")>.1)
            for(int i=0;i<3;i++)
                Dot(d,Violet,52+i*32,352+7*Math.Sin(p.Time*5-i),11,11,Rim("#FFF6FF",5));
    }
}
