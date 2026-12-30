using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Zhaoyue;

// Opt-in companion for the isolated gateway fixture. No caller-supplied paths,
// host names, messages, saved client profile or audio device.
internal static class BridgePairChecks
{
    sealed record Trial(int Port, string Credential, Guid Proof, Guid? Replay);
    const string Prompt = "桌宠客户端校验";
    const string ProofText = "【语气：害羞】桌宠表情就绪。";
    const string Reply = "【语气：害羞】桌宠客户端读到蓝莓气泡。";
    const string Queue = "native-outbox.json";

    internal static async Task<int> Run()
    {
        try
        {
            if (!OperatingSystem.IsWindows() || !Console.IsInputRedirected || !Console.IsOutputRedirected) return 1;
            var trial = JsonSerializer.Deserialize<Trial>(Console.ReadLine() ?? "");
            if (trial is null || trial.Port is not (39182 or 39192) || trial.Proof == Guid.Empty ||
                trial.Replay == Guid.Empty || trial.Credential is not { Length: > 0 and <= 16384 }) return 1;
            var folder = Directory.CreateTempSubdirectory("pet-bridge-");
            Guid result;
            try
            {
                // Backend resolves its static data path on first use. Verify it before any client I/O.
                AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", folder.FullName + Path.DirectorySeparatorChar);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                result = await Verify(folder.FullName, trial, deadline.Token);
            }
            finally { folder.Delete(true); }
            Console.WriteLine($"PASS --bridge-pair {result:D}");
            return 0;
        }
        catch (Exception error)
        {
            // Server errors and deserialization exceptions can contain sensitive input.
            Console.Error.WriteLine("FAIL --bridge-pair " + error.GetType().Name);
            return 1;
        }
    }

    static async Task VerifyStream(Backend backend, Guid id, string expected, CancellationToken token)
    {
        int finals = 0;
        await backend.StreamReply(id, false, update =>
        {
            if (update.Expression == null) return;
            if (update.Status != "streaming" || update.Answer != expected ||
                AvatarFace.Read(update.Expression) != new AvatarFace("shy", .5)) throw new InvalidDataException();
            finals++;
        }, null, token);
        if (finals != 1) throw new InvalidDataException();
    }

    static async Task<Guid> Verify(string root, Trial trial, CancellationToken token)
    {
        string data = Path.Combine(root, "private", "data");
        if (Backend.DirectoryPath != data || Path.Exists(data) || root.StartsWith(@"\\")) throw new IOException();
        Directory.CreateDirectory(data);
        string? file = null;
        if (trial.Port == 39182)
        {
            if (!trial.Credential.StartsWith("dpapi:v1:", StringComparison.Ordinal)) throw new InvalidDataException();
            file = Path.Combine(data, "desktop-pet.token");
            File.WriteAllText(file, trial.Credential);
        }
        var connection = new Connection("loopback", null, null, trial.Port, 0, file == null ? trial.Credential : null, file);
        _ = LocalBridge.Token(connection);
        Backend.Save("connection.json", connection);
        // Only reconstruct the known synthetic job, never import a user's outbox.
        if (trial.Replay is Guid prior) Backend.Save(Queue, new[] { new Job(prior, Prompt) });
        using var backend = new Backend(false);
        File.Delete(Path.Combine(data, "connection.json"));
        if (file != null) File.Delete(file);
        if (backend.Mock || backend.IsLite) throw new InvalidOperationException();

        // Prove the fixture's completed request is on this bridge before sending anything.
        await VerifyStream(backend, trial.Proof, ProofText, token);
        var complete = new TaskCompletionSource<Snapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.Changed += value =>
        {
            if (value.Status is "completed" or "failed") complete.TrySetResult(value);
        };
        Guid? id = trial.Replay;
        if (id is Guid replay)
        {
            await VerifyStream(backend, replay, Reply, token);
            await backend.Run().WaitAsync(token);
        }
        else
        {
            backend.FollowReply = async (request, _) =>
            {
                try { await VerifyStream(backend, request, Reply, token); }
                catch (Exception error) { complete.TrySetException(error); }
            };
            backend.Changed += value =>
            {
                if (value.Status == "queued" && id == null && Backend.Read<Job[]>(Queue) is [{ Text: Prompt } job])
                    id = job.Id;
            };
            backend.Send(Prompt);
        }
        var receipt = await complete.Task.WaitAsync(token);
        if (id == null || receipt.RequestId != id || receipt.Status != "completed" || receipt.Answer != Reply ||
            AvatarFace.Read(receipt.Expression) != new AvatarFace("shy", .5) || Backend.Read<Job[]>(Queue) is not { Length: 0 })
            throw new InvalidDataException();
        return id.Value;
    }
}
