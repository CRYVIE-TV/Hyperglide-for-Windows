using NAudio.Wave;
namespace Hyperglide.Voice;

/// <summary>Plays WAVs from memory on the default output. Tests replace it.</summary>
internal interface ISoundOutput
{
    /// <summary>Ends when the sound has been heard, or was cancelled. A PC without an output plays nothing.</summary>
    Task PlayAsync(byte[] wav, CancellationToken cancel);
}

internal sealed class WasapiOutput : ISoundOutput
{
    public Task PlayAsync(byte[] wav, CancellationToken cancel) => Task.Run(async () =>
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
            await ended.Task.ConfigureAwait(false);
            player.Stop();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException or NAudio.MmException) { }
    }, CancellationToken.None);
}
