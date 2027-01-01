using System.Runtime.InteropServices;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wasapi.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace OSTROVOK.Services;

internal static class ProcessAudioCapture
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Activation
    {
        public int Type, ProcessId, Mode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlobVariant
    {
        public ushort Type, Reserved1, Reserved2, Reserved3;
        public int Size;
        public IntPtr Data;
    }

    [DllImport("Mmdevapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int ActivateAudioInterfaceAsync(string path, in Guid iid, IntPtr parameters,
        IActivateAudioInterfaceCompletionHandler callback, out IActivateAudioInterfaceAsyncOperation operation);

    [ComVisible(true)]
    private sealed class Completion : IActivateAudioInterfaceCompletionHandler
    {
        internal readonly TaskCompletionSource<AudioClient> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation)
        {
            try
            {
                operation.GetActivateResult(out int result, out object audioClient);
                Marshal.ThrowExceptionForHR(result);
                Result.TrySetResult(new AudioClient((IAudioClient)audioClient));
            }
            catch (Exception error) { Result.TrySetException(error); }
        }
    }

    internal static async Task CaptureAsync(int processId, Stream output, CancellationToken stop, Action started, bool exclude = false, WaveFormat? format = null)
    {
        var callback = new Completion();
        var data = Marshal.AllocHGlobal(Marshal.SizeOf<Activation>());
        var variant = Marshal.AllocHGlobal(Marshal.SizeOf<BlobVariant>());
        AudioClient client;
        try
        {
            Marshal.StructureToPtr(new Activation { Type = 1, ProcessId = processId, Mode = exclude ? 1 : 0 }, data, false);
            Marshal.StructureToPtr(new BlobVariant { Type = 65, Size = Marshal.SizeOf<Activation>(), Data = data }, variant, false);
            Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", typeof(IAudioClient).GUID,
                variant, callback, out var operation));
            client = await callback.Result.Task.ConfigureAwait(false);
            GC.KeepAlive(operation);
        }
        finally
        {
            Marshal.FreeHGlobal(variant);
            Marshal.FreeHGlobal(data);
        }

        format ??= new WaveFormat(44100, 16, 2);
        using (client)
        {
            stop.ThrowIfCancellationRequested();
            client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback |
                AudioClientStreamFlags.AutoConvertPcm, 2_000_000, 0, format, Guid.Empty);
            var capture = client.AudioCaptureClient;
            byte[] buffer = new byte[32768];
            client.Start();
            try
            {
                started();
                while (!stop.IsCancellationRequested)
                {
                    if (capture.GetNextPacketSize() == 0)
                    {
                        await Task.Delay(15, stop).ConfigureAwait(false);
                        continue;
                    }
                    var samples = capture.GetBuffer(out int frames, out var flags);
                    int length = frames * format.BlockAlign;
                    try
                    {
                        if (buffer.Length < length) buffer = new byte[length];
                        if (flags.HasFlag(AudioClientBufferFlags.Silent)) Array.Clear(buffer, 0, length);
                        else Marshal.Copy(samples, buffer, 0, length);
                    }
                    finally { capture.ReleaseBuffer(frames); }
                    await output.WriteAsync(buffer.AsMemory(0, length), stop).ConfigureAwait(false);
                }
            }
            finally { client.Stop(); }
        }
    }
}
