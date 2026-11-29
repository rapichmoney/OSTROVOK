using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DesktopIsland.Services;

namespace DesktopIsland;
internal static class DeviceIdentityTests
{
    internal static void Run(string root,Action<string,bool,string> check,string[] args)
    {
        string folder=Path.Combine(root,"identity");
        using var identity=DeviceIdentity.LoadOrCreate(folder);using var second=DeviceIdentity.LoadOrCreate(folder);
        check("installation identity persists across subsequent launches",identity.Id==second.Id&&identity.PublicKey==second.PublicKey,"");
        using var other=DeviceIdentity.LoadOrCreate(Path.Combine(root,"other-identity"));
        check("different installations receive different random keys",identity.Id!=other.Id,"");
        byte[] body=Encoding.UTF8.GetBytes("{\"track\":{\"provider\":\"yandex\",\"id\":\"123\",\"title\":\"Test\",\"artist\":\"Artist\",\"duration\":30}}");
        using var request=new HttpRequestMessage(HttpMethod.Post,"https://example.org/v1/resolve");identity.Sign(request,body);
        string Header(string name)=>request.Headers.GetValues(name).Single();
        using var verifier=ECDsa.Create();verifier.ImportSubjectPublicKeyInfo(Convert.FromBase64String(identity.PublicKey),out _);
        byte[] message=DeviceIdentity.SigningMessage("POST","/v1/resolve",Header("X-Ostrovok-Time"),Header("X-Ostrovok-Nonce"),body);
        byte[] signature=Convert.FromBase64String(Header("X-Ostrovok-Signature"));
        check("device signs requests with standard P256 SHA256 DER signatures",verifier.VerifyData(message,signature,HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence),"");
        message[^1]^=1;
        check("modified request data cannot reuse its valid device signature",!verifier.VerifyData(message,signature,HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence),"");
        byte[] encrypted=File.ReadAllBytes(Path.Combine(folder,"device-identity.bin"));
        check("private device key is stored in a Windows DPAPI envelope",encrypted.Length>100&&BitConverter.ToInt32(encrypted)==1,"");
        using var another=new HttpRequestMessage(HttpMethod.Post,"https://example.org/v1/resolve");identity.Sign(another,body);
        check("each request receives a fresh random anti-replay nonce",Header("X-Ostrovok-Nonce")!=another.Headers.GetValues("X-Ostrovok-Nonce").Single(),"");
        string corruptFolder=Path.Combine(root,"corrupt-identity");Directory.CreateDirectory(corruptFolder);encrypted[^1]^=1;File.WriteAllBytes(Path.Combine(corruptFolder,"device-identity.bin"),encrypted);
        bool rejected=false;try{using var broken=DeviceIdentity.LoadOrCreate(corruptFolder);}catch(CryptographicException){rejected=true;}
        check("a corrupt identity is rejected rather than silently replaced",rejected,"");
        string? output=args.SkipWhile(x=>x!="--device-auth-fixture").Skip(1).FirstOrDefault();
        if(output!=null)
        {
            var headers=request.Headers.ToDictionary(x=>x.Key,x=>x.Value.Single());
            byte[] registrationBody=Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{publicKey=identity.PublicKey}));
            using var registrationRequest=new HttpRequestMessage(HttpMethod.Post,"https://example.org/v1/devices/register");identity.Sign(registrationRequest,registrationBody);
            var registration=new{body=Convert.ToBase64String(registrationBody),headers=registrationRequest.Headers.ToDictionary(x=>x.Key,x=>x.Value.Single())};
            File.WriteAllText(output,JsonSerializer.Serialize(new{publicKey=identity.PublicKey,body=Convert.ToBase64String(body),headers,registration}));
        }
    }
}
