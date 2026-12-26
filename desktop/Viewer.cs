using System.Text;

public partial class MainWindow {
    int index,angle;
    bool muted,paused,updating;
    MediaElement? movie;
    CancellationTokenSource viewing=new();
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(180)};
    readonly Dictionary<string,BitmapSource> nearby=new();
    readonly SemaphoreSlim decoders=new(3);
    Matrix matrix=Matrix.Identity;
    Point? anchor;
    void InitPlayer(){
        timer.Tick+=(_,_)=>{
            if(movie==null||!movie.NaturalDuration.HasTimeSpan||Seek.IsMouseCaptureWithin)return;
            updating=true;
            var duration=movie.NaturalDuration.TimeSpan;
            Seek.Maximum=duration.TotalSeconds;Seek.Value=movie.Position.TotalSeconds;
            Clock.Text=$"{movie.Position:mm\\:ss} / {duration:mm\\:ss}";
            updating=false;
        };
        Seek.ValueChanged+=(_,_)=>{
            if(!updating&&movie?.NaturalDuration.HasTimeSpan==true)movie.Position=TimeSpan.FromSeconds(Seek.Value);
        };
    }
    void CloseMedia(){
        viewing.Cancel();timer.Stop();
        if(movie!=null){
            var old=movie;movie=null;old.Close();Player.Children.Clear();
        }
        Still.Source=null;Still.LayoutTransform=Transform.Identity;angle=0;
        matrix=Matrix.Identity;Still.RenderTransform=Transform.Identity;
        Hint.Text="";Clock.Text="";Seek.Value=0;
    }
    void ExitView(object? s,RoutedEventArgs e){
        CloseMedia();Viewer.Visibility=Visibility.Collapsed;nearby.Clear();
        if(Wall.Items.Count>0)Wall.ScrollIntoView(Wall.Items[(entries.Length-media.Length+index)/columns]);
        Wall.Focus();
    }
    void Prev(object? s,RoutedEventArgs e)=>ShowItem(index-1);
    void Next(object? s,RoutedEventArgs e)=>ShowItem(index+1);
    async Task<BitmapSource> Photo(Entry item,int size,CancellationToken token){
        if(nearby.TryGetValue(item.Key,out var hit))return hit;
        await decoders.WaitAsync(token);
        try{
            var result=await Task.Run(()=>Library.Load(item,size,token),token);
            token.ThrowIfCancellationRequested();nearby[item.Key]=result;return result;
        }finally{decoders.Release();}
    }
    async Task Warm(int i,int size,CancellationToken token){
        if(i<0||i>=media.Length||media[i].Video)return;
        try{await Photo(media[i],size,token);}catch(Exception){}
    }
    async void ShowItem(int i){
        if(i<0||i>=media.Length)return;
        CloseMedia();viewing=new();var token=viewing.Token;
        index=i;var item=media[i];
        Viewer.Visibility=Visibility.Visible;Viewer.Focus();
        Caption.Text=$"{i+1}  /  {media.Length}      {item.Name}";
        Controls.Visibility=item.Video?Visibility.Visible:Visibility.Collapsed;
        foreach(var key in nearby.Keys.ToArray())
            if(!media.Skip(Math.Max(0,i-1)).Take(3).Any(x=>x.Key==key))nearby.Remove(key);
        int size=Math.Clamp((int)(Math.Max(ActualWidth,ActualHeight)*VisualTreeHelper.GetDpi(this).DpiScaleX*1.35),1920,3840);
        try{
            if(item.Video){
                Still.Source=FindPreview(Wall,item);
                Hint.Text="正在打开视频…";
                await Task.Delay(70,token);
                PlayVideo(item,token);
            }else{
                if(!nearby.ContainsKey(item.Key)){
                    var row=Wall.ItemContainerGenerator.ContainerFromIndex((entries.Length-media.Length+i)/columns);
                    Still.Source=FindPreview(row,item);
                    if(Still.Source==null)Hint.Text="载入中…";
                }
                var image=await Photo(item,size,token);
                if(token.IsCancellationRequested)return;
                Still.Source=image;Hint.Text="";
            }
            _=Warm(i+1,size,token);_=Warm(i-1,size,token);
        }catch(OperationCanceledException){}catch(Exception){if(!token.IsCancellationRequested)Hint.Text="无法打开该文件，按方向键继续";}
    }
    static ImageSource? FindPreview(DependencyObject? node,Entry entry){
        if(node==null)return null;
        if(node is Image img && Equals(img.DataContext,entry))return img.Source;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            if(FindPreview(VisualTreeHelper.GetChild(node,i),entry) is {} result)return result;
        return null;
    }
    async void PlayVideo(Entry item,CancellationToken token){
        try{
            var m=new MediaElement{LoadedBehavior=MediaState.Manual,UnloadedBehavior=MediaState.Close,Stretch=Stretch.Uniform,IsMuted=muted};
            int rawWidth=0,rawHeight=0,rotation=0;
            void ApplyRotation(){
                if(movie!=m || angle!=0 || m.NaturalVideoWidth==0)return;
                if(Math.Abs(rotation)==90 && (m.NaturalVideoWidth>m.NaturalVideoHeight)!=(rawWidth>rawHeight))return;
                angle=rotation;m.LayoutTransform=new RotateTransform(angle);
            }
            movie=m;paused=false;Play.Content="暂停";
            m.MediaFailed+=(_,_)=>{if(movie==m)Hint.Text="系统无法播放此视频，请检查解码器";};
            m.MediaOpened+=(_,_)=>{if(movie==m){Still.Source=null;Hint.Text="";ApplyRotation();timer.Start();}};
            m.MediaEnded+=(_,_)=>{if(movie==m){paused=true;Play.Content="重播";}};
            Player.Children.Add(m);
            m.Source=new Uri(item.Path);m.Play();
            var info=await Task.Run(()=>Encoding.UTF8.GetString(Library.Run("ffprobe",token,"-v","error","-select_streams","v:0","-show_entries","stream=width,height:stream_side_data=rotation","-of","default=nw=1",item.Path)),token);
            if(movie!=m||angle!=0)return;
            int Value(string key)=>int.TryParse(info.Split('\n').FirstOrDefault(x=>x.StartsWith(key+"="))?.Split('=')[1],out int v)?v:0;
            rotation=-Value("rotation");rawWidth=Value("width");rawHeight=Value("height");
            ApplyRotation();
        }catch(Exception){if(!token.IsCancellationRequested&&movie==null)Hint.Text="视频打开失败";}
    }
    void Rotate(object? s,RoutedEventArgs e){
        angle=(angle+90)%360;
        ((FrameworkElement?)movie??Still).LayoutTransform=new RotateTransform(angle);
    }
    void Toggle(object? s,RoutedEventArgs e){
        if(movie==null)return;
        if(paused){
            if(Equals(Play.Content,"重播"))movie.Position=TimeSpan.Zero;
            movie.Play();
        }else movie.Pause();
        paused=!paused;Play.Content=paused?"播放":"暂停";
    }
    void Mute(object s,RoutedEventArgs e){
        muted=!muted;Audio.Content=muted?"开声":"静音";if(movie!=null)movie.IsMuted=muted;
    }
    void Wheel(object s,MouseWheelEventArgs e){
        e.Handled=true;
        if(Keyboard.Modifiers!=ModifierKeys.Control){ShowItem(index+(e.Delta<0?1:-1));return;}
        if(movie!=null)return;
        var p=e.GetPosition(Stage);
        double factor=Math.Clamp(matrix.M11*(e.Delta>0?1.25:.8),1,8)/matrix.M11;
        matrix.ScaleAt(factor,factor,p.X-Stage.ActualWidth/2,p.Y-Stage.ActualHeight/2);
        if(matrix.M11<=1.001)matrix=Matrix.Identity;
        Still.RenderTransform=new MatrixTransform(matrix);
    }
    void Down(object s,MouseButtonEventArgs e){
        if(movie!=null){Toggle(null,e);return;}
        if(e.ClickCount==2){
            matrix=matrix.IsIdentity?new Matrix(2,0,0,2,0,0):Matrix.Identity;
            Still.RenderTransform=new MatrixTransform(matrix);return;
        }
        anchor=e.GetPosition(Stage);Stage.CaptureMouse();
    }
    void Drag(object s,MouseEventArgs e){
        if(anchor is not Point start||matrix.IsIdentity||e.LeftButton!=MouseButtonState.Pressed)return;
        var p=e.GetPosition(Stage);matrix.Translate(p.X-start.X,p.Y-start.Y);
        Still.RenderTransform=new MatrixTransform(matrix);anchor=p;
    }
    void Release(object s,MouseButtonEventArgs e){
        Stage.ReleaseMouseCapture();
        if(anchor is Point start && matrix.IsIdentity){
            double dx=e.GetPosition(Stage).X-start.X;
            if(Math.Abs(dx)>80)ShowItem(index-Math.Sign(dx));
        }
        anchor=null;
    }
}
