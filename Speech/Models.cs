using System.IO.Compression;
using System.Security.Cryptography;

namespace VoiceControl;

public sealed record SpeechModel(string Id, string Title, string Detail, string Url, string Sha256)
{
    public bool IsVosk => Id.StartsWith("vosk-");
    public string Location => Path.Combine(Settings.Home, "models", Id);
    public bool Installed => IsVosk ? File.Exists(Path.Combine(Location, "am", "final.mdl")) : File.Exists(Location);
    public static SpeechModel Recommended => Catalog[0];
    public static bool AnyInstalled => Catalog.Any(model => model.Installed);

    const string VoskUrl = "https://alphacephei.com/vosk/models/";
    const string WhisperUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-";
    public static readonly SpeechModel[] Catalog = [
        new("vosk-model-small-en-us-0.15", "Vosk Small", "40 MB  ·  English   /   Recommended for games",
            VoskUrl + "vosk-model-small-en-us-0.15.zip", "30F26242C4EB449F948E42CB302DD7A686CB29A3423A8367F99FF41780942498"),
        new("vosk-model-en-us-0.22-lgraph", "Vosk LGraph", "128 MB  ·  English   /   Larger command model",
            VoskUrl + "vosk-model-en-us-0.22-lgraph.zip", "D9838B4AAA82A75C4A17F5ACA300EACA129AAAB2A7CBF951BAFBB500EB9C4334"),
        new("tiny.en.bin", "Whisper Tiny", "78 MB  ·  English   /   Compact transcription",
            WhisperUrl + "tiny.en.bin?download=true", "921E4CF8686FDD993DCD081A5DA5B6C365BFDE1162E72B08D75AC75289920B1F"),
        new("base.en.bin", "Whisper Base", "148 MB  ·  English   /   More CPU per phrase",
            WhisperUrl + "base.en.bin?download=true", "A03779C86DF3323075F5E796CB2CE5029F00EC8869EEE3FDFB897AFE36C6D002")
    ];

    public async Task Install(IProgress<double> progress, CancellationToken token)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        await Install(client, progress, token);
    }

    internal async Task Install(HttpClient client, IProgress<double> progress, CancellationToken token)
    {
        if (Installed) return;
        var staging = Directory.CreateDirectory(Location + "." + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(staging.FullName, "download");
        try
        {
            using var response = await client.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(token);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = File.Create(file))
            {
                var buffer = new byte[81920];
                int n;
                while ((n = await input.ReadAsync(buffer, token)) > 0)
                {
                    hash.AppendData(buffer, 0, n);
                    await output.WriteAsync(buffer.AsMemory(0, n), token);
                    if (response.Content.Headers.ContentLength is > 0 and long total)
                        progress.Report((double)output.Position / total);
                }
            }
            if (Convert.ToHexString(hash.GetHashAndReset()) != Sha256)
                throw new InvalidDataException("Model checksum failed. Please retry the download.");
            token.ThrowIfCancellationRequested();
            if (IsVosk)
            {
                await Task.Run(() => ZipFile.ExtractToDirectory(file, staging.FullName), token);
                token.ThrowIfCancellationRequested();
                var extracted = Path.Combine(staging.FullName, Id);
                if (!File.Exists(Path.Combine(extracted, "am", "final.mdl")))
                    throw new InvalidDataException("Missing Vosk acoustic model.");
                Directory.Move(extracted, Location);
            }
            else File.Move(file, Location);
        }
        finally { staging.Delete(true); }
    }
}
