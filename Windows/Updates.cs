using Reserve;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

internal sealed record ReleaseInfo(string Version,long Id,long Size,string Digest);

internal sealed class ReleaseFeed(HttpClient http)
{
    const string Api="https://api.github.com/repos/Dlochon/SaveMyQuota/releases";
    static async Task<byte[]> Fetch(HttpClient http,string url,bool asset,CancellationToken token)
    {
        for(int redirects=0;redirects<=3;redirects++)
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,url);
            request.Headers.UserAgent.ParseAdd("SaveMyQuota/"+Bundle.Current);
            request.Headers.Accept.ParseAdd(asset?"application/octet-stream":"application/vnd.github+json");
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
            if(asset && (int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                if(response.Headers.Location is not {IsAbsoluteUri:true} next||next.Scheme!="https"||
                    !next.IsDefaultPort||next.UserInfo!=""||
                    next.IdnHost is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github.com"))
                    throw new InvalidDataException();
                url=next.AbsoluteUri;
                continue;
            }
            response.EnsureSuccessStatusCode();
            if(response.StatusCode!=HttpStatusCode.OK)throw new InvalidDataException();
            int max=asset?Bundle.Limit:4*1024*1024;
            if(response.Content.Headers.ContentLength>max)throw new InvalidDataException();
            await using var input=await response.Content.ReadAsStreamAsync(token);
            using var output=new MemoryStream();
            var buffer=new byte[65536];
            int count;
            while((count=await input.ReadAsync(buffer,token))>0)
            {
                if(output.Length+count>max)throw new InvalidDataException();
                output.Write(buffer,0,count);
            }
            return output.ToArray();
        }
        throw new InvalidDataException();
    }
    internal async Task<ReleaseInfo?> Check(string current,CancellationToken token)
    {
        using var data=JsonDocument.Parse(await Fetch(http,Api+"?per_page=30",false,token));
        var best=Bundle.Order(current);
        ReleaseInfo? result=null;
        foreach(var row in data.RootElement.EnumerateArray())
        {
            if(row.GetProperty("draft").GetBoolean())continue;
            var tag=row.GetProperty("tag_name").GetString();
            if(tag==null||!tag.StartsWith('v'))continue;
            var version=tag[1..];
            if(!current.Contains('-')&&(row.GetProperty("prerelease").GetBoolean()||version.Contains('-')))continue;
            Version next;
            try{next=Bundle.Order(version);}catch(InvalidDataException){continue;}
            if(next<=best)continue;
            var asset=row.GetProperty("assets").EnumerateArray().SingleOrDefault(a=>
                a.GetProperty("name").GetString()==$"Save-My-Quota-{version}.zip" &&
                a.GetProperty("state").GetString()=="uploaded");
            if(asset.ValueKind==JsonValueKind.Undefined)continue;
            var digest=asset.GetProperty("digest").GetString();
            long size=asset.GetProperty("size").GetInt64(),id=asset.GetProperty("id").GetInt64();
            if(size is <=0 or >Bundle.Limit||id<=0||digest is not {Length:71}||
                !digest.StartsWith("sha256:",StringComparison.Ordinal)||!digest[7..].All(char.IsAsciiHexDigit))
                throw new InvalidDataException();
            best=next;
            result=new(version,id,size,digest[7..]);
        }
        return result;
    }
    internal async Task<Dictionary<string,byte[]>> Download(ReleaseInfo release,CancellationToken token)
    {
        var bytes=await Fetch(http,Api+"/assets/"+release.Id,true,token);
        if(bytes.Length!=release.Size||!Convert.ToHexString(SHA256.HashData(bytes)).Equals(release.Digest,StringComparison.OrdinalIgnoreCase))
            throw new CryptographicException();
        return Bundle.Unpack(bytes,release.Version);
    }
    internal static string Stage(Dictionary<string,byte[]> files)
    {
        var dir=Directory.CreateTempSubdirectory("smq-update-");
        try
        {
            foreach(var (name,bytes) in files)
            {
                var path=Path.Combine(dir.FullName,name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var writer=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                writer.Write(bytes);
            }
            return dir.FullName;
        }
        catch{dir.Delete(true);throw;}
    }
}

sealed partial class MonitorForm
{
    readonly Button updateButton=new();
    ReleaseInfo? offered;
    bool BusyForUpdate()=>HasResume||arranging||reviewing||check!=null||protectionBreak!=null||
        restart.Pending||enabled.Checked!=policy.Enabled||limits[0].Value!=policy.Five||limits[1].Value!=policy.Week||
        picked!=null||target.TextLength!=0||single.Checked!=(policy.Target!=null);
    async void RunUpdate()
    {
        if(!updateButton.Enabled)return;
        updateButton.Enabled=false;
        string? temp=null;
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false});
            var feed=new ReleaseFeed(http);
            if(offered==null)
            {
                updateButton.Text=Ui.T("检查中…");
                offered=await feed.Check(Bundle.Current,timeout.Token);
                toolsFeedback.Text=offered==null?Ui.T("未发现可用的新版本。"):Ui.T("可更新至 ")+offered.Version;
                return;
            }
            if(BusyForUpdate()){toolsFeedback.Text=Ui.T("请先保存改动，结束复工安排、停工测试或临时暂停。");return;}
            if(MessageBox.Show(this,Ui.F("更新到 {0}？将备份并重启本程序。\n期间保护会短暂中断，本轮临时规则会清除。请先确认 Codex 任务已停。",offered.Version),Ui.T("更新 Save My Quota"),
                MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            updateButton.Text=Ui.T("下载并验证…");
            var release=offered;
            offered=null;
            var files=await Task.Run(()=>feed.Download(release,timeout.Token),timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            if(BusyForUpdate()){toolsFeedback.Text=Ui.T("设置或任务已变化，请重新检查更新。");return;}
            temp=ReleaseFeed.Stage(files);
            string signal="Local\\SMQ.Update."+Guid.NewGuid().ToString("N");
            using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,signal);
            var start=new ProcessStartInfo(Path.Combine(temp,Bundle.Helper)){
                WorkingDirectory=temp,UseShellExecute=false,ArgumentList={"--install",Environment.ProcessId.ToString(),signal}};
            using var child=Process.Start(start)??throw new IOException();
            temp=null;
            // Keep the parent alive until the helper has checked the target and opened its process handle.
            if(!ready.WaitOne(5000)){toolsFeedback.Text=Ui.T("更新器未就绪，已保留当前版本。");return;}
            Quit();
        }
        catch(HttpRequestException e)
        {
            toolsFeedback.Text=e.StatusCode==HttpStatusCode.NotFound?Ui.T("更新仓库尚未公开或不可用。"):Ui.T("无法连接 GitHub，请稍后重试。");
        }
        catch(OperationCanceledException){if(!IsDisposed)toolsFeedback.Text=Ui.T("检查或下载超时，请重试。");}
        catch{if(!IsDisposed)toolsFeedback.Text=Ui.T("无法验证更新或启动更新器，已保留当前版本。");}
        finally
        {
            if(temp!=null)try{Directory.Delete(temp,true);}catch(IOException){}
            if(!IsDisposed){updateButton.Text=offered==null?Ui.T("检查更新"):Ui.T("立即更新");updateButton.Enabled=true;}
        }
    }
}
