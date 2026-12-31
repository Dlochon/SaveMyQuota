using Reserve;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// One private ticket per installation and Codex home. Rename before dispatch so a
// crash can lose a continuation but cannot replay a previously submitted one.
internal sealed class RestartStore(string folder,string scope)
{
    readonly string file=Path.Combine(folder,scope+".resume");
    readonly byte[] entropy=Encoding.UTF8.GetBytes("SaveMyQuota/stop/v1/"+scope);
    byte[]? ticket;
    internal bool Pending=>ticket!=null;
    sealed record Envelope(Guid Nonce,Settings Saved,RestartStop Stop);

    internal AutoContinue? Load(Settings settings,DateTimeOffset now)
    {
        byte[] bytes;
        try
        {
            using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(input.Length is <1 or >32768)throw new InvalidDataException();
            bytes=new byte[input.Length];
            input.ReadExactly(bytes);
        }
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
        var raw=ProtectedData.Unprotect(bytes,entropy,DataProtectionScope.CurrentUser);
        try
        {
            var env=JsonSerializer.Deserialize<Envelope>(raw)??throw new InvalidDataException();
            if(env.Saved!=settings||env.Nonce==Guid.Empty)throw new InvalidDataException();
            var plan=AutoContinue.RestoreStop(env.Stop,settings,now);
            ticket=bytes;
            return plan;
        }
        finally{CryptographicOperations.ZeroMemory(raw);}
    }

    internal void Save(RestartStop stop,Settings settings)
    {
        if(Pending)throw new InvalidOperationException();
        var raw=JsonSerializer.SerializeToUtf8Bytes(new Envelope(Guid.NewGuid(),settings,stop));
        byte[] bytes;
        try{bytes=ProtectedData.Protect(raw,entropy,DataProtectionScope.CurrentUser);}
        finally{CryptographicOperations.ZeroMemory(raw);}
        Directory.CreateDirectory(folder);
        string temp=file+"."+Guid.NewGuid().ToString("N");
        try
        {
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {output.Write(bytes);output.Flush(true);}
            File.Move(temp,file);
            ticket=bytes;
        }
        finally{File.Delete(temp);}
    }

    internal void Consume()
    {
        if(ticket==null)throw new InvalidOperationException();
        string used=file+"."+Guid.NewGuid().ToString("N")+".used";
        File.Move(file,used);
        try
        {
            using var input=File.OpenRead(used);
            if(input.Length!=ticket.Length)throw new InvalidDataException();
            var bytes=new byte[ticket.Length];
            input.ReadExactly(bytes);
            if(!bytes.AsSpan().SequenceEqual(ticket))throw new InvalidDataException();
            ticket=null;
        }
        finally{File.Delete(used);}
    }

    internal void Clear()
    {
        try{File.Delete(file);}
        catch(DirectoryNotFoundException){}
        ticket=null;
    }
}
