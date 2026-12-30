using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Zhaoyue;

// Exercise the actual WPF menus, tray rebuild and first run from an empty test build.
// Uses the studio data directory and a simulated backend. No input capture or agent watcher.
internal static class StudioChecks
{
    const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
    internal static int Run()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        string settings = Path.Join(Backend.DirectoryPath,"native-settings.json");
        if (File.Exists(settings)) throw new InvalidOperationException("Run from a clean test output.");
        using var backend = new Backend(true);
        var desktop = (Desktop)Activator.CreateInstance(typeof(Desktop),Members,null,
            new object[]{backend,false,false,true},null)!;
        T Field<T>(string name) => (T)typeof(Desktop).GetField(name,Members)!.GetValue(desktop)!;
        var sprite = Field<PetView>("sprite");
        var pet = Field<Window>("pet");
        pet.Opacity = 0;
        int result = 1;
        void Check(bool ok) { if (!ok) throw new Exception("Studio check failed at " + sprite.Form); }
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await Task.Delay(140);
                Check(sprite.Form=="desk" && pet.Width==160 && sprite.FrameCount>0 && Field<object?>("agentWatch")==null);
                var popup = sprite.ContextMenu!;
                typeof(Desktop).GetMethod("PopulatePetMenu",Members)!.Invoke(desktop,new object[]{popup});
                var modes = popup.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"陪伴形态"));
                ((MenuItem)modes.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Check(sprite.Form=="game" && pet.Height==sprite.Height);
                var tray = Field<Forms.ContextMenuStrip>("menu");
                var opening = typeof(Forms.ToolStripDropDown).GetMethod("OnOpening",Members)!;
                for(int i=0;i<3;i++) opening.Invoke(tray,new object[]{new CancelEventArgs()});
                var submenu = tray.Items.OfType<Forms.ToolStripMenuItem>().Single(i=>i.Text=="陪伴形态");
                var options = submenu.DropDownItems;
                Check(((Forms.ToolStripMenuItem)options[2]).Checked);
                options[0].PerformClick();
                Check(pet.Height==160 && sprite.Form==Q01Sprite.DailyForm &&
                    (Q01Sprite.Installed ? sprite.Model!=null : PetPaths.CatInstalled ? sprite.Imported!=null : sprite.Children[0] is AnimatedPet));
                if (File.Exists(PetPaths.CatSprite))
                {
                    options.OfType<Forms.ToolStripMenuItem>().Single(i=>i.Text=="月牙猫 · PNG 对话").PerformClick();
                    Check(sprite.Form=="cat-sprite" && sprite.Png!=null);
                    opening.Invoke(tray,new object[]{new CancelEventArgs()});
                    options.OfType<Forms.ToolStripMenuItem>().Single(i=>i.Text=="PNG 对话近景").PerformClick();
                    Check(Backend.Read<Desktop.Preferences>("native-settings.json") is {Form:"cat-sprite",SpriteCloseUp:true});
                    typeof(Desktop).GetMethod("PopulatePetMenu",Members)!.Invoke(desktop,new object[]{popup});
                    var more = popup.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"更多"));
                    var faces = more.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"对话表情预览"));
                    Check(faces.Items.Count==9);
                    ((MenuItem)faces.Items[6]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Check(sprite.Png!.Current=="emo_angry_idle.png");
                    Console.WriteLine("PASS PNG avatar menu, saved crop and mood preview");
                }
                options[1].PerformClick();
                Check(sprite.Form=="desk" && pet.Width==160 && Backend.Read<Desktop.Preferences>("native-settings.json") is { Form:"desk", Rhythm:false });
                foreach (var entry in Desktop.ReadSkinMenu())
                {
                    var item = modes.Items.OfType<MenuItem>().Single(i => Equals(i.Header, entry.Name));
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Check(sprite.Form == entry.Kind);
                    var saved = Backend.Read<Desktop.Preferences>("native-settings.json")!;
                    Check((entry.Kind == "vpet" ? saved.VPetPath : saved.BongoPath) == entry.Path);
                    opening.Invoke(tray,new object[]{new CancelEventArgs()});
                    Check(submenu.DropDownItems.OfType<Forms.ToolStripMenuItem>().Single(i => i.Text == entry.Name).Checked);
                    Console.WriteLine("PASS selected " + entry.Name);
                }
                Check(Field<object?>("talkWindow")==null);
                Console.WriteLine("PASS studio first run, tray rebuild, WPF desk → game → daily → desk, preferences, no subscriptions");
                result=0;
            }
            catch(Exception error) { Console.Error.WriteLine(error); }
            finally { typeof(Desktop).GetMethod("Exit",Members)!.Invoke(desktop,null); }
        },DispatcherPriority.Loaded);
        app.Run();
        if (File.Exists(settings)) File.Delete(settings);
        return result;
    }
}
