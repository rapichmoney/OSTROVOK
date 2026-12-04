using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace DesktopIsland.Services;

internal sealed class DeviceIdentity : IDisposable
{
    private readonly ECDsa key;
    private readonly object gate=new();
    internal string Id{get;}
    internal string PublicKey{get;}
    private DeviceIdentity(ECDsa key)
    {
        this.key=key;byte[] publicKey=key.ExportSubjectPublicKeyInfo();
        Id=Convert.ToHexString(SHA256.HashData(publicKey)).ToLowerInvariant();PublicKey=Convert.ToBase64String(publicKey);
    }
    internal static DeviceIdentity LoadOrCreate(string root)
    {
        Directory.CreateDirectory(root);string path=Path.Combine(root,"device-identity.bin");
        byte[] entropy=MachineEntropy();
        var algorithm=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            if(File.Exists(path))
            {
                byte[] secret=Protect(File.ReadAllBytes(path),entropy,false);
                try{algorithm.ImportPkcs8PrivateKey(secret,out int read);if(read!=secret.Length)throw new CryptographicException("Invalid device identity");}
                finally{CryptographicOperations.ZeroMemory(secret);}
            }
            else
            {
                byte[] secret=algorithm.ExportPkcs8PrivateKey();byte[] encrypted;
                try{encrypted=Protect(secret,entropy,true);}finally{CryptographicOperations.ZeroMemory(secret);}
                string temp=path+"."+Guid.NewGuid().ToString("N")+".writing";
                try
                {
                    File.WriteAllBytes(temp,encrypted);
                    try{File.Move(temp,path,false);}
                    catch(IOException)when(File.Exists(path))
                    {
                        byte[] existing=Protect(File.ReadAllBytes(path),entropy,false);
                        try{algorithm.ImportPkcs8PrivateKey(existing,out _);}finally{CryptographicOperations.ZeroMemory(existing);}
                    }
                }
                finally{if(File.Exists(temp))File.Delete(temp);}
            }
            return new DeviceIdentity(algorithm);
        }
        catch{algorithm.Dispose();throw;}
    }
    private static byte[] MachineEntropy()
    {
        using var registry=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var machine=registry.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        string installation=machine?.GetValue("MachineGuid") as string??throw new CryptographicException("Windows installation identifier unavailable");
        return SHA256.HashData(Encoding.UTF8.GetBytes("OSTROVOK-DEVICE-1\n"+installation));
    }
    internal static byte[] SigningMessage(string method,string path,string timestamp,string nonce,byte[] body)=>Encoding.UTF8.GetBytes("OSTROVOK-DEVICE-1\n"+method+"\n"+path+"\n"+timestamp+"\n"+nonce+"\n"+Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant());
    internal void Sign(HttpRequestMessage request,byte[] body)
    {
        string stamp=DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        string nonce=Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();byte[] signature;
        lock(gate)signature=key.SignData(SigningMessage(request.Method.Method,request.RequestUri!.PathAndQuery,stamp,nonce,body),HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence);
        request.Headers.Add("X-Ostrovok-Device",Id);request.Headers.Add("X-Ostrovok-Time",stamp);
        request.Headers.Add("X-Ostrovok-Nonce",nonce);request.Headers.Add("X-Ostrovok-Signature",Convert.ToBase64String(signature));
    }
    public void Dispose(){lock(gate)key.Dispose();}
    [StructLayout(LayoutKind.Sequential)]private struct Blob{public int Length;public IntPtr Data;}
    [DllImport("crypt32.dll",SetLastError=true,CharSet=CharSet.Unicode)][return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob input,string? description,ref Blob entropy,IntPtr reserved,IntPtr prompt,int flags,out Blob output);
    [DllImport("crypt32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob input,IntPtr description,ref Blob entropy,IntPtr reserved,IntPtr prompt,int flags,out Blob output);
    [DllImport("kernel32.dll")]private static extern IntPtr LocalFree(IntPtr pointer);
    private static byte[] Protect(byte[] value,byte[] entropy,bool encrypt)
    {
        var input=new Blob{Length=value.Length,Data=Marshal.AllocHGlobal(value.Length)};
        var extra=new Blob{Length=entropy.Length,Data=Marshal.AllocHGlobal(entropy.Length)};
        Blob output=default;
        try
        {
            Marshal.Copy(value,0,input.Data,value.Length);Marshal.Copy(entropy,0,extra.Data,entropy.Length);
            bool success=encrypt?CryptProtectData(ref input,null,ref extra,IntPtr.Zero,IntPtr.Zero,1,out output):CryptUnprotectData(ref input,IntPtr.Zero,ref extra,IntPtr.Zero,IntPtr.Zero,1,out output);
            if(!success)throw new CryptographicException(Marshal.GetLastWin32Error());
            byte[] result=new byte[output.Length];Marshal.Copy(output.Data,result,0,result.Length);return result;
        }
        finally
        {
            // Clear unmanaged buffers that may contain the private key.
            for(int i=0;i<input.Length;i++)Marshal.WriteByte(input.Data,i,0);
            Marshal.FreeHGlobal(input.Data);Marshal.FreeHGlobal(extra.Data);
            if(output.Data!=IntPtr.Zero){for(int i=0;i<output.Length;i++)Marshal.WriteByte(output.Data,i,0);LocalFree(output.Data);}
        }
    }
}
