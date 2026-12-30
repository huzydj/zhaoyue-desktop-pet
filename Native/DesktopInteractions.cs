using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Zhaoyue;

// Drafts are local to the composer. Only explicit private sends use Backend's outbox.
internal sealed class ChatDrafts
{
    string privateText = "";
    string sharedText = "";
    string next = "";
    bool withPicture;
    internal object? Grant { get; private set; }
    internal bool Sharing { get; private set; }
    internal bool Sending { get; private set; }
    internal bool HasNext => next.Length > 0;
    internal string Notice { get; private set; } = "";
    internal string Text
    {
        get => Sharing ? sharedText : privateText;
        set { if (Sharing) sharedText = value; else privateText = value; }
    }

    internal void Attach(object? key, bool autoSelect)
    {
        if (Grant == key) return;
        Grant = key;
        sharedText = next = Notice = "";
        Sending = false;
        Sharing = key != null && autoSelect && privateText.Length == 0;
    }

    internal void Switch() => Sharing = Grant != null && !Sharing;

    static string Together(string first, string second) =>
        first.Length == 0 ? second : second.Length == 0 ? first : first + Environment.NewLine + second;

    // Merge quick additions into one follow-up so each fragment doesn't interrupt the reply.
    internal bool Queue(bool picture)
    {
        if (!Sharing || string.IsNullOrWhiteSpace(sharedText) || HasNext && picture != withPicture) return false;
        string joined = Together(next, sharedText.Trim());
        if (joined.Length > 4000) return false;
        next = joined;
        withPicture = picture;
        sharedText = "";
        Notice = "等这句回完就发，可以继续补充。";
        return true;
    }

    internal bool CheckPicture(bool picture)
    {
        if (!HasNext || picture == withPicture) return true;
        sharedText = Together(next, sharedText);
        next = "";
        Notice = "共享状态变了，补充的话已放回草稿。";
        return false;
    }

    internal string Take()
    {
        string text = next;
        next = Notice = "";
        Sending = true;
        return text;
    }

    internal void Finish(object key, string text, bool sent)
    {
        if (key != Grant) return;
        Sending = false;
        if (sent) return;
        sharedText = Together(text, Together(next, sharedText));
        next = "";
        Notice = "没收到回复，原话已放回草稿。";
    }
}

sealed partial class Desktop
{
    readonly ChatDrafts drafts = new();

    void ReflowComposer(object sender, SizeChangedEventArgs e)
    {
        if (!e.HeightChanged || !input.IsVisible) return;
        input.Dispatcher.InvokeAsync(() =>
        {
            if (inputWindow.IsVisible) Layout();
        }, DispatcherPriority.Loaded);
    }

    void ShowDraft()
    {
        // A route switch must not expose the other conversation via Ctrl+Z.
        input.IsUndoEnabled = false;
        input.Text = drafts.Text;
        input.IsUndoEnabled = true;
        input.CaretIndex = input.Text.Length;
        SetMicStatus(drafts.Sharing ? drafts.Notice : "");
    }

    void RestoreInputRoute()
    {
        drafts.Text = input.Text;
        var session = companionPanel?.Session;
        if (drafts.Grant != session?.SessionKey)
        {
            bool wasSharing = drafts.Sharing;
            if (wasSharing) CloseInput();
            drafts.Attach(session?.SessionKey, !composing && microphone == null && recognition == null && pendingRecording == null);
            if (wasSharing || drafts.Sharing) ShowDraft();
        }
        else if (drafts.Sharing && microphone == null && recognition == null)
            SetMicStatus(drafts.Notice);
    }

    void Send()
    {
        if (composing || TalkBusy || microphone != null || recognition != null || string.IsNullOrWhiteSpace(input.Text)) return;
        drafts.Text = input.Text;
        if (drafts.Sharing)
        {
            var session = companionPanel?.Session;
            if (session == null || drafts.Grant != session.SessionKey || (!session.Ready && !session.Asking))
            {
                SetMicStatus("还在连接共享，稍后再发。");
                return;
            }
            if (!drafts.CheckPicture(session.CanShareNow)) { ShowDraft(); return; }
            if (!drafts.Queue(session.CanShareNow))
            {
                SetMicStatus("这一条连同待发补充超过了 4000 字，请分开发。");
                return;
            }
            input.Clear();
            Keyboard.Focus(input);
            if (session.Asking || drafts.Sending) SetMicStatus(drafts.Notice);
            DrainFollowUp(session);
            return;
        }
        try
        {
            backend.Send(input.Text.Trim());
            input.Clear();
            drafts.Text = "";
            SetMicStatus("");
            Keyboard.Focus(input);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException)
        {
            UpdateStatus(new("failed", Error: error.Message));
        }
    }

    async void DrainFollowUp(CompanionSession session)
    {
        if (session.SessionKey is not { } key || key != drafts.Grant) return;
        while (drafts.HasNext)
        {
            drafts.Text = input.Text;
            if (!drafts.CheckPicture(session.CanShareNow))
            {
                if (drafts.Sharing) ShowDraft();
                return;
            }
            if (drafts.Sending || !session.Ready) return;
            string text = drafts.Take();
            if (drafts.Sharing && microphone == null && recognition == null) SetMicStatus("");
            bool sent = await session.Ask(text);
            if (key != drafts.Grant) return;
            drafts.Text = input.Text;
            drafts.Finish(key, text, sent);
            if (!sent && drafts.Sharing) ShowDraft();
        }
    }
}
