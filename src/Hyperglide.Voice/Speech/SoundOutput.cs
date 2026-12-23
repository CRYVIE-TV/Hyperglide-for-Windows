using NAudio.Wave;
namespace Hyperglide.Voice;

/// <summary>Plays WAVs from memory on the default output. Tests replace it.</summary>
internal interface ISoundOutput
{
    /// <summary>Ends when the sound has been heard, or was cancelled. A PC without an output plays nothing.</summary>
    Task PlayAsync(byte[] wav, CancellationToken cancel);
    /// <param name="heard">Told now and then how many seconds have come out so far. Any thread.</param>
    Task PlayAsync(byte[] wav, Action<double>? heard, CancellationToken cancel) => PlayAsync(wav, cancel);
}

internal sealed class WasapiOutput : ISoundOutput
{
    private static readonly TimeSpan TellsEvery = TimeSpan.FromMilliseconds(150);
    public Task PlayAsync(byte[] wav, CancellationToken cancel) => PlayAsync(wav, null, cancel);
    public Task PlayAsync(byte[] wav, Action<double>? heard, CancellationToken cancel) => Task.Run(async () =>
    {
        try
        {
            using var reader = new WaveFileReader(new MemoryStream(wav));
            using var player = new WasapiPlayerBuilder().WithSharedMode().WithEventSync().WithLatency(60).Build();
            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            player.PlaybackStopped += (_, _) => ended.TrySetResult();
            player.Init(reader);
            player.Play();
            using var stop = cancel.Register(() => ended.TrySetResult());
            while (heard is not null && await Task.WhenAny(ended.Task, Task.Delay(TellsEvery, CancellationToken.None)).ConfigureAwait(false) != ended.Task)
                if (player.GetPosition() is > 0 and var at) heard((double)at / player.OutputWaveFormat.AverageBytesPerSecond);
            await ended.Task.ConfigureAwait(false);
            player.Stop();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException) { }
    }, CancellationToken.None);
}
