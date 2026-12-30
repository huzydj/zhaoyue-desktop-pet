using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Zhaoyue;

internal sealed partial class LiteMemory
{
    internal void ShowManager()
    {
        var window = new Window
        {
            Title = "昭玥 · 本机记忆", Width = 800, Height = 540, MinWidth = 740, MinHeight = 400,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = Brushes.White, Foreground = PetTheme.Ink, FontSize = 14,
            FontFamily = new FontFamily("Microsoft YaHei UI")
        };
        var panel = new DockPanel { Margin = new Thickness(20) };
        window.Content = panel;
        void DockAt(UIElement item, Dock side)
        {
            DockPanel.SetDock(item, side);
            panel.Children.Add(item);
        }
        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        DockAt(toolbar, Dock.Top);
        var category = new ComboBox
        {
            ItemsSource = new[] { "长期记忆", "共享小结", "待确认 · 7 天", "历史对话" },
            Width = 154, SelectedIndex = 0, VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        toolbar.Children.Add(category);
        var search = new TextBox { Height = 36 };
        PetTheme.StyleInput(search, "搜索当前分类");
        toolbar.Children.Add(search);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockAt(footer, Dock.Bottom);
        var note = new TextBlock { Foreground = PetTheme.Muted, Margin = new Thickness(0, 12, 0, 10), TextWrapping = TextWrapping.Wrap };
        DockAt(note, Dock.Bottom);
        var list = new ListBox { Width = 285, Margin = new Thickness(0, 0, 16, 0), BorderBrush = PetTheme.Line };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        DockAt(list, Dock.Left);
        var editor = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            BorderBrush = PetTheme.Line, Foreground = PetTheme.Ink, Padding = new Thickness(12)
        };
        panel.Children.Add(editor);
        string[] kinds = ["fact", "share", "pending", "turn"];
        string Kind() => kinds[category.SelectedIndex];
        List<Entry> rows = [];
        Entry? selected = null;
        int offset = 0;
        bool adding = false;
        void Guard(Action action)
        {
            try { action(); }
            catch (IOException e) { MessageBox.Show(window, e.Message, window.Title); }
            catch (ObjectDisposedException) { window.Close(); }
        }
        Button ActionButton(string text, bool primary = false)
        {
            var button = new Button { Content = text, Margin = new Thickness(4), Padding = new Thickness(14, 7, 14, 7) };
            PetTheme.StyleButton(button, primary);

            footer.Children.Add(button);
            return button;
        }
        var previous = ActionButton("上一页");
        var next = ActionButton("下一页");
        var add = ActionButton("新增记忆");
        var toggle = ActionButton("锁定");
        var delete = ActionButton("删除");
        var save = ActionButton("保存", true);
        previous.Click += (_, _) => Guard(() => { offset -= 100; Reload(); });
        next.Click += (_, _) => Guard(() => { offset += 100; Reload(); });
        add.Click += (_, _) => Guard(() =>
        {
            list.SelectedIndex = -1;
            adding = true;
            Render();
            editor.Focus();
        });
        toggle.Click += (_, _) => Guard(() =>
        {
            if (selected is { } row) { SetLocked(row.Id, !row.Locked); Reload(row.Id); }
        });
        delete.Click += (_, _) => Guard(() =>
        {
            if (selected is not { } row) return;
            if (MessageBox.Show(window, row.Kind == "pending" ? "放弃这段共享小结？放弃后无法恢复。" : "确认永久删除这条记忆？",
                window.Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            Delete(row.Id);
            Reload();
        });
        save.Click += (_, _) => Guard(() =>
        {
            if (adding)
            {
                AddFact(editor.Text);
                search.Clear();
                offset = 0;
            }
            else if (selected is { } row)
            {
                if (row.Kind == "pending")
                {
                    if (!Accept(row.Id)) MessageBox.Show(window, "这条小结已过期或已被处理。", window.Title);
                }
                else Edit(row.Id, editor.Text);
            }
            Reload(adding ? null : selected?.Id);
        });

        void Render()
        {
            selected = list.SelectedIndex < 0 ? null : rows[list.SelectedIndex];
            bool pending = Kind() == "pending", turns = Kind() == "turn", locked = selected?.Locked == true;
            add.Visibility = Kind() == "fact" ? Visibility.Visible : Visibility.Collapsed;
            toggle.Visibility = pending || turns ? Visibility.Collapsed : Visibility.Visible;
            toggle.Content = locked ? "解锁" : "锁定";
            toggle.IsEnabled = selected != null;
            save.Visibility = delete.Visibility = turns ? Visibility.Collapsed : Visibility.Visible;
            save.Content = pending ? "接受并记下" : "保存";
            delete.Content = pending ? "放弃" : "删除";
            delete.IsEnabled = selected != null && !locked;
            editor.IsReadOnly = turns || locked || pending || (selected == null && !adding);
            editor.Text = selected == null ? "" : turns ? $"你\n{selected.Body}\n\n回应\n{selected.Answer}" : selected.Body;
            save.IsEnabled = !locked && !string.IsNullOrWhiteSpace(editor.Text);
            note.Text = Kind() switch
            {
                "turn" => "对话记录只读。可在轻量设置中清空本机记忆。",
                "pending" => "待确认的小结不会用于聊天。接受后移入共享小结，过期自动删除。",
                _ => "锁定的记忆优先召回，解锁后才能编辑或删除。清空本机记忆会同时清除锁定项。"
            };
        }
        void Reload(long? id = null)
        {
            adding = false;
            list.Items.Clear();
            rows = ListEntries(Kind(), search.Text.Trim(), offset);
            if (rows.Count == 0 && offset > 0) { offset -= 100; Reload(); return; }
            foreach (var row in rows)
            {
                var date = DateTimeOffset.FromUnixTimeSeconds(row.Expires > 0 ? row.Expires : row.Created).LocalDateTime;
                var label = $"{date:yyyy-MM-dd HH:mm}" + (row.Expires > 0 ? " 到期" : row.Locked ? " · 已锁定" : "");
                var preview = Clip(row.Body, 40).Replace('\r', ' ').Replace('\n', ' ');
                list.Items.Add(new TextBlock { Text = label + "\n" + preview, TextTrimming = TextTrimming.CharacterEllipsis,
                    Width = 232, Padding = new Thickness(6), Foreground = PetTheme.Ink });
            }
            previous.IsEnabled = offset > 0;
            next.IsEnabled = rows.Count == 100 && ListEntries(Kind(), search.Text.Trim(), offset + 100).Count != 0;
            list.SelectedIndex = rows.Count == 0 ? -1 : Math.Max(0, rows.FindIndex(r => r.Id == id));
            Render();
        }
        list.SelectionChanged += (_, _) => { adding = false; Render(); };
        category.SelectionChanged += (_, _) => Guard(() => { offset = 0; search.Clear(); Reload(); });
        search.TextChanged += (_, _) => Guard(() => { offset = 0; Reload(); });
        editor.TextChanged += (_, _) => save.IsEnabled = selected?.Locked != true && !string.IsNullOrWhiteSpace(editor.Text);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += (_, _) =>
        {
            if (Kind() == "pending" && rows.Exists(e => e.Expires <= Now)) Guard(() => Reload());
        };
        window.Closed += (_, _) => timer.Stop();
        Reload();
        timer.Start();
        window.ShowDialog();
    }
}
