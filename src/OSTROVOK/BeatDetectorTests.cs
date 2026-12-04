using DesktopIsland.Services;
namespace DesktopIsland;

internal static class BeatDetectorTests
{
    internal static void Run(Action<string,bool,string> check)
    {
        const int rate=48000;var silence=new BeatDetector(rate);
        for(int i=0;i<rate;i++)silence.Push(0);
        check("silence never creates beats or nonzero bars",silence.Beats==0&&silence.Level==0&&silence.Bands.All(x=>x==0),"");
        var pulse=new BeatDetector(rate);
        for(int i=0;i<rate*5;i++)
        {
            double time=i/(double)rate,phase=time%.5;
            float value=time>=.5&&phase<.075?(float)(.5*Math.Exp(-phase*28)*Math.Sin(2*Math.PI*80*time)):0;
            pulse.Push(value);
        }
        check("bass onsets follow a synthetic 120 BPM pulse without double triggers",pulse.Beats is >=8 and <=10,"beats="+pulse.Beats);
        var continuous=new BeatDetector(rate);
        for(int i=0;i<rate*3;i++)continuous.Push((float)(.3*Math.Sin(2*Math.PI*80*i/rate)));
        check("sustained bass is not mistaken for repeated percussion",continuous.Beats<=1&&continuous.Bands[0]>continuous.Bands[3],"beats="+continuous.Beats);
        continuous.Push(float.NaN);continuous.Push(float.PositiveInfinity);
        check("invalid samples cannot poison the audio level",double.IsFinite(continuous.Level)&&continuous.Level is >=0 and <=1,"");
    }
}
