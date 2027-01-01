using System.Formats.Tar;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using ICSharpCode.SharpZipLib.BZip2;
namespace Hyperglide.Voice.Tests;

public sealed class ModelTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "hyperglide-models-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    private static byte[] Bytes(int count, int seed) { var b = new byte[count]; new Random(seed).NextBytes(b); for (int i = 0; i < count; i += 3) b[i] = 7; return b; }

    private static (VoiceModelSpec Spec, byte[] Archive) Make(params (string Name, byte[] Data)[] entries)
    {
        using var packed = new MemoryStream();
        using (var bz = new BZip2OutputStream(packed) { IsStreamOwner = false })
        using (var tar = new TarWriter(bz))
            foreach (var (name, data) in entries) tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(data) });
        var archive = packed.ToArray();
        return (new(VoiceAccuracy.ParakeetV3, "Test", "test-model", new("https://example.test/m.tar.bz2"), new("m.tar.bz2", archive.Length, Hash(archive)),
            [.. entries.Where(e => !e.Name.Contains("..") && !e.Name.EndsWith("extra")).Select(e => new ModelFile(e.Name.Split('/')[^1], e.Data.Length, Hash(e.Data)))], "", ""), archive);
    }

    /// <summary>Serves bytes, with ranges, and breaks off when told to.</summary>
    private sealed class Server(byte[] all) : HttpMessageHandler
    {
        public readonly List<long> From = [];
        public readonly List<Uri> Asked = [];
        public Dictionary<string, byte[]>? Files;
        public Queue<int> BreakAfter = new();
        public bool IgnoresRanges, Resets;
        public HttpStatusCode? Refuses;
        public TaskCompletionSource? Gate;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            long from = IgnoresRanges ? 0 : request.Headers.Range?.Ranges.First().From ?? 0;
            From.Add(from);
            Asked.Add(request.RequestUri!);
            var data = Files?[request.RequestUri!.Segments[^1]] ?? all;
            if (Refuses is { } code) return new(code);
            if (Gate is not null) await Gate.Task.WaitAsync(cancel);
            if (from >= data.Length && from > 0) return new(HttpStatusCode.RequestedRangeNotSatisfiable) { Content = new ByteArrayContent([]) { Headers = { ContentRange = new(data.Length) } } };
            int length = (int)(data.Length - from);
            if (BreakAfter.TryDequeue(out int n)) length = Math.Min(length, n);
            var response = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new StreamContent(Resets && from + length < data.Length ? new ResetStream(data, (int)from, length) : new MemoryStream(data, (int)from, length)) };
            response.Content.Headers.ContentLength = data.Length - from; // Also when it breaks off.
            if (from > 0) response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, data.Length - 1, data.Length);
            return response;
        }
    }
    /// <summary>Ends as a socket does when the other side resets the connection.</summary>
    private sealed class ResetStream(byte[] data, int from, int length) : MemoryStream(data, from, length)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default) =>
            await base.ReadAsync(buffer, cancel) is > 0 and var read ? read : throw new IOException("reset", new System.Net.Sockets.SocketException(10054));
    }
    private ModelInstaller Installer(Server server) => new(root, server) { RetryDelay = TimeSpan.Zero };

    [Fact]
    public async Task AnArchiveOfSeveralBlocksIsDownloadedCheckedAndUnpacked()
    {
        var big = Bytes(3_000_000, 1);
        var (spec, archive) = Make(("folder/encoder.bin", big), ("folder/tokens.txt", Bytes(100, 2)), ("folder/extra", Bytes(50, 3)));
        var installer = Installer(new(archive));
        var progress = new List<double>();
        await installer.InstallAsync(spec, progress.Add, () => { }, default);
        Assert.True(installer.IsInstalled(spec));
        Assert.Equal(big, File.ReadAllBytes(Path.Combine(root, "test-model", "encoder.bin")));
        Assert.False(File.Exists(Path.Combine(root, "test-model", "extra")));
        Assert.Equal(1, progress[^1]);
        Assert.Equal([Path.Combine(root, "test-model")], Directory.GetFileSystemEntries(root));
        installer.Delete(spec);
        Assert.False(installer.IsInstalled(spec));
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public async Task ABrokenDownloadGoesOnWhereItStopped()
    {
        var (spec, archive) = Make(("a", Bytes(200_000, 1)));
        var server = new Server(archive) { BreakAfter = new([1000, 5000]) };
        await Installer(server).InstallAsync(spec, _ => { }, () => { }, default);
        Assert.Equal([0, 1000, 6000], server.From);
        var second = new Server(archive) { BreakAfter = new([1000]), IgnoresRanges = true };
        Directory.Delete(root, true);
        await Installer(second).InstallAsync(spec, _ => { }, () => { }, default);
        Assert.True(Installer(second).IsInstalled(spec));
    }

    [Fact]
    public async Task AResetConnectionIsNotADiskError()
    {
        var (spec, archive) = Make(("a", Bytes(200_000, 1)));
        var server = new Server(archive) { BreakAfter = new([1000, 5000]), Resets = true };
        await Installer(server).InstallAsync(spec, _ => { }, () => { }, default);
        Assert.Equal([0, 1000, 6000], server.From);
        Assert.True(Installer(server).IsInstalled(spec));
    }

    [Fact]
    public async Task ACancelledDownloadKeepsWhatItHas()
    {
        var (spec, archive) = Make(("a", Bytes(200_000, 1)));
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "m.tar.bz2.part"), archive[..5000]);
        var server = new Server(archive) { Gate = new() };
        using var cancel = new CancellationTokenSource();
        var install = Installer(server).InstallAsync(spec, _ => { }, () => { }, cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => install);
        Assert.Equal(5000, new FileInfo(Path.Combine(root, "m.tar.bz2.part")).Length);
        server.Gate.SetResult();
        await Installer(server).InstallAsync(spec, _ => { }, () => { }, default);
        Assert.Equal(5000, server.From[^1]);
    }

    [Fact]
    public async Task ADamagedDownloadIsRemovedAndNothingInstalled()
    {
        var (spec, archive) = Make(("a", Bytes(200_000, 1)));
        archive[3000] ^= 1;
        var e = await Assert.ThrowsAsync<VoiceModelException>(() => Installer(new(archive)).InstallAsync(spec, _ => { }, () => { }, default));
        Assert.Equal(ModelProblem.Checksum, e.Problem);
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public async Task AFileThatIsNotTheOnePinnedIsRefused()
    {
        var (spec, archive) = Make(("a", Bytes(1000, 1)));
        spec = spec with { Files = [spec.Files[0] with { Sha256 = Hash([1]) }] };
        await Assert.ThrowsAsync<VoiceModelException>(() => Installer(new(archive)).InstallAsync(spec, _ => { }, () => { }, default));
        Assert.False(Directory.Exists(Path.Combine(root, "test-model")));
    }

    [Fact]
    public async Task NoEntryOfAnArchiveCanLeaveTheFolder()
    {
        var (spec, archive) = Make(("../../evil.txt", Bytes(10, 1)), ("C:/evil.txt/../../evil2.txt", Bytes(10, 4)), ("ok/a", Bytes(1000, 2)));
        await Installer(new(archive)).InstallAsync(spec, _ => { }, () => { }, default);
        Assert.Equal([".complete", "a"], Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(Path.GetFileName).Order());
        Assert.False(File.Exists(Path.Combine(root, "..", "evil.txt")));
    }

    [Fact]
    public async Task FailuresSayWhatWentWrong()
    {
        var (spec, archive) = Make(("a", Bytes(1000, 1)));
        var server = new Server(archive) { Refuses = HttpStatusCode.NotFound };
        Assert.Equal(ModelProblem.Server, (await Assert.ThrowsAsync<VoiceModelException>(() => Installer(server).InstallAsync(spec, _ => { }, () => { }, default))).Problem);
        Assert.Equal(5, server.From.Count);
        spec = spec with { Archive = spec.Archive! with { Size = long.MaxValue / 4 } };
        Assert.Equal(ModelProblem.DiskSpace, (await Assert.ThrowsAsync<VoiceModelException>(() => Installer(server).InstallAsync(spec, _ => { }, () => { }, default))).Problem);
    }

    private static (VoiceModelSpec Spec, Dictionary<string, byte[]> Data) MakeFolder(string folder, params (string Name, byte[] Data)[] files) =>
        (new(null, "Test", folder, new($"https://example.test/{folder}/resolve/abc/"), null, [.. files.Select(f => new ModelFile(f.Name, f.Data.Length, Hash(f.Data)))], "", ""), files.ToDictionary(f => f.Name, f => f.Data));

    [Fact]
    public async Task AModelOfSeveralFilesIsFetchedFileByFileAndGoesOnWhereItStopped()
    {
        var (spec, data) = MakeFolder("folder-model", ("encoder.onnx", Bytes(200_000, 1)), ("tokens.txt", Bytes(100, 2)));
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "folder-model.encoder.onnx.part"), data["encoder.onnx"][..5000]);
        File.WriteAllBytes(Path.Combine(root, "folder-model.tar.bz2.part"), Bytes(300, 3)); // Left by a version that fetched an archive.
        var server = new Server([]) { Files = data, BreakAfter = new([1000]) };
        var progress = new List<double>();
        await Installer(server).InstallAsync(spec, progress.Add, () => { }, default);
        Assert.Equal([5000, 6000, 0], server.From);
        Assert.Equal(["/folder-model/resolve/abc/encoder.onnx", "/folder-model/resolve/abc/encoder.onnx", "/folder-model/resolve/abc/tokens.txt"], server.Asked.Select(u => u.AbsolutePath));
        Assert.Equal(progress.Order(), progress);
        Assert.Equal(1, progress[^1]);
        Assert.True(Installer(server).IsInstalled(spec));
        Assert.All(data, f => Assert.Equal(f.Value, File.ReadAllBytes(Path.Combine(root, "folder-model", f.Key))));
        Assert.Equal([Path.Combine(root, "folder-model")], Directory.GetFileSystemEntries(root));
    }

    [Theory]
    [InlineData(150_000, 0), InlineData(250_000, 0)] // Replaced by a smaller or a bigger one.
    [InlineData(150_000, 150_000), InlineData(150_000, 5000)] // And with a part of it already here, as 0.24.5 left it.
    public async Task AFileReplacedOnTheServerIsSaidAtOnce(int size, int have)
    {
        var (spec, data) = MakeFolder("folder-model", ("encoder.onnx", Bytes(200_000, 1)), ("tokens.txt", Bytes(100, 2)));
        data["encoder.onnx"] = Bytes(size, 5);
        Directory.CreateDirectory(root);
        if (have > 0) File.WriteAllBytes(Path.Combine(root, "folder-model.encoder.onnx.part"), data["encoder.onnx"][..have]);
        var server = new Server([]) { Files = data };
        var e = await Assert.ThrowsAsync<VoiceModelException>(() => Installer(server).InstallAsync(spec, _ => { }, () => { }, default));
        Assert.Equal(ModelProblem.Changed, e.Problem);
        Assert.Single(server.From);
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public async Task AHalfInstalledFolderDoesNotCount()
    {
        var (spec, archive) = Make(("a", Bytes(1000, 1)), ("b", Bytes(1000, 2)));
        var installer = Installer(new(archive));
        await installer.InstallAsync(spec, _ => { }, () => { }, default);
        File.Delete(Path.Combine(root, "test-model", "b"));
        Assert.False(installer.IsInstalled(spec));
        await installer.InstallAsync(spec, _ => { }, () => { }, default);
        Assert.True(installer.IsInstalled(spec));
    }

    // ---- The store

    [Fact]
    public void OneModelIsLoadedAtATime() => Ui.Run(async () =>
    {
        var settings = new AppSettings(null) { VoiceAccuracy = VoiceAccuracy.ParakeetV3, VoiceLocale = "pl-PL" };
        var engines = new List<FakeEngine>();
        using var store = new VoiceModelStore(settings, new() { Root = root, IsInstalled = _ => true, Loader = (m, _) =>
        {
            Assert.All(engines, e => Assert.True(e.IsDisposed));
            engines.Add(new(_ => Task.FromResult(m.ToString())));
            return Task.FromResult<IVoiceEngine>(engines[^1]);
        } });
        var phases = new List<VoiceModelPhase>();
        store.Changed += () => phases.Add(store.State(settings.VoiceAccuracy).Phase);
        store.Prepare();
        store.Prepare();
        await Ui.Settle();
        Assert.Single(engines);
        Assert.Equal([VoiceModelPhase.Preparing, VoiceModelPhase.Ready], phases);
        var loud = Rig.Tone(1, 1);
        Assert.Equal(new Core.ModelTranscript.Text("ParakeetV3"), await store.TranscribeAsync(loud, "pl-PL", TimeSpan.FromSeconds(5)));
        settings.VoiceAccuracy = VoiceAccuracy.WhisperTurbo;
        await Ui.Settle();
        Assert.Equal(2, engines.Count);
        Assert.True(store.IsLoaded(VoiceAccuracy.WhisperTurbo));
        Assert.Equal(VoiceModelPhase.Ready, store.State(VoiceAccuracy.ParakeetV3).Phase);
        Assert.Equal(new Core.ModelTranscript.Text("WhisperTurbo"), await store.TranscribeAsync(loud, "pl-PL", TimeSpan.FromSeconds(5)));
    });

    [Fact]
    public void PreparingNeverDownloadsAndADownloadLoadsTheSelectedModel() => Ui.Run(async () =>
    {
        var settings = new AppSettings(null) { VoiceAccuracy = VoiceAccuracy.WhisperTurbo };
        var server = new Server([]) { Refuses = HttpStatusCode.NotFound };
        using var store = new VoiceModelStore(settings, new() { Root = root, Http = server, Loader = (_, _) => throw new InvalidOperationException() });
        store.Prepare();
        await Ui.Settle();
        Assert.Empty(server.From);
        Assert.Equal(VoiceModelPhase.NotInstalled, store.State(VoiceAccuracy.WhisperTurbo).Phase);

        server.Gate = new();
        server.Refuses = null;
        var download = store.DownloadAsync(VoiceAccuracy.WhisperTurbo);
        Assert.Equal(VoiceModelPhase.Downloading, store.State(VoiceAccuracy.WhisperTurbo).Phase);
        store.CancelDownload(VoiceAccuracy.WhisperTurbo);
        await download;
        Assert.Equal(VoiceModelPhase.NotInstalled, store.State(VoiceAccuracy.WhisperTurbo).Phase);
    });

    [Fact]
    public void AModelThatFailsToLoadSaysSoAndIsTriedAgain() => Ui.Run(async () =>
    {
        var settings = new AppSettings(null);
        int tries = 0;
        using var store = new VoiceModelStore(settings, new() { Root = root, IsInstalled = _ => true, Loader = (_, _) => ++tries == 1 ? throw new InvalidDataException() : Task.FromResult<IVoiceEngine>(new FakeEngine(_ => Task.FromResult("x"))) });
        Assert.False(await store.LoadAsync(settings.VoiceAccuracy));
        Assert.Equal(new VoiceModelState(VoiceModelPhase.Failed, 0, L10n.Tr("voice.model.failed.generic")), store.State(settings.VoiceAccuracy));
        Assert.True(await store.LoadAsync(settings.VoiceAccuracy));
        Assert.Equal(VoiceModelPhase.Ready, store.State(settings.VoiceAccuracy).Phase);
    });

    [Fact]
    public void ASlowDecodeTimesOutAndTheNextOneWaitsForIt() => Ui.Run(async () =>
    {
        var clock = new Clock();
        var settings = new AppSettings(null) { VoiceLocale = "pl-PL" };
        var first = new TaskCompletionSource<string>();
        int calls = 0;
        using var store = new VoiceModelStore(settings, new() { Root = root, IsInstalled = _ => true, Delay = (t, _) => clock.Sleep(t.TotalSeconds), Loader = (_, _) => Task.FromResult<IVoiceEngine>(new FakeEngine(_ => ++calls == 1 ? first.Task : Task.FromResult("dwa"))) });
        await store.LoadAsync(settings.VoiceAccuracy);
        var a = store.TranscribeAsync(Rig.Tone(1, 1), "pl", TimeSpan.FromSeconds(1));
        Assert.Null(await store.TryDecodeLiveAsync(Rig.Tone(1, 1), "pl")); // Live words never wait.
        clock.MoveTo(clock.Now + 1);
        Assert.IsType<Core.ModelTranscript.TimedOut>(await a);
        var b = store.TranscribeAsync(Rig.Tone(1, 1), "pl", TimeSpan.FromSeconds(1));
        await Ui.Settle();
        Assert.Equal(1, calls);
        first.SetResult("jeden");
        Assert.Equal(new Core.ModelTranscript.Text("dwa"), await b);
    });

    [Fact]
    public void ALonePolishWordHeardAsCyrillicIsWrittenInLatinLetters() => Ui.Run(async () =>
    {
        using var store = new VoiceModelStore(new AppSettings(null), new() { Root = root, IsInstalled = _ => true, Loader = (_, _) => Task.FromResult<IVoiceEngine>(new FakeEngine(_ => Task.FromResult("Так."))) });
        Assert.Equal(new Core.ModelTranscript.Text("Tak."), await store.TranscribeAsync(Rig.Tone(1, 1), "pl", TimeSpan.FromSeconds(5)));
        Assert.Equal(new Core.ModelTranscript.Text("Так."), await store.TranscribeAsync(Rig.Tone(1, 1), "uk", TimeSpan.FromSeconds(5)));
    });

    [Theory]
    [InlineData("Dziękuję za oglądanie.", 0.2, ""), InlineData("Dziękuję za oglądanie.", 1.2, "Dziękuję za oglądanie.")]
    [InlineData("Thank you.", 0.1, ""), InlineData("Thank you.", 0.5, "Thank you."), InlineData("Tak.", 0.15, "Tak."), InlineData("Stop", 0.1, "Stop")]
    [InlineData("Pokaż notatki. Napisy stworzone przez społeczność Amara.org", 1.5, "Pokaż notatki.")]
    [InlineData("[Muzyka]", 3, ""), InlineData("♪ ♪", 3, ""), InlineData("Otwórz plik (kaszel) teraz", 2, "Otwórz plik teraz")]
    [InlineData("Hmm.", 0.2, ""), InlineData("Pokaż napisy przez godzinę", 2, "Pokaż napisy przez godzinę")]
    public void WhatModelsMakeUpIsDropped(string text, double voiced, string expected) => Assert.Equal(expected, HallucinationGuard.Clean(text, voiced));

    [Fact]
    public void OnlyALoneWordLosesTheLongQuietBeforeIt()
    {
        var word = Rig.Tone(1, 0.4);
        float[] late = [.. new float[32_000], .. word, .. new float[4800]];
        Assert.Equal(late[24_000..], ParakeetEngine.WithoutLongLead(late));
        float[] prompt = [.. new float[4800], .. word];
        Assert.Same(prompt, ParakeetEngine.WithoutLongLead(prompt));
        float[] sentence = [.. new float[32_000], .. Rig.Tone(1, 3)];
        Assert.Same(sentence, ParakeetEngine.WithoutLongLead(sentence));
        var quiet = new float[32_000];
        Assert.Same(quiet, ParakeetEngine.WithoutLongLead(quiet));
    }

    [Fact]
    public void BothLanguagesHaveTheSameStringsWithoutAMac()
    {
        static Dictionary<string, string> Own(string language)
        {
            using var s = typeof(VoiceModelStore).Assembly.GetManifestResourceStream($"Hyperglide.Voice.Strings.voice.{language}.json")!;
            return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(s)!;
        }
        Assert.Equal(Own("en").Keys.Order(), Own("pl").Keys.Order());
        string[] used = [.. Enum.GetValues<SpeechProblem>().Select(p => new SpeechException(p, "x").Message), .. Enum.GetValues<ModelProblem>().Select(p => new VoiceModelException(p).Message), .. Enum.GetValues<CaptureProblem>().Select(p => new AstraCaptureException(p, "x").Message)];
        Assert.All([.. Own("en").Values, .. Own("pl").Values, .. used], t =>
        {
            Assert.DoesNotMatch(@"\bMac(u|iem)?\b|macOS|Apple|Keychain|System Settings|Ustawienia systemowe", t);
            Assert.DoesNotMatch(@"^[a-z_]+(\.[a-z_]+)+$", t); // A key without a text.
        });
    }
}
