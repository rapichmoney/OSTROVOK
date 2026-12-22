using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace OSTROVOK.Services;

// A single uploaded, premultiplied image is moved by User32 on its own message
// thread. The transparent WPF window never has to repaint at pointer frequency.
internal sealed class NativeIslandMove : IDisposable
{
    internal readonly record struct Result(int Left,int Top,bool Canceled,int Frames,int PrepareMs,int MoveMs);
    private readonly TaskCompletionSource<Result> completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualResetEventSlim restored=new();
    private IntPtr window;
    private int canceled;
    // Keep at most one pending frame. Cursor tracking never waits for WPF.
    private byte[]? pending;
    private byte[]? spare;
    internal byte[]? TakeBuffer(int length)
    {
        if (Volatile.Read(ref pending) != null || completion.Task.IsCompleted) return null;
        return Interlocked.Exchange(ref spare,null) ?? new byte[length];
    }
    internal void Submit(byte[] frame) => Interlocked.Exchange(ref pending,frame);
    internal Task<Result> Completion=>completion.Task;
    internal const string WindowClass="OSTROVOK.MoveSurface";
    private static readonly object classGate=new();
    private static readonly WndProc procedure=DefWindowProc;
    private static ushort classAtom;

    internal NativeIslandMove(byte[] pixels,int width,int height,int left,int top,int pressX,int pressY,Action shown)
    {
        var thread=new Thread(()=>Run(pixels,width,height,left,top,pressX,pressY,shown)){IsBackground=true,Name="OSTROVOK window move"};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
    }
    private void Run(byte[] pixels,int width,int height,int left,int top,int pressX,int pressY,Action shown)
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();int frames=0;
        IntPtr screen=IntPtr.Zero,memory=IntPtr.Zero,bitmap=IntPtr.Zero,oldBitmap=IntPtr.Zero;
        try
        {
            lock(classGate)
            {
                if(classAtom==0)
                {
                    var cls=new WindowClassInfo{Size=(uint)Marshal.SizeOf<WindowClassInfo>(),Procedure=procedure,Instance=GetModuleHandle(null),Name=WindowClass,Cursor=LoadCursor(IntPtr.Zero,new IntPtr(32512)),Icon=WindowBrand.LargeIconHandle,SmallIcon=WindowBrand.SmallIconHandle};
                    classAtom=RegisterClassEx(ref cls);if(classAtom==0)throw new Win32Exception();
                }
            }
            window=CreateWindowEx(0x00080088,WindowClass,"OSTROVOK",0x80000000,left,top,width,height,IntPtr.Zero,IntPtr.Zero,GetModuleHandle(null),IntPtr.Zero);
            if(window==IntPtr.Zero)throw new Win32Exception();
            screen=GetDC(IntPtr.Zero);memory=CreateCompatibleDC(screen);
            var info=new BitmapInfo{Size=40,Width=width,Height=-height,Planes=1,Bits=32};
            bitmap=CreateDIBSection(screen,ref info,0,out var data,IntPtr.Zero,0);
            if(bitmap==IntPtr.Zero||memory==IntPtr.Zero)throw new Win32Exception();
            Marshal.Copy(pixels,0,data,pixels.Length);oldBitmap=SelectObject(memory,bitmap);
            var position=new NativePoint{X=left,Y=top};var size=new NativePoint{X=width,Y=height};var origin=new NativePoint();
            var blend=new Blend{ConstantAlpha=255,AlphaFormat=1};
            if(!UpdateLayeredWindow(window,screen,ref position,ref size,memory,ref origin,0,ref blend,2))throw new Win32Exception();
            ShowWindow(window,4);
            shown();
            int prepareMs=(int)watch.ElapsedMilliseconds;
            // A system move command on a helper thread has no initiating mouse
            // message in that thread's input queue. Follow physical coordinates
            // directly instead; no WPF frame or modal move loop is involved.
            using(var pacing=new MovePacing())
            {
                while(Volatile.Read(ref canceled)==0)
                {
                    while(PeekMessage(out var message,IntPtr.Zero,0,0,1)){TranslateMessage(ref message);DispatchMessage(ref message);}
                    if((GetAsyncKeyState(27)&0x8000)!=0){Interlocked.Exchange(ref canceled,1);break;}
                    if(GetCursorPos(out var cursor))
                    {
                        int x=left+cursor.X-pressX,y=top+cursor.Y-pressY;
                        if(x!=position.X||y!=position.Y){position.X=x;position.Y=y;SetWindowPos(window,IntPtr.Zero,x,y,0,0,0x15);frames++;}
                    }
                    if(Interlocked.Exchange(ref pending,null) is byte[] next)
                    {
                        if(next.Length==pixels.Length)
                        {
                            Marshal.Copy(next,0,data,next.Length);
                            UpdateLayeredWindow(window,screen,ref position,ref size,memory,ref origin,0,ref blend,2);
                        }
                        Interlocked.Exchange(ref spare,next);
                    }
                    if((GetAsyncKeyState(1)&0x8000)==0)break;
                    pacing.Wait();
                }
            }
            bool cancel=Volatile.Read(ref canceled)!=0||(GetAsyncKeyState(27)&0x8000)!=0;
            if(!cancel&&GetCursorPos(out var pointer))
            {position.X=left+pointer.X-pressX;position.Y=top+pointer.Y-pressY;}
            SetWindowPos(window,IntPtr.Zero,position.X,position.Y,0,0,0x15);
            completion.TrySetResult(new(position.X,position.Y,cancel,frames,prepareMs,(int)watch.ElapsedMilliseconds-prepareMs));
            // The owner restores its surface before this snapshot disappears.
            restored.Wait(TimeSpan.FromSeconds(3));
        }
        catch(Exception ex){completion.TrySetException(ex);}
        finally
        {
            if(window!=IntPtr.Zero){DestroyWindow(window);window=IntPtr.Zero;}
            if(oldBitmap!=IntPtr.Zero)SelectObject(memory,oldBitmap);
            if(bitmap!=IntPtr.Zero)DeleteObject(bitmap);
            if(memory!=IntPtr.Zero)DeleteDC(memory);
            if(screen!=IntPtr.Zero)ReleaseDC(IntPtr.Zero,screen);
            restored.Dispose();
        }
    }
    internal void Cancel()
    {
        Interlocked.Exchange(ref canceled,1);
        var handle=window;if(handle!=IntPtr.Zero)PostMessage(handle,0x001F,IntPtr.Zero,IntPtr.Zero);
    }
    public void Dispose(){try{restored.Set();}catch(ObjectDisposedException){} }

    private sealed class MovePacing:IDisposable
    {
        private readonly IntPtr timer=CreateWaitableTimerEx(IntPtr.Zero,null,2,0x1F0003);
        internal void Wait()
        {
            long delay=-40000;
            if(timer!=IntPtr.Zero&&SetWaitableTimer(timer,ref delay,0,IntPtr.Zero,IntPtr.Zero,false))WaitForSingleObject(timer,20);
            else Thread.Sleep(4);
        }
        public void Dispose(){if(timer!=IntPtr.Zero)CloseHandle(timer);}
    }

    [StructLayout(LayoutKind.Sequential)]private struct NativePoint{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)]private struct NativeMessage{public IntPtr Window;public uint Message;public UIntPtr WParam;public IntPtr LParam;public uint Time;public NativePoint Point;public uint Private;}
    [StructLayout(LayoutKind.Sequential,Pack=1)]private struct Blend{public byte Operation,Flags,ConstantAlpha,AlphaFormat;}
    [StructLayout(LayoutKind.Sequential)]private struct BitmapInfo{public uint Size;public int Width,Height;public ushort Planes,Bits;public uint Compression,ImageSize;public int XDensity,YDensity;public uint Colors,Important;}
    private delegate IntPtr WndProc(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct WindowClassInfo
    {
        public uint Size,Style;public WndProc Procedure;public int ClassExtra,WindowExtra;public IntPtr Instance,Icon,Cursor,Background;
        [MarshalAs(UnmanagedType.LPWStr)]public string? Menu;
        [MarshalAs(UnmanagedType.LPWStr)]public string Name;
        public IntPtr SmallIcon;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern ushort RegisterClassEx(ref WindowClassInfo value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern IntPtr CreateWindowEx(uint extended,string name,string title,uint style,int x,int y,int width,int height,IntPtr parent,IntPtr menu,IntPtr instance,IntPtr parameter);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern IntPtr DefWindowProc(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll")]private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")]private static extern bool ShowWindow(IntPtr hwnd,int command);
    [DllImport("user32.dll")]private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")]private static extern bool PeekMessage(out NativeMessage message,IntPtr hwnd,uint first,uint last,uint flags);
    [DllImport("user32.dll")]private static extern bool TranslateMessage(ref NativeMessage message);
    [DllImport("user32.dll")]private static extern IntPtr DispatchMessage(ref NativeMessage message);
    [DllImport("user32.dll")]private static extern IntPtr LoadCursor(IntPtr instance,IntPtr name);
    [DllImport("user32.dll")]private static extern bool PostMessage(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll")]private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")]private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll",SetLastError=true)]private static extern bool UpdateLayeredWindow(IntPtr hwnd,IntPtr destination,ref NativePoint position,ref NativePoint size,IntPtr source,ref NativePoint origin,uint color,ref Blend blend,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]private static extern IntPtr GetModuleHandle(string? module);
    [DllImport("user32.dll")]private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")]private static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
    [DllImport("gdi32.dll")]private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll",SetLastError=true)]private static extern IntPtr CreateDIBSection(IntPtr dc,ref BitmapInfo info,uint usage,out IntPtr pixels,IntPtr section,uint offset);
    [DllImport("gdi32.dll")]private static extern IntPtr SelectObject(IntPtr dc,IntPtr value);
    [DllImport("gdi32.dll")]private static extern bool DeleteObject(IntPtr value);
    [DllImport("gdi32.dll")]private static extern bool DeleteDC(IntPtr dc);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]private static extern IntPtr CreateWaitableTimerEx(IntPtr attributes,string? name,uint flags,uint access);
    [DllImport("kernel32.dll")]private static extern bool SetWaitableTimer(IntPtr timer,ref long dueTime,int period,IntPtr callback,IntPtr argument,bool resume);
    [DllImport("kernel32.dll")]private static extern uint WaitForSingleObject(IntPtr handle,uint milliseconds);
    [DllImport("kernel32.dll")]private static extern bool CloseHandle(IntPtr handle);
}
