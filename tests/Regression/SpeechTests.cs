using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using VoiceControl;
using Xunit;

namespace Regression;

public class SpeechTests : IsolatedTest
{
    sealed class Download(byte[] data, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(data) });
        }
    }

    sealed class Report(Action<double> report) : IProgress<double>
    {
        void IProgress<double>.Report(double value) => report(value);
    }

    static SpeechModel Model(byte[] data, bool zipped = false) => new(zipped ? "vosk-test" : "test.bin",
        "test", "", "https://example.invalid/test", Convert.ToHexString(SHA256.HashData(data)));

    static byte[] Zip(string entry)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        using (var stream = zip.CreateEntry(entry).Open()) stream.WriteByte(42);
        return buffer.ToArray();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InstallChecksHashesAndSkipsExistingModels(bool zipped)
    {
        byte[] bytes = zipped ? Zip("vosk-test/am/final.mdl") : new byte[200000];
        var model = Model(bytes, zipped);
        var handler = new Download(bytes);
        using var client = new HttpClient(handler);
        List<double> samples = [];
        await model.Install(client, new Report(samples.Add), default);
        await model.Install(client, new Report(_ => throw new Exception("Cache miss")), default);
        Assert.True(model.Installed);
        Assert.Equal(1, handler.Requests);
        Assert.Equal(1d, samples.Last());
        Assert.Equal(samples.Order(), samples);
        if (!zipped) Assert.Equal(bytes, File.ReadAllBytes(model.Location));
        else Assert.Equal(42, File.ReadAllBytes(Path.Combine(model.Location, "am", "final.mdl")).Single());
        Assert.Single(Directory.GetFileSystemEntries(Path.Combine(Home, "models")));
    }

    [Theory]
    [InlineData("checksum", typeof(InvalidDataException))]
    [InlineData("http", typeof(HttpRequestException))]
    [InlineData("corrupt", typeof(InvalidDataException))]
    [InlineData("incomplete", typeof(InvalidDataException))]
    [InlineData("traversal", typeof(IOException))]
    [InlineData("cancel", typeof(OperationCanceledException))]
    public async Task FailedDownloadsLeaveNoModelOrStagingData(string mode, Type exception)
    {
        var bytes = mode switch
        {
            "incomplete" => Zip("vosk-test/readme.txt"),
            "traversal" => Zip("../outside"),
            _ => new byte[200000]
        };
        var model = Model(bytes, mode is "corrupt" or "incomplete" or "traversal");
        if (mode == "checksum") bytes[0]++;
        using var client = new HttpClient(new Download(bytes, mode == "http" ? HttpStatusCode.NotFound : HttpStatusCode.OK));
        using var cancel = new CancellationTokenSource();
        var error = await Record.ExceptionAsync(() => model.Install(client,
            new Report(_ => { if (mode == "cancel") cancel.Cancel(); }), cancel.Token));
        Assert.IsAssignableFrom(exception, error);
        Assert.False(model.Installed);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(Home, "models")));
    }

    sealed class Decoder : IDecoder
    {
        public int Calls;
        public int FailureAt;
        public Task<string> Decode(float[] samples, CancellationToken token)
        {
            Assert.NotEmpty(samples);
            if (++Calls == FailureAt) throw new InvalidDataException("Decoder stopped");
            return Task.FromResult(Calls % 2 == 0 ? "save to slot five" : "save to slot four");
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EachBenchmarkUsesOneWarmupThenTenCompleteBatches(bool gpu)
    {
        await using var decoder = new Decoder();
        List<int> progress = [];
        var result = await Benchmark.Measure(decoder, new CommandSet([Settings.SlotExample()]), gpu, progress.Add);
        Assert.Equal(Enumerable.Range(1, 10), progress);
        Assert.Equal(21, decoder.Calls);
        Assert.Equal(20, result.Count);
        Assert.Equal(10, result.Correct);
        Assert.Equal(gpu, result.Gpu);
        Assert.True(result.Milliseconds > 0 && result.RamMiB > 0 && double.IsFinite(result.CpuPercent));
        var settings = Settings.Defaults();
        settings.ScriptDirectory = Path.Combine(Home, "Scripts");
        var model = SpeechModel.Catalog.Last();
        string key = Benchmark.ResultKey(model, gpu);
        Assert.NotEqual(model.Id + (gpu ? "/gpu" : "/cpu"), key);
        Assert.NotEqual(Benchmark.ResultKey(model, !gpu), key);
        Assert.NotEqual(Benchmark.ResultKey(SpeechModel.Catalog.First(), gpu), key);
        settings.Benchmarks[key] = result;
        settings.Files.Initialize(settings);
        Assert.Equal(result, Settings.Load().Benchmarks[key]);
    }

    [Fact]
    public async Task BenchmarkFailuresStopAtLastCompletedPass()
    {
        await using var decoder = new Decoder { FailureAt = 5 };
        List<int> progress = [];
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Benchmark.Measure(decoder, new CommandSet([Settings.SlotExample()]), false, progress.Add));
        Assert.Equal(new[] { 1 }, progress);
        await Assert.ThrowsAsync<NotSupportedException>(() => Benchmark.Measure(SpeechModel.Catalog[0], Home, true));
    }
}
