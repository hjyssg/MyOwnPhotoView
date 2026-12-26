global using System.Windows.Controls;
global using System.Windows.Input;
global using System.Windows.Threading;
using System.ComponentModel;

public partial class MainWindow:Window,INotifyPropertyChanged {
    public event PropertyChangedEventHandler? PropertyChanged;
    public double TileWidth {get;private set;}=210;
    public double TileHeight=>TileWidth*.8;
    readonly string root;
    string current="";
    Entry[] entries=[],media=[];
    readonly Stack<string> history=new();
    readonly Dictionary<string,double> offsets=new();
    CancellationTokenSource navigation=new();
    readonly SemaphoreSlim workers=new(4), previews=new(2);
    readonly DispatcherTimer resize=new(){Interval=TimeSpan.FromMilliseconds(95)};
    ScrollViewer scroll=null!;
    int columns;
    public MainWindow(string path){
        root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        InitializeComponent();
        Loaded+=(_,_)=>{
            Wall.ApplyTemplate();
            scroll=(ScrollViewer)VisualTreeHelper.GetChild(VisualTreeHelper.GetChild(Wall,0),0);
            Navigate(root);
        };
        resize.Tick+=(_,_)=>{resize.Stop();if(scroll!=null)Layout(scroll.VerticalOffset);};
        Wall.SizeChanged+=(_,_)=>ScheduleLayout();
        SizeBar.ValueChanged+=(_,_)=>ScheduleLayout();
        Closed+=(_,_)=>{navigation.Cancel();CloseMedia();};
        InitPlayer();
        _=Task.Run(Library.TrimCache);
    }
    void ScheduleLayout(){resize.Stop();resize.Start();}
    void Layout(double offset){
        double space=Math.Max(300,Wall.ActualWidth-26);
        int count=Math.Max(1,(int)(space/SizeBar.Value));
        double width=Math.Floor(space/count)-2;
        if(columns!=count || width!=TileWidth){
            offset=offset/(TileHeight+43)*Math.Max(1,columns)/count*(width*.8+43);
            columns=count;TileWidth=width;PropertyChanged?.Invoke(this,new(null));
        }
        Wall.ItemsSource=entries.Chunk(count).ToArray();
        scroll.ScrollToVerticalOffset(offset);
    }
    async void Navigate(string path,bool remember=true){
        navigation.Cancel();navigation=new();
        var token=navigation.Token;
        Status.Text="读取目录…";
        try{
            var items=await Task.Run(()=>Library.Read(path,token),token);
            if(token.IsCancellationRequested)return;
            if(current!=""){
                offsets[current]=scroll.VerticalOffset;
                if(remember && current!=path)history.Push(current);
            }
            current=path;entries=items;media=items.Where(x=>!x.Folder).ToArray();
            Layout(offsets.GetValueOrDefault(path));
            Status.Text=$"{items.Length-media.Length} 个文件夹     {media.Count(x=>!x.Video)} 张照片     {media.Count(x=>x.Video)} 个视频";
            Crumbs.Children.Clear();
            string part=root;
            foreach(string name in new[]{Path.GetFileName(root)}.Concat(Path.GetRelativePath(root,path).Split('\\').Where(x=>x!="."))){
                if(Crumbs.Children.Count>0){
                    Crumbs.Children.Add(new TextBlock{Text=" › ",VerticalAlignment=VerticalAlignment.Center,Foreground=Brushes.Gray});
                    part=Path.Combine(part,name);
                }
                string dest=part;
                var b=new Button{Content=name,Background=Brushes.Transparent,ToolTip=dest};
                b.Click+=(_,_)=>Navigate(dest);Crumbs.Children.Add(b);
            }
            Trail.ScrollToRightEnd();
            Title=path+"   ·   PhotoExplorerX";
        }catch(OperationCanceledException){}catch(Exception ex){Status.Text=ex.Message;}
    }
    void Refresh(object? s,RoutedEventArgs e)=>Navigate(current==""?root:current,false);
    void Back(object? s,RoutedEventArgs e){if(history.TryPop(out var path))Navigate(path,false);else Up(s,e);}
    void Up(object? s,RoutedEventArgs e){if(current!=""&&current!=root)Navigate(Directory.GetParent(current)!.FullName);}
    void Open(object s,RoutedEventArgs args){
        if(((Button)s).DataContext is not Entry item)return;
        if(item.Folder)Navigate(item.Path);else ShowItem(Array.IndexOf(media,item));
    }

    void StopThumb(object s,RoutedEventArgs? args){
        var img=(Image)s;
        (img.Tag as CancellationTokenSource)?.Cancel();img.Tag=null;img.Source=null;img.ToolTip=null;
    }
    void ChangeThumb(object s,DependencyPropertyChangedEventArgs args){
        StopThumb(s,null);if(((Image)s).IsLoaded)StartThumb(s,null);
    }
    async void StartThumb(object s,RoutedEventArgs? args){
        var img=(Image)s;
        if(img.DataContext is not Entry item||img.Tag!=null)return;
        var source=new CancellationTokenSource();img.Tag=source;
        var token=source.Token;
        try{
            await Task.Delay(32,token);
            await previews.WaitAsync(token);
            try{
                var quick=await Task.Run(()=>Library.QuickPreview(item),token);
                if(!token.IsCancellationRequested && quick!=null)img.Source=quick;
            }finally{previews.Release();}
            await workers.WaitAsync(token);
            try{
                var picture=await Task.Run(()=>Library.Thumb(item,token,preview=>{
                    Dispatcher.InvokeAsync(()=>{if(!token.IsCancellationRequested && img.Source==null)img.Source=preview;});
                }),token);
                if(!token.IsCancellationRequested)img.Source=picture;
            }finally{workers.Release();}
        }catch(OperationCanceledException){}catch(Exception){if(!token.IsCancellationRequested)img.ToolTip="无法生成缩略图";}
    }
    void Keys(object s,KeyEventArgs e){
        if(e.Key==Key.F11)Full(null,e);
        else if(Viewer.IsVisible){
            switch(e.Key){
                case Key.Escape:case Key.Back:ExitView(null,e);break;
                case Key.Left:Prev(null,e);break;
                case Key.Right:Next(null,e);break;
                case Key.Space:Toggle(null,e);break;
                case Key.R:Rotate(null,e);break;
                default:return;
            }
        }else if(e.Key==Key.Back)Up(null,e);
        else if(e.Key==Key.F5)Refresh(null,e);
        else if(e.Key==Key.Escape&&WindowStyle==WindowStyle.None)Full(null,e);
        else return;
        e.Handled=true;
    }
    WindowState previous;
    void Full(object? s,RoutedEventArgs e){
        if(WindowStyle==WindowStyle.None){WindowState=WindowState.Normal;WindowStyle=WindowStyle.SingleBorderWindow;WindowState=previous;}
        else{previous=WindowState;WindowState=WindowState.Normal;WindowStyle=WindowStyle.None;WindowState=WindowState.Maximized;}
    }
}
