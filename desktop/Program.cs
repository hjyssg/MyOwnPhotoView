using System.Diagnostics;

public partial class MainWindow {
    [STAThread]
    static int Main(string[] args){
        var app=new Application();
        var window=new MainWindow(args.FirstOrDefault()??@"E:\_Photo");
        if(args.Contains("--test")){
            window.ShowInTaskbar=false;
            window.Loaded+=async (_,_)=>{
                var log=Path.Combine(AppContext.BaseDirectory,"checks.log");
                void Log(string msg)=>File.AppendAllText(log,msg+Environment.NewLine);
                try{
                    var watch=Stopwatch.StartNew();
                    while(window.current=="" && watch.ElapsedMilliseconds<5000)await Task.Delay(25);

                    Log($"media {window.media.Length}, {watch.ElapsedMilliseconds} ms, rows {window.Wall.Items.Count}");
                    await Task.Delay(1400);
                    Log($"visible thumbnails {window.entries.Take(20).Count(x=>FindPreview(window.Wall,x)!=null)}");
                    if(window.media.Length==0){
                        await Task.Delay(15500);
                        Log("covers: "+string.Join(", ",window.entries.Where(x=>FindPreview(window.Wall,x)!=null).Select(x=>x.Name)));
                        window.Close();return;
                    }
                    var video=Array.FindIndex(window.media,x=>x.Video);
                    var mov=Array.FindIndex(window.media,x=>x.Path.EndsWith(".mov",StringComparison.OrdinalIgnoreCase));
                    foreach(var i in new[]{Array.FindIndex(window.media,x=>!x.Video),video,mov,Array.FindLastIndex(window.media,x=>!x.Video)}){
                        if(i<0)continue;
                        window.ShowItem(i);
                        await Task.Delay(window.media[i].Video?3000:1300);
                        Log($"{i} image {(window.Still.Source as BitmapSource)?.PixelWidth} video {window.movie?.NaturalVideoWidth} position {window.movie?.Position} angle {window.angle} {window.Hint.Text}");
                    }
                    window.ExitView(null,new());
                    var dir=new DirectoryInfo(window.current);
                    var cover=await Task.Run(()=>Library.Thumb(new(dir.FullName,true,false,dir.LastWriteTimeUtc.Ticks),default));
                    Log($"cover {cover?.PixelWidth}x{cover?.PixelHeight}");
                }catch(Exception ex){Log(ex.ToString());}
                window.Close();
            };
        }
        return app.Run(window);
    }
}
