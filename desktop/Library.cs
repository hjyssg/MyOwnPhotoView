global using System.IO;
global using System.Windows;
global using System.Windows.Media;
global using System.Windows.Media.Imaging;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

record Entry(string Path,bool Folder,bool Video,long Stamp) {
    public string Name => System.IO.Path.GetFileName(Path);
    public string Mark => Folder ? "  目录  " : Video ? "  ▶ 视频  " : "";
    public Visibility TagVisible => Folder||Video ? Visibility.Visible:Visibility.Collapsed;
    public string Key => Path+"|"+Stamp;
}

static class Library {
    static readonly HashSet<string> Photos=new(".jpg .jpeg .png .heic .heif .webp .bmp .tif .tiff .avif .gif .jfif .arw .dng".Split(),StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> Movies=new(".mov .mp4 .m4v .avi .wmv .mkv .mts .m2ts .webm .mpg .3gp".Split(),StringComparer.OrdinalIgnoreCase);
    [System.Runtime.InteropServices.DllImport("shlwapi.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int StrCmpLogicalW(string a,string b);
    public static Entry[] Read(string dir,CancellationToken token){
        var list=new List<Entry>();
        foreach(var f in new DirectoryInfo(dir).EnumerateFileSystemInfos()){
            token.ThrowIfCancellationRequested();
            bool folder=f is DirectoryInfo,video=!folder && Movies.Contains(f.Extension);
            if(!folder&&!video&&!Photos.Contains(f.Extension))continue;
            list.Add(new(f.FullName,folder,video,f.LastWriteTimeUtc.Ticks));
        }
        list.Sort((a,b)=>a.Folder!=b.Folder?b.Folder.CompareTo(a.Folder):StrCmpLogicalW(a.Name,b.Name));
        return list.ToArray();
    }

    // Limit recursive work even when a year contains thousands of subfolders.
    static IEnumerable<Entry> Candidates(Entry root,CancellationToken token){
        var stack=new Stack<(Entry folder,int depth)>();
        stack.Push((root,0));
        var photos=new List<Entry>();
        Entry? video=null;
        int remaining=16,albums=0;
        while(stack.Count>0 && remaining-->0 && albums<3){
            var (folder,depth)=stack.Pop();
            if(folder.Name is "_trash" or "_不想看" or "恶心")continue;
            Entry[] items;
            try{
                if(File.GetAttributes(folder.Path).HasFlag(FileAttributes.ReparsePoint))continue;
                items=Read(folder.Path,token);
            }catch(IOException){continue;}catch(UnauthorizedAccessException){continue;}
            var pics=items.Where(x=>!x.Folder&&!x.Video).ToArray();
            video??=items.FirstOrDefault(x=>x.Video);
            if(pics.Length>0){
                albums++;
                int count=Math.Min(depth==0?9:3,pics.Length);
                for(int i=0;i<count;i++)photos.Add(pics[(int)((i+.5)*pics.Length/count)]);
                if(depth==0 && pics.Length>=6)break;
            }
            if(depth<6)foreach(var child in items.Where(x=>x.Folder).OrderBy(x=>x.Name.Length==4 && int.TryParse(x.Name,out _)))stack.Push((child,depth+1));
        }
        return photos.Count==0 && video!=null ? [video]:photos;
    }

    // Score detail near the centre, exposure, tonal range and colour.
    public static double Score(BitmapSource src){
        var small=new TransformedBitmap(src,new ScaleTransform(96.0/src.PixelWidth,96.0/src.PixelHeight));
        var rgb=new FormatConvertedBitmap(small,PixelFormats.Bgr32,null,0);
        int w=rgb.PixelWidth,h=rgb.PixelHeight,n=w*h;
        byte[] buf=new byte[4*n]; rgb.CopyPixels(buf,w*4,0);
        double sum=0,sq=0,edges=0,clip=0,chroma=0;
        var lum=new int[n];
        for(int i=0;i<n;i++){
            int b=buf[i*4],g=buf[i*4+1],r=buf[i*4+2];
            int l=lum[i]=(r*3+g*6+b)/10;
            sum+=l;sq+=l*l;
            if(l<14||l>243)clip++;
            chroma+=Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b));
            if(i>=w && i%w>0){
                double weight=Math.Abs(i%w-w/2)<w*.28 && Math.Abs(i/w-h/2)<h*.32 ? 1.6:.65;
                edges+=weight*Math.Min(65,Math.Abs(l-lum[i-1])+Math.Abs(l-lum[i-w]));
            }
        }
        double avg=sum/n;
        return edges/n+Math.Sqrt(Math.Max(0,sq/n-avg*avg))*.19+Math.Min(45,chroma/n)*.16
            -Math.Abs(avg-128)*.10-clip/n*48-(Math.Min(src.PixelWidth,src.PixelHeight)<110?12:0);
    }
    public static readonly string Cache=Path.Combine(AppContext.BaseDirectory,".cache","v1");
    public static void TrimCache(){
        try{
            if(!Directory.Exists(Cache))return;
            long total=0;
            foreach(var file in new DirectoryInfo(Cache).EnumerateFiles("*.jpg").OrderByDescending(x=>x.LastWriteTimeUtc)){
                total+=file.Length;
                if(total>1024L*1024*1024)file.Delete();
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    static string CachePath(Entry e)=>Path.Combine(Cache,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(e.Key)))+".jpg");
    public static BitmapSource? Thumb(Entry e,CancellationToken token, Action<BitmapSource>? preview=null){
        token.ThrowIfCancellationRequested();
        string file=CachePath(e);
        try{
            if(File.Exists(file)&&(!e.Folder||File.GetLastWriteTimeUtc(file)>DateTime.UtcNow.AddHours(-12)))
                return Decode(file,0);
        }catch(Exception){}
        BitmapSource? image=null;
        if(e.Folder){
            double best=double.NegativeInfinity;
            Entry? selected=null;
            foreach(var p in Candidates(e,token)){
                token.ThrowIfCancellationRequested();
                try{
                    var sample=Load(p,160,token);
                    if(selected==null && preview!=null){
                        if(sample.CanFreeze)sample.Freeze();
                        preview(sample);
                    }
                    double score=Score(sample);
                    if(score>best){image=sample;best=score;selected=p;}
                }catch(OperationCanceledException){throw;}catch(Exception){}
            }
            if(selected!=null && !selected.Video){
                try{image=Load(selected,384,token);}catch(OperationCanceledException){throw;}catch(Exception){}
            }
        }else image=Load(e,384,token);
        if(image!=null){
            token.ThrowIfCancellationRequested();
            try{
                Directory.CreateDirectory(Cache);
                var encoder=new JpegBitmapEncoder{QualityLevel=85};
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var ms=new MemoryStream();encoder.Save(ms);
                File.WriteAllBytes(file,ms.ToArray());
            }catch(Exception){}
        }
        return image;
    }
    public static BitmapSource? QuickPreview(Entry item){
        if(item.Folder || item.Video || !item.Path.EndsWith(".jpg",StringComparison.OrdinalIgnoreCase) || File.Exists(CachePath(item)))return null;
        try{
            using var input=File.OpenRead(item.Path);
            var f=BitmapFrame.Create(input,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
            if(f.Thumbnail is not {} small)return null;
            var copy=new WriteableBitmap(small);copy.Freeze();
            int rotation=(f.Metadata as BitmapMetadata)?.GetQuery("/app1/ifd/{ushort=274}") switch {
                (ushort)6=>90,(ushort)8=>270,(ushort)3=>180,_=>0};
            if(rotation==0)return copy;
            var img=new TransformedBitmap(copy,new RotateTransform(rotation));img.Freeze();return img;
        }catch(Exception){return null;}
    }
    public static BitmapSource Load(Entry e,int size,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(!e.Video)try{return Decode(e.Path,size);}catch(Exception){}
        var data=Run("ffmpeg",token,"-nostdin","-loglevel","error","-threads","2","-i",e.Path,"-frames:v","1","-vf",$"scale={size}:{size}:force_original_aspect_ratio=decrease","-f","image2pipe","-vcodec","bmp","-");
        using var stream=new MemoryStream(data);
        var frame=BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
        frame.Freeze();return frame;
    }

    static BitmapSource Decode(string path,int size){
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        int orient=1;
        var frame=BitmapFrame.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
        int w=frame.PixelWidth,h=frame.PixelHeight;
        try{if(frame.Metadata is BitmapMetadata meta && meta.GetQuery("/app1/ifd/{ushort=274}") is ushort value)orient=value;}catch(Exception){}
        if(size==160 && frame.Thumbnail is {} thumb && Math.Max(thumb.PixelWidth,thumb.PixelHeight)>=120){
            var copy=new WriteableBitmap(thumb);copy.Freeze();
            int degrees=orient switch{6=>90,8=>270,3=>180,_=>0};
            if(degrees==0)return copy;
            var rotated=new TransformedBitmap(copy,new RotateTransform(degrees));rotated.Freeze();return rotated;
        }
        stream.Position=0;
        var img=new BitmapImage();img.BeginInit();img.CacheOption=BitmapCacheOption.OnLoad;
        img.StreamSource=stream;
        if(size>0&&Math.Max(w,h)>size){if(w>=h)img.DecodePixelWidth=size;else img.DecodePixelHeight=size;}
        img.EndInit();img.Freeze();
        if(orient<=1)return img;
        Matrix m=orient switch {
            2=>new(-1,0,0,1,0,0),3=>new(-1,0,0,-1,0,0),4=>new(1,0,0,-1,0,0),
            5=>new(0,1,1,0,0,0),6=>new(0,1,-1,0,0,0),7=>new(0,-1,-1,0,0,0),
            8=>new(0,-1,1,0,0,0),_=>Matrix.Identity};
        var result=new TransformedBitmap(img,new MatrixTransform(m));result.Freeze();return result;
    }

    public static byte[] Run(string exe,CancellationToken token,params string[] args){
        var info=new ProcessStartInfo(exe+".exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
        foreach(var a in args)info.ArgumentList.Add(a);
        using var p=Process.Start(info)!;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(12000);
        using var reg=timeout.Token.Register(()=>{try{p.Kill();}catch(Exception){}});
        using var output=new MemoryStream();
        p.StandardOutput.BaseStream.CopyTo(output);p.WaitForExit();token.ThrowIfCancellationRequested();
        if(p.ExitCode!=0)throw new IOException("无法解码");
        return output.ToArray();
    }
}
