using System.Globalization;
using System.Text.Json;

namespace Reserve;

// The source text is the Chinese fallback. Only translate app-owned strings.
public static class Ui
{
    static readonly Lazy<Dictionary<string,string>> English=new(()=>{
        using var input=typeof(Ui).Assembly.GetManifestResourceStream("SaveMyQuota.English.json")!;
        return JsonSerializer.Deserialize<Dictionary<string,string>>(input)!;
    });
    static string Folder=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexReserve");
    public static bool IsEnglish {get;private set;}
    public static string Preference {get;private set;}="auto";
    public static void Initialize(string? folder=null,CultureInfo? culture=null)
    {
        string value="auto";
        try
        {
            string path=Path.Combine(folder??Folder,"language.txt");
            if(File.Exists(path)&&new FileInfo(path).Length<=16&&!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                value=File.ReadAllText(path).Trim();
        }
        catch(IOException){}
        catch(UnauthorizedAccessException){}
        Preference=value is "zh" or "en"?value:"auto";
        IsEnglish=Preference=="en"||Preference=="auto"&&(culture??CultureInfo.CurrentUICulture).TwoLetterISOLanguageName!="zh";
    }
    public static void Save(string value,string? folder=null)
    {
        if(value is not ("auto" or "zh" or "en"))throw new ArgumentException(nameof(value));
        string dir=folder??Folder;
        Directory.CreateDirectory(dir);
        string path=Path.Combine(dir,"language.txt");
        string tmp=path+"."+Guid.NewGuid().ToString("N");
        try
        {
            using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                stream.Write(System.Text.Encoding.ASCII.GetBytes(value));
            File.Move(tmp,path,true);
            Preference=value;
        }
        finally{File.Delete(tmp);}
    }
    public static string T(string source)=>IsEnglish?English.Value.GetValueOrDefault(source,source):source;
    public static string F(string source,params object?[] args)=>string.Format(CultureInfo.CurrentCulture,T(source),args);
}
