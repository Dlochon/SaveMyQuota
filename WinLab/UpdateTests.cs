using System.Net;
using System.Security.Cryptography;
using System.Net.Http.Json;

internal static class UpdateTests
{
    sealed class Stub(byte[] bytes):HttpMessageHandler
    {
        public bool BadHash,Unsafe,Missing;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            const string root="https://api.github.com/repos/Dlochon/SaveMyQuota/releases";
            if(request.Headers.Authorization!=null)throw new Exception();
            object Item(string version,bool preview,bool draft=false)=>new {
                draft,prerelease=preview,tag_name="v"+version,assets=new[]{new {
                    name="Save-My-Quota-"+version+".zip",state="uploaded",id=42,size=bytes.Length,
                    digest="sha256:"+(BadHash?new string('A',64):Convert.ToHexString(SHA256.HashData(bytes)))}}};
            var url=request.RequestUri!.AbsoluteUri;
            if(Missing)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if(url==root+"?per_page=30")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(new[]{
                    Item("9.9.9",false,true),Item(Bundle.Current,true),Item("0.10.0",false)})});
            if(url==root+"/assets/42")
            {
                var redirect=new HttpResponseMessage(HttpStatusCode.Redirect);
                redirect.Headers.Location=new Uri(Unsafe?"https://invalid.example/a":"https://release-assets.githubusercontent.com/a");
                return Task.FromResult(redirect);
            }
            if(url!="https://release-assets.githubusercontent.com/a")throw new Exception("unexpected request");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)});
        }
    }
    internal static async Task Run(string path)
    {
        var bytes=File.ReadAllBytes(path);
        var handler=new Stub(bytes);
        using var http=new HttpClient(handler);
        var feed=new ReleaseFeed(http);
        var token=CancellationToken.None;
        var result=await feed.Check("0.12.0-preview.8",token)??throw new Exception("not detected");
        if(result.Version!=Bundle.Current||await feed.Check(Bundle.Current,token)!=null||
           await feed.Check("0.11.0",token)!=null||
           Bundle.Order("0.12.0-preview.10")<=Bundle.Order("0.12.0-preview.9")||
           Bundle.Order("0.12.0")<=Bundle.Order("0.12.0-preview.10"))throw new Exception("version");
        var files=await feed.Download(result,token);
        string temp=ReleaseFeed.Stage(files);
        try
        {
            using var child=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(temp,Bundle.Helper)){
                UseShellExecute=false,CreateNoWindow=true,ArgumentList={"--test-package",Path.GetFullPath(path)}})!;
            if(!child.WaitForExit(45000)||child.ExitCode!=0)throw new Exception("staged updater");
        }
        finally{Directory.Delete(temp,true);}
        static async Task Reject(Func<Task> call)
        {
            try{await call();}
            catch(Exception e) when(e is InvalidDataException or CryptographicException or HttpRequestException){return;}
            throw new Exception("accepted invalid release");
        }
        handler.Unsafe=true;
        await Reject(()=>feed.Download(result,token));
        handler.Unsafe=false;handler.BadHash=true;
        var bad=await feed.Check("0.12.0-preview.8",token);
        await Reject(()=>feed.Download(bad!,token));
        handler.Missing=true;
        await Reject(()=>feed.Check("0.12.0-preview.8",token));
        await Reject(()=>Task.FromResult(Bundle.Unpack(bytes,"0.12.0-preview.99999")));
        foreach(var name in new[]{"CodexReserve.dll",Bundle.Helper,"update.sig","update.json"})
        {
            files[name][0]^=1;
            await Reject(()=>Task.FromResult(Bundle.Read(k=>files[k],Bundle.Current)));
            files[name][0]^=1;
        }
        Console.WriteLine("mock GitHub -> signed ZIP -> staged helper -> update OK; stable, preview, drafts, tampering, 404 and redirects passed");
    }
}
