using OSTROVOK.Services;
namespace OSTROVOK;
internal static class PendingWordTimingsTests
{
    internal static void Run(Action<string,bool,string> check)
    {
        var current=new LyricsResult("Строки",[new(0,"Первая строка"),new(5,"Вторая строка"),new(10,"Третья строка")]);
        var acoustic=current with{Status="Сервер · метки слов",Lines=current.Lines.Select(x=>x with{Words=[new(x.Seconds,0,x.Text.Length,x.Seconds+1)]}).ToArray()};
        var stage=new PendingWordTimings();
        const string wrong="FA2A430782F2659A830BD2D3957ECBE25506A8B635FE4E60F57841CDEE92E75B";
        check("mismatched edition is scoped to the audited recording",!LyricsIntegrity.AllowedEdition("54989056",wrong) &&
            LyricsIntegrity.AllowedEdition("other",wrong) && LyricsIntegrity.Accepted(acoustic,"54989056"),"");
        var intro = new LyricsResult("intro",[new(22.69,"first",24.19,[new(22.69,0,5,23.1)])],ServerWordsComplete:true);
        check("empty renderer accepts completed lyrics before vocals without shifting the first word",
            stage.Stage("intro",null,intro,0) && stage.Take("intro",null,0)?.Lines[0].Words?[0].Seconds==22.69,"");
        check("vocal intro remains unhighlighted until the first timestamp",
            LyricsService.DisplayLineAt(intro.Lines,5.30)==-1 && LyricsService.DisplayLineAt(intro.Lines,22.68)==-1 &&
            LyricsService.DisplayLineAt(intro.Lines,22.69)==0,"");
        check("completed replacement can arrive during the last line after a bad edition was rejected",
            stage.Stage("intro",null,intro,23) && stage.Take("intro",null,23)==intro,"");
        var fixedText=intro with { ReplacedEdition=LyricsIntegrity.Edition(current), VerifiedEdition=LyricsIntegrity.Edition(intro) };
        check("audited repair drops the wrong line grid during the intro",
            stage.Stage("repair",current,fixedText,6) && stage.Take("repair",current,6)==fixedText,"");
        check("an edition correction cannot replace a different source or altered payload",
            !stage.Stage("repair",acoustic with{Lines=[new(0,"unrelated")]},fixedText,6) &&
            !stage.Stage("repair",current,fixedText with{VerifiedEdition=new string('A',64)},6),"");
        check("server words are staged without replacing the visible line",stage.Stage("track-a",current,acoustic,2)&&stage.Take("track-a",current,4.999)==null&&current.Lines[0].Words==null,"");
        var ready=stage.Take("track-a",current,5);
        check("server words commit at the next source line boundary",ready?.Lines[1].Words?.Length==1&&ready.Lines[1].Seconds==5&&!stage.HasPending,"");
        stage.Stage("track-a",current,acoustic,2);
        check("a late result cannot be applied to the next song",stage.Take("track-b",current,5)==null&&!stage.HasPending,"");
        stage.Stage("track-a",current,acoustic,2);
        check("a new local lyric selection invalidates pending remote words",stage.Take("track-a",current with{},5)==null&&!stage.HasPending,"");
        check("mismatching lyrics never replace the current text",!stage.Stage("track-a",current,acoustic with{Lines=[new(0,"Другая запись",Words:[new(0,0,6,1)])]},2),"");
        check("end of song does not replace its last spoken word",!stage.Stage("track-a",current,acoustic,10.2),"");
        check("plain text can switch into timed lyrics at a future line",stage.Stage("track-a",null,acoustic,2)&&stage.Take("track-a",null,5)!=null,"");
        var spaced=current with{Lines=[current.Lines[0],new(3,""),current.Lines[1],current.Lines[2]]};
        check("silent lyric gaps keep their source line and do not reject word timings",stage.Stage("track-a",spaced,acoustic,2)&&stage.Take("track-a",spaced,3)?.Lines[1].Text=="","");
        var refined=current with{Status="Яндекс Музыка · текст с таймкодами"};
        stage.Stage("track-a",null,acoustic,2);stage.Stage("track-a",refined,acoustic,2.5);
        check("downloaded words can be restaged after a late local lyric upgrade",stage.Take("track-a",refined,5)?.Lines[1].Words?.Length==1,"");
        var padded=current with{Lines=current.Lines.Select(line=>line with{Text="  "+line.Text}).ToArray()};
        check("server character offsets preserve local leading whitespace",stage.Stage("track-a",padded,acoustic,2)&&stage.Take("track-a",padded,5)?.Lines[1].Words?[0].Start==2,"");
        var partial=acoustic with{Lines=[acoustic.Lines[0],acoustic.Lines[1],current.Lines[2] with{Words=[]}]};
        stage.Stage("track-a",current,partial,2);
        stage.Stage("track-a",current,acoustic,5.1);
        check("a newer fragment cannot postpone the already scheduled lyric boundary",stage.Take("track-a",current,5.1)?.Lines[2].Words?.Length==1,"");
        var applied=current with{Lines=[acoustic.Lines[0],current.Lines[1],current.Lines[2]]};
        var nextPartial=acoustic with{Lines=[current.Lines[0] with{Words=[]},acoustic.Lines[1],current.Lines[2] with{Words=[]}]};
        stage.Stage("track-a",applied,nextPartial,2);
        var merged=stage.Take("track-a",applied,5);
        check("unprocessed source lines retain previously accepted word times",ReferenceEquals(merged?.Lines[0].Words,applied.Lines[0].Words)&&merged?.Lines.Length==3&&merged.Lines[1].Words?.Length==1,"");
        var oldGrid=new LyricsResult("старый кэш",[new(0,"один два",Words:[new(0,0,4,.5)]),new(5,"четыре",Words:[new(5,0,6,6)])],ServerGrowingGrid:true);
        var repaired=oldGrid with{Lines=[new(0,"один",Words:[new(0,0,4,.5)]),new(2,"два три",Words:[new(2,0,3,2.5)]),new(5,"четыре",Words:[new(5,0,6,6)])]};
        check("a repaired cache can add missing words without discarding previous text",stage.Stage("track-a",oldGrid,repaired,1)&&stage.Take("track-a",oldGrid,1.99)==null&&stage.Take("track-a",oldGrid,2)?.Lines.Length==3,"");
        check("cache repair rejects changed or reordered lyric words",!stage.Stage("track-a",oldGrid,repaired with{Lines=[new(0,"два один четыре",Words:[new(0,0,3,1)])]},1),"");
        var contextOld=new LyricsResult("старый кэш",[new(0,"Intro"),new(1.1,"Первый текст",Words:[new(1.2,0,6,1.4)]),new(4,"Дальше песня",Words:[new(4.1,0,6,4.5)]),new(6,"Outro")],ServerGrowingGrid:true);
        var contextNew=contextOld with{Lines=[contextOld.Lines[0],new(1.05,"Первый текст",Words:[new(1.05,0,6,1.4)]),new(2.1,"Потом ещё",Words:[new(2.1,0,5,2.6)]),new(4.1,"Дальше песня",Words:[new(4.1,0,6,4.5)]),contextOld.Lines[3]]};
        bool staged=stage.Stage("context",contextOld,contextOld,1.5);
        staged&=stage.Stage("context",contextOld,contextNew,1.6);
        var duringWord=stage.Take("context",contextOld,2.099);
        var contextReady=stage.Take("context",contextOld,2.1);
        check("a three-row acoustic repair replaces an older scheduled boundary without changing the current word",staged&&duringWord==null&&contextReady?.Lines.Length==5&&ReferenceEquals(contextReady.Lines[0],contextOld.Lines[0])&&ReferenceEquals(contextReady.Lines[^1],contextOld.Lines[^1]),"");
    }
}
