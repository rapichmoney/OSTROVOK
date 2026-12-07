using OSTROVOK.Services;

namespace OSTROVOK;

internal static class ClipTests
{
    internal static void Run(Action<string,bool,string> check)
    {
        foreach(var value in new[]{"https://strm.yandex.ru/master.m3u8","https://strm-m9-68.strm.yandex.net/master.m3u8"})
            check("clip stream accepts Yandex HTTPS host "+new Uri(value).Host,YandexLyricsBridge.ValidClipStream(new Uri(value)),"");
        foreach(var value in new[]{"http://strm.yandex.ru/master.m3u8","https://strm.yandex.ru.evil.test/master.m3u8","https://user@strm.yandex.ru/master.m3u8","https://strm.yandex.ru:444/master.m3u8","https://127.0.0.1/master.m3u8","https://strm.yandex.ru/preview.mp4"})
            check("clip stream rejects untrusted URL "+value,!YandexLyricsBridge.ValidClipStream(new Uri(value)),"");
        check("clip segment redirects stay on allowed HTTPS hosts",ClipMediaResource.Allowed(new Uri("https://strm-a.strm.yandex.net/segment.ts"))&&!ClipMediaResource.Allowed(new Uri("https://example.test/segment.ts"))&&!ClipMediaResource.Allowed(new Uri("file:///C:/test.ts")),"");
        check("embedded video cannot become an external media source",MediaService.ExcludedMediaSource("msedgewebview2.exe")&&MediaService.ExcludedMediaSource("OSTROVOK.exe")&&MediaService.ExcludedMediaSource("DesktopIsland.exe")&&MediaService.ExcludedMediaSource("OSTROVOK")&&MediaService.ExcludedMediaSource("rapichmoney.OSTROVOK")&&!MediaService.ExcludedMediaSource("ru.yandex.desktop.music"),"");
    }
}
