using System.Formats.Tar;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
namespace Hyperglide.Voice;

public enum ModelProblem { Offline, Server, Changed, Checksum, DiskSpace, Disk, Load }
public sealed class VoiceModelException(ModelProblem problem, Exception? inner = null) : Exception(L10n.Tr("voice.model.failed." + problem switch
{
    ModelProblem.Offline => "offline", ModelProblem.Server => "server", ModelProblem.Changed => "changed", ModelProblem.Checksum => "checksum",
    ModelProblem.DiskSpace => "disk_space", ModelProblem.Disk => "disk", _ => "generic",
}), inner)
{
    public ModelProblem Problem => problem;
}

/// <summary>Downloads, verifies and unpacks models under a root folder. Any thread; the store runs one job per model.</summary>
public sealed class ModelInstaller(string root, HttpMessageHandler? handler = null)
{
    private const string Marker = ".complete";
    private readonly HttpClient http = new(handler ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20), PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = Timeout.InfiniteTimeSpan, DefaultRequestHeaders = { { "User-Agent", "Hyperglide" } },
    };
    /// <summary>A connection that delivers nothing for this long is dropped (and resumed).</summary>
    internal TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(30);
    internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    public string FolderOf(VoiceModelSpec spec) => Path.Combine(root, spec.Folder);
    /// <summary>Files of several models may share a name (tokens.txt), so those of a folder carry the model's.</summary>
    private string PartOf(VoiceModelSpec spec, ModelFile file) => Path.Combine(root, (spec.Downloads.Count > 1 ? spec.Folder + "." : "") + file.Name + ".part");
    /// <summary>What a version that still fetched this model as an archive may have left: hundreds of megabytes.</summary>
    private void DeleteOldArchive(VoiceModelSpec spec) { if (spec.Archive is null) File.Delete(Path.Combine(root, spec.Folder + ".tar.bz2.part")); }

    /// <summary>Verified once at installation (the marker holds the pinned checksums); later only the sizes are checked.</summary>
    public bool IsInstalled(VoiceModelSpec spec)
    {
        try
        {
            var folder = FolderOf(spec);
            return File.Exists(Path.Combine(folder, Marker)) && File.ReadAllText(Path.Combine(folder, Marker)) == Fingerprint(spec)
                && spec.Files.All(f => new FileInfo(Path.Combine(folder, f.Name)) is { Exists: true } info && info.Length == f.Size);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
    private static string Fingerprint(VoiceModelSpec spec) => string.Join('\n', spec.Files.Select(f => f.Sha256));

    public void Delete(VoiceModelSpec spec)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            DeleteOldArchive(spec);
            foreach (var (_, file) in spec.Downloads) File.Delete(PartOf(spec, file));
            var folder = FolderOf(spec);
            if (!Directory.Exists(folder)) return;
            File.Delete(Path.Combine(folder, Marker)); // First, so a half-deleted model isn't taken for a whole one.
            Directory.Delete(folder, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new VoiceModelException(ModelProblem.Disk, e); }
    }

    /// <param name="progress">0…1 of the download, on any thread.</param>
    /// <param name="downloaded">The download is complete; what follows is checking and unpacking.</param>
    public async Task InstallAsync(VoiceModelSpec spec, Action<double> progress, Action downloaded, CancellationToken cancel)
    {
        if (IsInstalled(spec)) return;
        try
        {
            Directory.CreateDirectory(root);
            foreach (var stale in Directory.GetDirectories(root, spec.Folder + ".tmp-*")) Directory.Delete(stale, true);
            DeleteOldArchive(spec);
            long total = spec.DownloadSize;
            long needed = total - spec.Downloads.Sum(d => new FileInfo(PartOf(spec, d.File)) is { Exists: true } part ? part.Length : 0) + (spec.Archive is null ? 0 : spec.Files.Sum(f => f.Size));
            if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!).AvailableFreeSpace < needed + 100_000_000) throw new VoiceModelException(ModelProblem.DiskSpace);
            long before = 0;
            foreach (var (url, file) in spec.Downloads)
            {
                await DownloadAsync(url, file, PartOf(spec, file), have => progress((double)(before + have) / total), cancel).ConfigureAwait(false);
                before += file.Size;
            }
            downloaded();
            await Task.Run(() => Unpack(spec, cancel), cancel).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && !cancel.IsCancellationRequested) { throw new VoiceModelException(ModelProblem.Disk, e); }
    }

    /// <param name="progress">Bytes of this file so far.</param>
    private async Task DownloadAsync(Uri url, ModelFile expected, string part, Action<long> progress, CancellationToken cancel)
    {
        const int attempts = 5;
        for (int attempt = 1; ; attempt++)
        {
            long before = File.Exists(part) ? new FileInfo(part).Length : 0;
            try
            {
                await DownloadOnceAsync(url, expected, part, progress, cancel).ConfigureAwait(false);
                break;
            }
            catch (Exception e) when (!cancel.IsCancellationRequested && e is HttpRequestException or HttpIOException or OperationCanceledException or System.Net.Sockets.SocketException)
            {
                cancel.ThrowIfCancellationRequested();
                if (File.Exists(part) && new FileInfo(part).Length > before) attempt = 0; // It moves on: keep going.
                if (attempt >= attempts)
                    throw new VoiceModelException(e is HttpRequestException { StatusCode: not null } ? ModelProblem.Server : ModelProblem.Offline, e);
                await Task.Delay(RetryDelay, cancel).ConfigureAwait(false);
            }
        }
        await using (var file = File.OpenRead(part))
        {
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancel).ConfigureAwait(false));
            if (hash == expected.Sha256) return;
        }
        File.Delete(part);
        throw new VoiceModelException(ModelProblem.Checksum);
    }

    private async Task DownloadOnceAsync(Uri url, ModelFile expected, string part, Action<long> progress, CancellationToken cancel)
    {
        long total = expected.Size;
        long have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (have > total) { File.Delete(part); have = 0; }
        progress(have);
        if (have == total) return;

        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        stall.CancelAfter(StallTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
        // Another file under the same address never becomes the right one: don't fetch all of it, and don't ask again for a rest it doesn't have (416).
        bool partial = response.StatusCode is HttpStatusCode.PartialContent or HttpStatusCode.RequestedRangeNotSatisfiable;
        if ((partial || response.IsSuccessStatusCode) && (partial ? response.Content.Headers.ContentRange?.Length : response.Content.Headers.ContentLength) is { } size && size != total)
        {
            File.Delete(part);
            throw new VoiceModelException(ModelProblem.Changed);
        }
        response.EnsureSuccessStatusCode();
        // A server that ignores the range sends the file from its beginning.
        bool resumes = response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.From == have;
        if (!resumes) have = 0;
        await using var input = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
        await using var output = new FileStream(part, resumes ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
        var buffer = new byte[1 << 17];
        while (true)
        {
            stall.CancelAfter(StallTimeout);
            int read;
            // A connection reset in the middle is a plain IOException: without this it would pass for a disk error and end the download.
            try { read = await input.ReadAsync(buffer, stall.Token).ConfigureAwait(false); }
            catch (IOException e) when (e is not HttpIOException) { throw new HttpIOException(HttpRequestError.ConnectionError, e.Message, e); }
            if (read == 0) break;
            have += read;
            if (have > total) throw new VoiceModelException(ModelProblem.Checksum);
            await output.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
            progress(have);
        }
        if (have < total) throw new HttpIOException(HttpRequestError.ResponseEnded, "ended early");
    }

    private void Unpack(VoiceModelSpec spec, CancellationToken cancel)
    {
        var temp = Path.Combine(root, $"{spec.Folder}.tmp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            if (spec.Archive is { } archive)
            {
                Extract(spec, PartOf(spec, archive), temp, cancel);
                foreach (var file in spec.Files) Verify(Path.Combine(temp, file.Name), file);
            }
            else foreach (var file in spec.Files) FileRetry.Run(() => File.Move(PartOf(spec, file), Path.Combine(temp, file.Name))); // Their checksums are the downloads'.
            File.WriteAllText(Path.Combine(temp, Marker), Fingerprint(spec));
            cancel.ThrowIfCancellationRequested();
            var folder = FolderOf(spec);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            FileRetry.Run(() => Directory.Move(temp, folder)); // Hundreds of new megabytes: an antivirus may still read them.
            if (spec.Archive is { } done) File.Delete(PartOf(spec, done));
        }
        catch
        {
            // The only copy of a finished download goes back, so it need not be fetched again.
            foreach (var file in spec.Archive is null ? spec.Files : [])
                if (Path.Combine(temp, file.Name) is var only && File.Exists(only) && PartOf(spec, file) is var part && !File.Exists(part))
                    try { FileRetry.Run(() => File.Move(only, part)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            try { Directory.Delete(temp, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void Verify(string path, ModelFile file)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != file.Size) throw new VoiceModelException(ModelProblem.Checksum);
        using var stream = File.OpenRead(path);
        if (Convert.ToHexStringLower(SHA256.HashData(stream)) != file.Sha256) throw new VoiceModelException(ModelProblem.Checksum);
    }

    /// <summary>Only the files the spec names, by bare name, straight into the folder: nothing in an archive picks a path.</summary>
    private static void Extract(VoiceModelSpec spec, string archive, string folder, CancellationToken cancel)
    {
        var pipe = new System.IO.Pipelines.Pipe(new(pauseWriterThreshold: 64 << 20, resumeWriterThreshold: 32 << 20));
        Exception? failure = null;
        var producer = Task.Run(() =>
        {
            try { using var writer = pipe.Writer.AsStream(true); ParallelBZip2.Decompress(archive, writer, null, cancel); pipe.Writer.Complete(); }
            catch (Exception e) { failure = e; pipe.Writer.Complete(e); }
        }, CancellationToken.None);
        try
        {
            using var reader = new TarReader(pipe.Reader.AsStream());
            while (reader.GetNextEntry() is { } entry)
            {
                cancel.ThrowIfCancellationRequested();
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
                var name = entry.Name.Split('/', '\\')[^1];
                if (spec.Files.FirstOrDefault(f => f.Name == name) is not { } file) continue;
                if (entry.Length != file.Size) throw new VoiceModelException(ModelProblem.Checksum);
                entry.ExtractToFile(Path.Combine(folder, file.Name), false);
            }
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or ICSharpCode.SharpZipLib.SharpZipBaseException || failure is InvalidDataException or ICSharpCode.SharpZipLib.SharpZipBaseException or AggregateException)
        {
            cancel.ThrowIfCancellationRequested();
            throw new VoiceModelException(ModelProblem.Checksum, e);
        }
        finally
        {
            pipe.Reader.Complete();
            producer.Wait(CancellationToken.None);
        }
    }
}
