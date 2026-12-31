using System.IO; using System.Windows; using System.Windows.Controls; using System.Windows.Media; using System.Windows.Media.Imaging; using System.Diagnostics;
public static class P {
  [STAThread] public static void Main(string[] a) {
    var app = new Application(); var outDir = a[0]; Directory.CreateDirectory(outDir);
    app.Startup += async (_, _) => { try {
      foreach (var f in a.Skip(1)) foreach (var mode in new[]{"app","ohne","einmal"}) {
        var p = new MediaElement{LoadedBehavior=MediaState.Manual,UnloadedBehavior=MediaState.Manual,ScrubbingEnabled=true,IsMuted=true,Width=320,Height=180};
        var w = new Window{Width=360,Height=240,Content=p,Left=0,Top=0}; w.Show();
        var opened = new TaskCompletionSource<bool>(); p.MediaOpened += (_,_)=>opened.TrySetResult(true); p.MediaFailed += (_,e)=>{Console.WriteLine(e.ErrorException); opened.TrySetResult(false);};
        p.Source = new Uri(Path.GetFullPath(f)); p.Play(); p.Pause();
        await Task.WhenAny(opened.Task, Task.Delay(10000));
        if (mode!="ohne") p.Position=TimeSpan.Zero;
        if (mode=="app") { await Task.Delay(25); p.Position=TimeSpan.Zero; }
        await Task.Delay(700);
        var sw=Stopwatch.StartNew(); p.Play(); if (mode!="ohne") p.Position=TimeSpan.Zero;
        for (int i=0;i<24;i++) {
          var at=TimeSpan.FromMilliseconds(i*250)-sw.Elapsed; if(at>TimeSpan.Zero) await Task.Delay(at);
          var r=new RenderTargetBitmap(320,180,96,96,PixelFormats.Pbgra32); r.Render(p);
          var enc=new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(r));
          using(var s=File.Create($"{outDir}/{Path.GetFileNameWithoutExtension(f)}_{mode}_{i:00}.png")) enc.Save(s);
          if(i%4==0) Console.WriteLine($"{f} {mode} {sw.Elapsed.TotalSeconds:0.00}s pos {p.Position.TotalSeconds:0.00}");
        }
        p.Stop(); p.Close(); w.Close(); await Task.Delay(300);
      } } catch(Exception e){Console.WriteLine(e);} app.Shutdown(); };
    app.ShutdownMode=ShutdownMode.OnExplicitShutdown; app.Run();
  } }
