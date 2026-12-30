using System;
using System.Text.Json;

namespace Zhaoyue;

internal static class BehaviorChecks
{
    internal static void Run()
    {
        static void Check(bool test, string why)
        {
            if (!test) throw new InvalidOperationException("Pet behavior: " + why);
        }
        var pet = new PetBehaviorController();
        var free = new PetContext();
        var busy = free with { Busy = true };
        var locked = free with { Unavailable = true };
        var paused = free with { ScreenBlocked = true };
        foreach (var cue in Enum.GetValues<PetCue>())
        {
            Check(PetBehaviorController.Decide(cue, locked) == PetAction.Skip, "hidden");
            Check(PetBehaviorController.Decide(cue, paused) == PetAction.Skip, "pause");
            Check(PetBehaviorController.Decide(cue, busy) is PetAction.Skip or PetAction.Defer, "recording");
        }
        Check(PetBehaviorController.Decide(PetCue.ScreenLine, free) == PetAction.Bubble, "mini");
        Check(PetBehaviorController.Decide(PetCue.ScreenLine, free with {PanelVisible=true}) == PetAction.Panel, "panel only");
        Check(PetBehaviorController.Decide(PetCue.ScreenLine, free with {Reply=true}) == PetAction.Skip, "overlap");
        Check(PetBehaviorController.Decide(PetCue.Idle, free with {ActiveLine=true}) == PetAction.Skip, "idle during cue");

        var ask = new AgentCue("Pi",AgentEvent.Question,Guid.NewGuid());
        var initial = new AgentSnapshot("", [], ask) { Waiting = {ask.Id} };
        var still = new AgentSnapshot("", [], null) { Waiting = {ask.Id} };
        Check(pet.PollAgent(initial,busy,0)==null && pet.PollAgent(still,free,3000)==ask,"defer");
        Check(pet.PollAgent(still,free,3200)==null,"replay");
        pet.PollAgent(initial,busy,4000);
        Check(pet.PollAgent(still,free,16000)==null,"expired");
        pet.PollAgent(initial,busy,17000);
        Check(pet.PollAgent(new AgentSnapshot("",[],null),free,18000)==null,"answered");
        pet.PollAgent(initial,busy,19000);
        Check(pet.PollAgent(still,locked,20000)==null && pet.PollAgent(still,free,21000)==null,"lock invalidates");
        Check(PetBehaviorController.Animation(true,true,true,true,"happy","ears",true).Clip=="lift","drag");
        Check(PetBehaviorController.Animation(false,false,true,true,"happy","ears",false).Clip=="talk","voice");

        Snapshot Read(string json) => JsonSerializer.Deserialize<Snapshot>(json,JsonSerializerOptions.Web)! with {RequestId=Guid.NewGuid()};
        var reply = Read("""{"status":"completed","answer":"好","expression":{"emotion":"cheer","intensity":0.8,"gesture":"happy"}}""");
        Check(pet.TakeReply(reply,out var clip) && clip=="happy","expression");
        Check(!pet.TakeReply(reply,out _) && !pet.TakeReply(new("streaming"),out _),"one animation");
        Check(pet.TakeReply(Read("""{"status":"completed"}"""),out clip) && clip=="ears","legacy");
        Check(pet.TakeReply(Read("""{"status":"completed","expression":{"emotion":"cheer","intensity":9,"gesture":"talk"}}"""),out clip) && clip=="ears","untrusted");
        Check(pet.TakeReply(Read("""{"status":"completed","expression":{"emotion":"curious","intensity":0.6,"gesture":"lift"}}"""),out clip) && clip=="curious","reserved clip");
    }
}
