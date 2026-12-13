using System.Text.Json;
using System.Text.Json.Serialization;
using NAudio.Wave;
using Vosk;

if (args.Length is < 1 or > 2)
{
    Console.Error.WriteLine("Usage: dotnet run --project tests/VoiceComparison -- <model-directory> [samples.jsonl]");
    return 2;
}

var manifest = Path.GetFullPath(args.ElementAtOrDefault(1) ?? "tests/voice-samples/samples.jsonl");
var root = Path.GetDirectoryName(manifest)!;
var samples = File.ReadLines(manifest).Select(line =>
    JsonSerializer.Deserialize<Sample>(line, JsonSerializerOptions.Web)
    ?? throw new InvalidDataException("Null sample")).ToArray();
var files = Directory.EnumerateFiles(root, "*.wav", SearchOption.AllDirectories)
    .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'));
if (samples.Length == 0 || !files.Order().SequenceEqual(samples.Select(s => s.File).Order()))
    throw new InvalidDataException("List every WAV in the manifest exactly once.");

const int rate = 16000;
string[] numbers = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"];
var commands = numbers.Select((word, i) => (word, i))
    .ToDictionary(x => $"save to slot {x.word}", x => x.i + 1);
var restricted = commands.Keys.Append("[unk]").ToArray();
// Let the recognizer report plausible alternatives that the matcher must reject.
string[] expanded = [.. restricted, "save to slot zero", "save to slot eleven",
    "save to slot twelve", .. numbers.Select(n => $"do not save to slot {n}"),
    .. numbers.Select(n => $"load from slot {n}")];

Vosk.Vosk.SetLogLevel(-1);
using var model = new Model(args[0]);
var errors = 0;
foreach (var (mode, phrases) in new[] { ("Open", (string[]?)null), ("Restricted", restricted), ("Expanded", expanded) })
{
    using var recognizer = phrases is null ? new VoskRecognizer(model, rate)
        : new VoskRecognizer(model, rate, JsonSerializer.Serialize(phrases));
    int matched = 0, missed = 0, wrong = 0, falseTriggers = 0, rejected = 0, overLength = 0;
    foreach (var sample in samples)
    {
        if (string.IsNullOrWhiteSpace(sample.Transcript) || sample.Expected is not
            (null or { Command: "save-to-slot", Args.Slot: >= 1 and <= 10 }))
            throw new InvalidDataException($"Missing transcript or unsupported expectation in {sample.File}");

        using var wav = new WaveFileReader(Path.Combine(root, sample.File));
        if (wav.WaveFormat is not { Encoding: WaveFormatEncoding.Pcm, BitsPerSample: 16,
            SampleRate: rate, Channels: 1 } || wav.Length == 0 || wav.Length % 2 != 0)
            throw new InvalidDataException($"Expected 16 kHz mono PCM16 in {sample.File}");

        var expected = sample.Expected?.Args.Slot;
        if (wav.Length > 5 * rate * sizeof(short))
        {
            if (expected != null) throw new InvalidDataException($"Overlong command in {sample.File}");
            overLength++;
            continue;
        }

        var audio = new byte[wav.Length];
        wav.ReadExactly(audio);
        recognizer.Reset();
        recognizer.AcceptWaveform(audio, audio.Length);
        using var result = JsonDocument.Parse(recognizer.FinalResult());
        var text = result.RootElement.GetProperty("text").GetString()!;
        int? actual = commands.TryGetValue(text, out var slot) ? slot : null;
        if (expected == actual)
        {
            if (actual == null) rejected++;
            else matched++;
            continue;
        }

        if (expected == null) falseTriggers++;
        else if (actual == null) missed++;
        else wrong++;
        Console.WriteLine($"  {sample.File}  {sample.Transcript} -> [{text}]");
    }

    Console.WriteLine($"{mode} | correct {matched}, missed {missed}, wrong slot {wrong}, " +
        $"false triggers {falseTriggers}, rejected {rejected}, over 5 s {overLength}");
    if (mode == "Expanded") errors = missed + wrong + falseTriggers;
}
return errors == 0 ? 0 : 1;

record Sample(string File, string Transcript, [property: JsonRequired] Expected? Expected);
record Expected(string Command, Arguments Args);
record Arguments(int Slot);
