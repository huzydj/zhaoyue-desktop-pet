using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Zhaoyue;

internal static class InteractionChecks
{
    static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

    internal static Task Run()
    {
        var drafts = new ChatDrafts { Text = "私聊草稿" };
        var key = new object();
        drafts.Attach(key, true);
        Check(!drafts.Sharing && drafts.Text == "私聊草稿", "Private draft switched automatically");
        drafts.Switch();
        Check(drafts.Sharing && drafts.Text == "", "Leaked private draft");
        drafts.Text = "共享草稿";
        drafts.Switch();
        Check(drafts.Text == "私聊草稿", "Lost private draft");
        drafts.Text = "";
        drafts.Switch();
        Check(drafts.Text == "共享草稿", "Lost shared draft");
        drafts.Attach(null, true);
        Check(!drafts.Sharing && drafts.Text == "", "Stopped share became private");

        drafts.Attach(key, true);
        Check(drafts.Sharing && drafts.Text == "", "Empty composer didn't follow new share");
        drafts.Text = "第一句";
        Check(drafts.Queue(true) && drafts.Text == "", "No room to continue typing");
        string first = drafts.Take();
        drafts.Text = "左边";
        Check(drafts.Queue(true), "Cannot add to a pending conversation");
        drafts.Text = "第三个";
        Check(drafts.Queue(true), "Lost second addition");
        drafts.Text = "正在写";
        drafts.Finish(key, first, true);
        string next = drafts.Take();
        Check(next == "左边" + Environment.NewLine + "第三个" && drafts.Text == "正在写", "Bad follow-up order");
        drafts.Switch();
        drafts.Text = "另一条私聊";
        drafts.Finish(key, next, false);
        Check(drafts.Text == "另一条私聊", "Shared failure changed private text");
        drafts.Switch();
        Check(drafts.Text == next + Environment.NewLine + "正在写", "Lost text on send failure");
        Check(drafts.Queue(true) && !drafts.CheckPicture(false) && !drafts.HasNext && drafts.Text.StartsWith("左边"),
            "Paused share kept sending");
        Check(drafts.Queue(false) && !drafts.CheckPicture(true) && !drafts.HasNext, "Text-only follow-up gained an image");
        drafts.Text = new string('字', 4000);
        Check(drafts.Queue(true), "4000 character message rejected");
        drafts.Text = "不要截断";
        Check(!drafts.Queue(true) && drafts.Text == "不要截断", "Long follow-up dropped later edits");
        drafts.Attach(new object(), true);
        drafts.Finish(key, next, false);
        Check(!drafts.Sharing && drafts.Text == "另一条私聊" && !drafts.HasNext, "New session inherited queue");
        drafts.Switch();
        Check(drafts.Text == "", "New session inherited stale reply");

        var presence = new PetPresence(new Random(1));
        presence.Reset(0);
        Check(presence.Stroke(0, .22, .2) == null && presence.Stroke(120, .56, .2) == null &&
              presence.Stroke(150, .55, .2) == null, "Single sweep or jitter caused a stroke");
        Check(presence.Stroke(310, .26, .2) == "nuzzle", "Missing first stroke");
        Check(presence.Stroke(2_000, .64, .2) == null && presence.Stroke(2_150, .3, .2) == null &&
              presence.Stroke(2_300, .62, .2) == "happy", "Missing repeated stroke");
        presence.Stroke(5_000, .3, .2);
        presence.Stroke(5_150, .6, .2);
        presence.LeaveHead();
        Check(presence.Stroke(5_250, .3, .2) == null, "Re-entry completed old stroke");
        Check(presence.Tap(6_000, .3, .1) == "ears" && presence.Tap(6_300, .3, .1) == "grumpy" &&
              presence.Tap(8_000, .5, .27) == "shy", "Different taps got the same action");

        var input = new TextBox();
        _ = Desktop.Composer(input, new(), new(), new(), new(), () => { }, () => { }, () => { });
        input.Measure(new Size(210, double.PositiveInfinity));
        double height = input.DesiredSize.Height;
        input.Text = "第一行\n第二行\n第三行\n第四行\n第五行\n第六行";
        input.Measure(new Size(209, double.PositiveInfinity));
        Check(input.AcceptsReturn && input.DesiredSize.Height > height && input.DesiredSize.Height <= 106,
            "Multiline composer should grow then scroll");
        return Task.CompletedTask;
    }
}
