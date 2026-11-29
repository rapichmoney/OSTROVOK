namespace DesktopIsland.Services;

// Streaming filters and an adaptive energy threshold; no audio is retained.
internal sealed class BeatDetector
{
    private readonly int rate,window;
    private readonly double highPass,lowPass,midPass,airPass;
    private double previous,hp,low,mid,air,sum,lowSum,midSum,highSum,airSum,baseline,previousBass;
    private int count,windows;
    private long samples,lastBeat=-1000000;
    internal int Beats {get;private set;}
    internal int Frames=>windows;
    internal double Level {get;private set;}
    internal float[] Bands {get;}=new float[4];
    private readonly double[] references=[.02,.02,.02,.02];
    internal BeatDetector(int sampleRate)
    {
        rate=sampleRate;window=Math.Max(1,rate/100);
        highPass=Math.Exp(-2*Math.PI*35/rate);lowPass=1-Math.Exp(-2*Math.PI*180/rate);
        midPass=1-Math.Exp(-2*Math.PI*1200/rate);airPass=1-Math.Exp(-2*Math.PI*5000/rate);
    }
    internal bool Push(float value)
    {
        if(!float.IsFinite(value))value=0;
        value=Math.Clamp(value,-1,1);hp=highPass*(hp+value-previous);previous=value;
        low+=lowPass*(hp-low);mid+=midPass*(hp-mid);air+=airPass*(hp-air);
        sum+=value*value;lowSum+=low*low;midSum+=(mid-low)*(mid-low);highSum+=(air-mid)*(air-mid);airSum+=(hp-air)*(hp-air);
        samples++;if(++count<window)return false;
        double bass=Math.Sqrt(lowSum/count);
        Level=Math.Clamp(Math.Sqrt(sum/count)*3,0,1);
        Span<double> energy=stackalloc double[4]{bass,Math.Sqrt(midSum/count),Math.Sqrt(highSum/count),Math.Sqrt(airSum/count)};
        for(int i=0;i<4;i++){references[i]=Math.Max(energy[i],references[i]*.993);Bands[i]=energy[i]<.0004?0:(float)Math.Pow(Math.Clamp(energy[i]/Math.Max(.004,references[i]),0,1),.65);}
        bool beat=windows>12&&bass>.002&&bass>Math.Max(.002,baseline*1.5)&&bass>previousBass*1.08&&samples-lastBeat>rate*.2;
        if(beat){lastBeat=samples;Beats++;}
        baseline+=(bass-baseline)*(windows<20?.2:.025);previousBass=bass;windows++;
        count=0;sum=lowSum=midSum=highSum=airSum=0;return beat;
    }
}
