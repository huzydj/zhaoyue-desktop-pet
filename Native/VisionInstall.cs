using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Zhaoyue;

internal static partial class VisionSettings
{
    const string ModelsUrl = "https://modelscope.cn/models/OpenBMB/MiniCPM-V-4.7-1B-gguf/resolve/master/";
    const string RuntimeUrl = "https://github.com/ggml-org/llama.cpp/releases/download/b13572/";
    const string Cpu = "llama-b13572-bin-win-cpu-x64.zip", Cuda = "llama-b13572-bin-win-cuda-13.5-x64.zip",
        Cudart = "cudart-llama-bin-win-cuda-13.5-x64.zip";

    internal static async Task Install(string root, bool gpu, IProgress<string> status, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        var weights = Path.Combine(root, "models", "MiniCPM-V");
        Directory.CreateDirectory(weights);
        var runtime = Path.Combine(root, "runtime", gpu ? "cuda" : "cpu");
        var staging = runtime + "-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);

        async Task Fetch(string name, string hash, bool archive = false)
        {
            var path = Path.Combine(archive ? staging : weights, name);
            status.Report("校验 " + name);
            if (File.Exists(path))
            {
                await Verify(path, hash, ct);
                return;
            }
            var temp = path + ".part-" + Guid.NewGuid().ToString("N");
            try
            {
                status.Report("连接 " + name);
                using var response = await http.GetAsync((archive ? RuntimeUrl : ModelsUrl) + name, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync(ct);
                await using (var output = File.Create(temp))
                {
                    var buffer = new byte[131072];
                    long last = -1;
                    while (true)
                    {
                        int length = await input.ReadAsync(buffer, ct);
                        if (length == 0) break;
                        await output.WriteAsync(buffer.AsMemory(0, length), ct);
                        long mib = output.Position >> 20;
                        if (last != mib) status.Report($"下载 {name} · {mib} MiB");
                        last = mib;
                    }
                }
                status.Report("校验 " + name);
                await Verify(temp, hash, ct);
                File.Move(temp, path);
                if (archive)
                {
                    using var zip = ZipFile.OpenRead(path);
                    foreach (var entry in zip.Entries.Where(e => e.Name == "llama-server.exe" ||
                        e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || e.Name.StartsWith("LICENSE")))
                    {
                        ct.ThrowIfCancellationRequested();
                        entry.ExtractToFile(Path.Combine(staging, entry.Name));
                    }
                    zip.Dispose();
                    File.Delete(path);
                }
            }
            finally { File.Delete(temp); }
        }

        try
        {
            if (!File.Exists(Path.Combine(runtime, "llama-server.exe")))
            {
                if (gpu)
                {
                    await Fetch(Cuda, "d72c7e6a43940beea4623bed1bc9a9e714278561936f93760e90fa3bceb2cdf8", true);
                    await Fetch(Cudart, "c2bf4cc202bfbaaa7a0b75f5082457c3811326947bb216059b72839d844e9cba", true);
                }
                else await Fetch(Cpu, "7798987b5d45b2d48709dd3fe905983170529ee2e0838d957a99dbc8600f9529", true);
                if (!File.Exists(Path.Combine(staging, "llama-server.exe"))) throw new InvalidDataException("缺少视觉引擎。");
                Directory.Move(staging, runtime);
            }
            await Fetch(Model, "f18f594747e5317ab490cff9c06339c9cfb89acbe2f02ebc48a4e167bc23576d");
            await Fetch(Projector, "fb9cc047a3cdad5317fd8433a4aeda2d22f00f02ca4bd93b34ad84165b25a900");
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }

    internal static async Task Verify(string path, string hash, CancellationToken ct)
    {
        await using var file = File.OpenRead(path);
        var actual = await SHA256.HashDataAsync(file, ct);
        if (!Convert.ToHexString(actual).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("SHA-256 校验失败，请检查来源和文件完整性。");
    }
}
