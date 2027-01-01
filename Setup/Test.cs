using System;
using System.IO;
using System.Drawing;
using System.Diagnostics;
using System.Windows.Forms;
using Microsoft.Win32;

static class Test
{
    [STAThread] static void Main(string[] args)
    {
        Wizard.EnableDpi();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        string id=Guid.NewGuid().ToString("N");
        string key=@"Software\SMQ-Setup-Test-"+id;
        var temp=Directory.CreateDirectory(Path.Combine(args[0],"test 安装 "+id)).FullName;
        var menu=Directory.CreateDirectory(Path.Combine(temp,"Menu")).FullName;
        var desktop=Directory.CreateDirectory(Path.Combine(temp,"Desktop")).FullName;
        var root=Path.Combine(temp,"Save My Quota");
        try
        {
            if(!Install.Runtime())throw new Exception(".NET runtime not detected");
            foreach(bool zh in new[]{true,false})
            using(var w=new Wizard(zh))
            {
                w.ShowInTaskbar=false;w.Opacity=0;
                w.Show();w.PerformLayout();w.Update();
                foreach(Control option in w.Controls)
                    if(option is CheckBox&&!((CheckBox)option).Checked)throw new Exception("desktop default");
                foreach(Control c in w.Controls)
                    if(!w.ClientRectangle.Contains(c.Bounds))throw new Exception("Clipped control: "+c.GetType().Name);
                foreach(Control button in w.Controls)
                    if(button is Button&&button.Visible)
                        foreach(Control label in w.Controls)
                            if(label is Label&&label.Visible&&label.Bounds.IntersectsWith(button.Bounds))
                                throw new Exception("Label covers button: "+button.Text);
                using(var image=new Bitmap(w.Width,w.Height))
                {
                    w.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));
                    image.Save(Path.Combine(args[0],zh?"setup-zh.png":"setup-en.png"),System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            if(Install.Destination(temp)!=root||Install.Destination(root)!=root)throw new Exception("custom location");
            try{Install.Destination(Path.Combine(temp,"bad%"));throw new Exception("unsafe path");}catch(IOException){}
            using(var cancel=new Wizard(true))
            {
                cancel.ShowInTaskbar=false;cancel.Opacity=0;cancel.Show();
                ((Button)cancel.CancelButton).PerformClick();
                if(!cancel.IsDisposed)throw new Exception("cancel");
            }
            using(var done=new Wizard(true))
            {
                done.ShowInTaskbar=false;done.Opacity=0;done.Show();
                foreach(int value in new[]{55,100})
                {
                    done.ShowProgress(value);
                    done.Update();
                    using(var image=new Bitmap(done.Width,done.Height))
                    {
                        done.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));
                        image.Save(Path.Combine(args[0],"setup-"+value+".png"),System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                var watch=Stopwatch.StartNew();
                while(!done.IsDisposed&&watch.ElapsedMilliseconds<7500){Application.DoEvents();System.Threading.Thread.Sleep(20);}
                if(!done.IsDisposed||watch.ElapsedMilliseconds<4500)throw new Exception("auto close");
            }
            Console.WriteLine("PASS custom folder, cancel, progress, completion, timed close");
            var link=Registration.Link(desktop);
            File.WriteAllText(link,"keep");
            try{Install.Run(root,key,menu,desktop,true);throw new Exception("shortcut collision");}catch(IOException){}
            if(Directory.Exists(root)||File.Exists(Registration.Link(menu))||File.ReadAllText(link)!="keep")throw new Exception("rollback");
            File.Delete(link);
            int last=0;
            Install.Run(root,key,menu,desktop,true,false,v=>{if(v<last)throw new Exception("progress");last=v;});
            if(last!=100)throw new Exception("incomplete");
            if(!File.Exists(link)||!File.Exists(Registration.Link(menu)))throw new Exception("shortcuts");
            using(var item=Registry.CurrentUser.OpenSubKey(key))
                if((string)item.GetValue("UninstallString")!="\""+Path.Combine(root,@"Resources\Uninstall.exe")+"\"")throw new Exception("registration");
            var exe=Path.Combine(root,Registration.Entry);
            using(var child=Process.Start(new ProcessStartInfo(exe,"sample"){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true}))
            {
                if(!child.WaitForExit(10000)||child.ExitCode!=0)throw new Exception("entry");
                var data=child.StandardOutput.ReadToEnd();
                if(!data.Contains("Resources")||!data.Contains("CodexReserve.exe")||!data.Contains(" hook"))throw new Exception("hook command");
            }
            try{Install.Run(root,key,menu,desktop,false);throw new Exception("existing directory");}catch(IOException){}
            File.WriteAllText(link,"user changed");
            Registration.Remove(root,key,menu,desktop);
            if(File.Exists(Registration.Link(menu))||File.ReadAllText(link)!="user changed"||Registry.CurrentUser.OpenSubKey(key)!=null)
                throw new Exception("removal");
            File.Delete(exe);
            File.Delete(Path.Combine(root,@"Resources\CodexReserve.exe"));
            if(!Install.Leftovers(root,key))throw new Exception("reinstall");
            var resource=Path.Combine(root,"Resources");
            foreach(var path in Directory.GetFiles(resource))
                if(Path.GetFileName(path).StartsWith("CodexReserve")||Path.GetFileName(path).StartsWith("SaveMyQuota")||Path.GetFileName(path)=="Core.dll")File.Delete(path);
            foreach(var path in Directory.GetFiles(Path.Combine(resource,"Update")))File.Delete(path);
            if(!Remnants.OriginalOnly(root))throw new Exception("original remnants");
            var guide=Path.Combine(root,"快速开始.txt");
            var bytes=File.ReadAllBytes(guide);
            File.AppendAllText(guide,"extra");
            if(Remnants.OriginalOnly(root))throw new Exception("changed document");
            File.WriteAllBytes(guide,bytes);
            Install.Run(root,key,menu,desktop,false,true);
            if(Directory.GetDirectories(temp,"*.backup-*").Length!=0)throw new Exception("unnecessary backup");
            Registration.Remove(root,key,menu,desktop);
            File.Delete(exe);
            File.Delete(Path.Combine(resource,"CodexReserve.exe"));
            File.WriteAllText(Path.Combine(root,"personal.txt"),"keep");
            Install.Run(root,key,menu,desktop,false,true);
            Console.WriteLine("PASS verified legacy cleanup, desktop default, modified guide and personal file protection");
            if(!File.Exists(exe)||Directory.GetDirectories(temp,"*.backup-*").Length!=1)throw new Exception("backup");
            Registration.Remove(root,key,menu,desktop);
            Console.WriteLine("PASS reinstall, recovery, bilingual setup, runtime, rollback, shortcuts, registration, public entry, collision and removal");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKey(key,false);
            Directory.Delete(temp,true);
        }
    }
}
