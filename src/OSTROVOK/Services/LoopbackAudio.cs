using System.Runtime.InteropServices;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace OSTROVOK.Services;

internal sealed class LoopbackAudio : IDisposable
{
    private readonly object gate=new();
    private WasapiCapture? capture;
    private MMDevice? captureDevice;
    internal sealed class OutputCapture(MMDevice device):WasapiCapture(device,false,40)
    {
        protected override AudioClientStreamFlags GetAudioClientStreamFlags()=>base.GetAudioClientStreamFlags()|AudioClientStreamFlags.Loopback;
    }
    private int desired,pending,running,disposed;
    private long retryAt,lastBeat,samples,beats,checkDeviceAt;
    private string deviceId="";
    private double level;
    private readonly float[] bands=new float[4];
    internal bool Ready=>Volatile.Read(ref running)==1;
    internal double Level=>Volatile.Read(ref level);
    internal long LastBeat=>Interlocked.Read(ref lastBeat);
    internal long Samples=>Interlocked.Read(ref samples);
    internal long Beats=>Interlocked.Read(ref beats);
    internal string Error {get;private set;}="";
    internal float Band(int index)=>Volatile.Read(ref bands[index]);
    internal void SetActive(bool active)
    {
        int wanted=active&&Volatile.Read(ref disposed)==0?1:0;
        bool changed=Interlocked.Exchange(ref desired,wanted)!=wanted;
        long now=Environment.TickCount64;
        if(changed||wanted==1&&now>=Interlocked.Read(ref retryAt)&&(!Ready||now>=Interlocked.Read(ref checkDeviceAt)))Schedule();
    }
    internal void Restart(){Interlocked.Exchange(ref checkDeviceAt,0);Schedule(true);}
    private void Schedule(bool force=false)
    {
        if(Interlocked.Exchange(ref pending,1)!=0)return;
        _=Task.Run(()=>
        {
            try
            {
                lock(gate)
                {
                    if(Volatile.Read(ref desired)==0){Stop();return;}
                    using var enumeration=new MMDeviceEnumerator();
                    var device=enumeration.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
                    Interlocked.Exchange(ref checkDeviceAt,Environment.TickCount64+5000);
                    if(Ready&&!force&&deviceId==device.ID){device.Dispose();return;}
                    Stop();deviceId=device.ID;captureDevice=device;
                    var source=new OutputCapture(device);capture=source;
                    var format=source.WaveFormat;
                    bool floating=format.Encoding==WaveFormatEncoding.IeeeFloat||format is WaveFormatExtensible extensible&&extensible.SubFormat==new Guid("00000003-0000-0010-8000-00AA00389B71");
                    if(!floating&&format.BitsPerSample is not (16 or 24 or 32))throw new NotSupportedException("Unsupported output format");
                    int bytes=format.BitsPerSample/8, channels=format.Channels, frame=bytes*channels;
                    if(frame<=0 || (floating && bytes!=4))throw new NotSupportedException("Invalid audio frame size");
                    var detector=new BeatDetector(format.SampleRate);
                    source.DataAvailable+=(_,e)=>
                    {
                        if(Volatile.Read(ref desired)==0||!ReferenceEquals(capture,source))return;
                        int initialFrames=detector.Frames;
                        Span<float> peaks=stackalloc float[4];peaks.Clear();double maximum=0;int previousFrame=detector.Frames;
                        for(int offset=0;offset+frame<=e.BytesRecorded;offset+=frame)
                        {
                            double mono=0;
                            for(int channel=0;channel<channels;channel++)
                            {
                                var span=e.Buffer.AsSpan(offset+channel*bytes,bytes);
                                mono+=floating?BitConverter.ToSingle(span):bytes==2?BitConverter.ToInt16(span)/32768d:bytes==4?BitConverter.ToInt32(span)/2147483648d:((span[0]|span[1]<<8|span[2]<<16)<<8)/2147483648d;
                            }
                            if(detector.Push((float)(mono/channels))){Interlocked.Exchange(ref lastBeat,Environment.TickCount64);Interlocked.Increment(ref beats);}
                            if(detector.Frames!=previousFrame){previousFrame=detector.Frames;maximum=Math.Max(maximum,detector.Level);for(int i=0;i<4;i++)peaks[i]=Math.Max(peaks[i],detector.Bands[i]);}
                        }
                        // Short WASAPI packets can end before a full analysis window.
                        if(detector.Frames!=initialFrames)
                        {
                            Volatile.Write(ref level,maximum);
                            for(int i=0;i<4;i++)Volatile.Write(ref bands[i],peaks[i]);
                        }
                        Interlocked.Add(ref samples,e.BytesRecorded/frame);
                    };
                    source.RecordingStopped+=(_,e)=>{if(ReferenceEquals(capture,source)){Volatile.Write(ref running,0);Volatile.Write(ref level,0);if(e.Exception!=null){Error=e.Exception.GetType().Name;Interlocked.Exchange(ref retryAt,Environment.TickCount64+5000);}}};
                    Error="";Volatile.Write(ref running,1);source.StartRecording();
                }
            }
            catch(Exception ex) when(ex is COMException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException or ArgumentException)
            {lock(gate){Stop();Error=ex.GetType().Name;Interlocked.Exchange(ref retryAt,Environment.TickCount64+5000);}}
            finally
            {
                Volatile.Write(ref pending,0);
                if(Volatile.Read(ref desired)==0&&capture!=null)Schedule();
            }
        });
    }
    private void Stop()
    {
        var source=capture;capture=null;Volatile.Write(ref running,0);Volatile.Write(ref level,0);
        for(int i=0;i<4;i++)Volatile.Write(ref bands[i],0);
        if(source!=null)
        {
            try{source.StopRecording();}catch(Exception ex) when(ex is COMException or InvalidOperationException){Error=ex.GetType().Name;}
            finally{try{source.Dispose();}catch(Exception ex) when(ex is COMException or InvalidOperationException){Error=ex.GetType().Name;}}
        }
        captureDevice?.Dispose();captureDevice=null;
    }
    public void Dispose(){Interlocked.Exchange(ref disposed,1);Interlocked.Exchange(ref desired,0);Schedule();}
}
