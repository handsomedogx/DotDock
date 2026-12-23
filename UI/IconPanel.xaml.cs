using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DotDock;

internal partial class IconPanel : UserControl
{
    private readonly ObservableCollection<DockEntry> items=new();
    private readonly Dictionary<string,CheckBox> builtins=new();
    private readonly Dictionary<string,(DockEntry value,int index)> hidden=new();
    private readonly Dictionary<(string,string?),Tile> images=new();
    private readonly Stack<(DockEntry entry,int index)> removed=new();
    private readonly DispatcherTimer noteTimer=new(){Interval=TimeSpan.FromSeconds(1.9)};
    private DockEntry[] original=[];
    private int editing=-1;
    private bool refreshing;
    internal event Action<DockEntry[],int>? LayoutEdited;
    internal event Action? OpenMirrors;
    internal DockEntry[] Entries=>items.ToArray();
    internal CheckBox Builtin(string key)=>builtins[key];

    public IconPanel()
    {
        InitializeComponent();
        Rows.ItemsSource=items;
        noteTimer.Tick+=(_,_)=>{Note.Visibility=Visibility.Collapsed;noteTimer.Stop();};
        Unloaded+=(_,_)=>noteTimer.Stop();
        foreach(var entry in DockEntry.Defaults()) AddBuiltin(entry);
        BuiltinButton.Click+=(_,_)=>{ Show(BuiltinPage); RefreshChecks(); };
        BuiltinBack.Click+=(_,_)=>List();
        DetailBack.Click+=(_,_)=>List();
        AddAll.Click+=(_,_)=>{
            int first=items.Count;
            foreach(var entry in DockEntry.Defaults())
                if(IndexOf(entry)<0) items.Add(hidden.TryGetValue(entry.Key!,out var old)?old.value:entry);
            Changed(first);
        };
        Remove.Click+=(_,_)=>{
            if(editing<0) return;
            removed.Push((items[editing],editing));
            Remember(items[editing],editing);
            items.RemoveAt(editing);
            List();
            Changed();
        };
        Undo.Click+=(_,_)=>{
            while(removed.TryPop(out var row))
            {
                if(IndexOf(row.entry)>=0) continue;
                int index=Math.Min(row.index,items.Count);
                items.Insert(index,row.entry);
                Changed(index);
                return;
            }
            Undo.Visibility=Visibility.Collapsed;
        };
        Files.Click+=(_,_)=>Browse(false,true);
        Folders.Click+=(_,_)=>Browse(true,true);
        PickFile.Click+=(_,_)=>Browse(false,false);
        PickFolder.Click+=(_,_)=>Browse(true,false);
        Artwork.Click+=async (_,_)=>await BrowseImage();
        ArtworkButton.Click+=async (_,_)=>await BrowseImage();
        AliasInput.TextChanged+=(_,_)=>UpdateEntry();
        AliasInput.GotKeyboardFocus+=(_,_)=>{NameBorder.BorderBrush=(Brush)FindResource("Blue");AliasInput.SelectAll();};
        AliasInput.LostKeyboardFocus+=(_,_)=>{
            NameBorder.BorderBrush=new SolidColorBrush(Color.FromRgb(203,214,231));
            if(editing>=0 && string.IsNullOrWhiteSpace(AliasInput.Text)) AliasInput.Text=items[editing].OriginalLabel;
        };
        ItemSize.ValueChanged+=(_,_)=>{SizeText.Text=$"{ItemSize.Value:0}%";UpdateEntry();};
        Reflect.Checked+=(_,_)=>UpdateEntry();
        Reflect.Unchecked+=(_,_)=>UpdateEntry();
        MirrorSettings.Click+=(_,_)=>OpenMirrors?.Invoke();
        Revert.Click+=(_,_)=>{
            if(editing<0) return;
            var old=items[editing];
            Replace(new DockEntry(old.Key,old.Path));
        };
    }

    private static string Id(DockEntry e)=>e.Key??e.Path!;
    private int IndexOf(DockEntry entry)
    {
        for(int i=0;i<items.Count;i++)
            if(string.Equals(Id(items[i]),Id(entry),StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    // A desktop drop can still occur while this non-modal editor is open.
    // Merge incoming changes into the draft without resurrecting removed files.
    internal void Sync(DockEntry[] entries)
    {
        var previous=editing>=0?items[editing]:null;
        if(items.SequenceEqual(original))
        {
            items.Clear();
            foreach(var e in entries) items.Add(e);
        }
        else
        {
            var before=original.Select(Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var after=entries.Select(Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for(int i=items.Count-1;i>=0;i--)
                if(before.Contains(Id(items[i])) && !after.Contains(Id(items[i]))) items.RemoveAt(i);
            foreach(var e in entries)
                if(!before.Contains(Id(e)) && IndexOf(e)<0) items.Add(e);
        }
        original=entries;
        if(previous!=null)
        {
            int i=IndexOf(previous);
            if(i<0) List(); else Edit(i);
        }
        Changed();
    }

    private void AddBuiltin(DockEntry e)
    {
        var check=new CheckBox{Style=(Style)FindResource("Toggle"),VerticalAlignment=VerticalAlignment.Center,
            LayoutTransform=new ScaleTransform(.8,.8)};
        string key=e.Key!;
        builtins[key]=check;
        string label=key=="desktop"?"桌面图标开关":e.Label;
        AutomationProperties.SetName(check,label);
        var box=new DockPanel{Margin=new Thickness(10,0,10,0)};
        DockPanel.SetDock(check,Dock.Right);
        box.Children.Add(check);
        box.Children.Add(new Image{Source=DockIcons.Get(key),Width=28,Height=28,Margin=new(0,0,9,0)});
        box.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center,FontSize=13,TextTrimming=TextTrimming.CharacterEllipsis});
        var button=new Border{Background=new SolidColorBrush(Color.FromRgb(242,246,253)),CornerRadius=new CornerRadius(13),Child=box,
            Cursor=System.Windows.Input.Cursors.Hand,Margin=new(4,3,4,3)};
        button.MouseLeftButtonUp+=(_,args)=>{ if(!check.IsMouseOver) check.IsChecked=check.IsChecked!=true; args.Handled=true; };
        Choices.Children.Add(button);
        check.Checked+=(_,_)=>SetBuiltin(e,true);
        check.Unchecked+=(_,_)=>SetBuiltin(e,false);
    }

    private void Remember(DockEntry e,int index)
    {
        if(e.Key!=null) hidden[e.Key]=(e,index);
    }

    private void SetBuiltin(DockEntry entry,bool enabled)
    {
        if(refreshing) return;
        int i=IndexOf(entry);
        if(enabled && i<0)
        {
            var row=hidden.GetValueOrDefault(entry.Key!,(entry,items.Count));
            i=Math.Min(row.Item2,items.Count);
            items.Insert(i,row.Item1);
        }
        if(!enabled && i>=0)
        {
            Remember(items[i],i);
            items.RemoveAt(i);
        }
        Changed(i);
    }

    private void RefreshChecks()
    {
        refreshing=true;
        int count=0;
        foreach(var (key,box) in builtins)
        {
            box.IsChecked=items.Any(e=>e.Key==key);
            if(box.IsChecked==true) count++;
        }
        AddAll.IsEnabled=count<builtins.Count;
        ActiveCount.Text=$"已添加 {count} / {builtins.Count}";
        refreshing=false;
    }

    private void Changed(int index=-1)
    {
        Count.Text=$"{items.Count} 个图标";
        Empty.Visibility=items.Count==0?Visibility.Visible:Visibility.Collapsed;
        Undo.Visibility=removed.Any(e=>IndexOf(e.entry)<0)?Visibility.Visible:Visibility.Collapsed;
        if(BuiltinPage.Visibility==Visibility.Visible) RefreshChecks();
        if(index>=0 && index<items.Count && Library.Visibility==Visibility.Visible)
        {
            Rows.SelectedIndex=index;
            Rows.ScrollIntoView(items[index]);
        }
        LayoutEdited?.Invoke(Entries,index);
    }

    private void Notify(string text)
    {
        Notice.Text=text;
        Note.Visibility=Visibility.Visible;
        noteTimer.Stop();
        noteTimer.Start();
    }

    private void Show(Grid page)
    {
        Library.Visibility=BuiltinPage.Visibility=Detail.Visibility=Visibility.Collapsed;
        Note.Visibility=Visibility.Collapsed;
        page.Visibility=Visibility.Visible;
    }
    private void List()
    {
        int i=editing;
        editing=-1;
        Show(Library);
        if(i>=0 && i<items.Count) Rows.ScrollIntoView(items[i]);
    }

    private void EditRow(object sender,RoutedEventArgs e)=>Edit(items.IndexOf((DockEntry)((Button)sender).DataContext));
    private void MoveLeft(object sender,RoutedEventArgs e)=>Move(items.IndexOf((DockEntry)((Button)sender).DataContext),-1);
    private void MoveRight(object sender,RoutedEventArgs e)=>Move(items.IndexOf((DockEntry)((Button)sender).DataContext),1);
    internal void Move(int i,int direction)
    {
        int next=i+direction;
        if(i<0 || next<0 || next>=items.Count) { Notify("已经在最外侧"); return; }
        items.Move(i,next);
        Changed(next);
    }

    private void ShowImage(object sender,RoutedEventArgs e)=>LoadRow((Image)sender);
    private void ReplaceImage(object sender,DependencyPropertyChangedEventArgs e)=>LoadRow((Image)sender);
    private async void LoadRow(Image image)
    {
        image.Source=null;
        if(image.DataContext is not DockEntry e) return;
        var result=await ImageFor(e);
        if(ReferenceEquals(image.DataContext,e)) image.Source=result;
    }
    private Task<ImageSource> ImageFor(DockEntry e)
    {
        var key=(Id(e),e.Artwork);
        if(!images.TryGetValue(key,out var tile)) images[key]=tile=new Tile(e);
        return DockPainter.GetImageAsync(tile,true);
    }

    internal async void Edit(int index)
    {
        if(index<0 || index>=items.Count) return;
        refreshing=true;
        editing=index;
        var e=items[index];
        Show(Detail);
        AliasInput.Text=e.Label;
        ItemSize.Value=e.Size;
        SizeText.Text=e.Size+"%";
        Reflect.IsChecked=e.Reflect;
        Target.Text=e.Path??("内置 · "+e.OriginalLabel);
        Target.ToolTip=Target.Text;
        LargeIcon.Source=null;
        refreshing=false;
        var image=await ImageFor(e);
        if(editing==index && editing<items.Count && Id(items[index])==Id(e) && items[index].Artwork==e.Artwork) LargeIcon.Source=image;
    }

    private void Replace(DockEntry entry)
    {
        items[editing]=entry;
        Edit(editing);
        Changed(editing);
    }

    private void UpdateEntry()
    {
        if(refreshing || editing<0) return;
        var row=items[editing];
        string alias=AliasInput.Text.Trim();
        var value=row with {Alias=alias==row.OriginalLabel || alias==""?null:alias,
            Size=(int)ItemSize.Value, Reflect=Reflect.IsChecked==true};
        if(value==row) return;
        items[editing]=value;
        Changed(editing);
    }

    private void Browse(bool folder,bool add)
    {
        string[] paths;
        if(folder)
        {
            var dialog=new OpenFolderDialog{Multiselect=add,Title=add?"添加文件夹":"选择打开的文件夹"};
            if(dialog.ShowDialog(Window.GetWindow(this))!=true) return;
            paths=dialog.FolderNames;
        }
        else
        {
            var dialog=new OpenFileDialog{Multiselect=add,DereferenceLinks=false,Title=add?"添加应用、快捷方式或文件":"选择打开的应用或文件",
                Filter="所有文件|*.*|程序和快捷方式|*.exe;*.lnk;*.url;*.appref-ms"};
            if(dialog.ShowDialog(Window.GetWindow(this))!=true) return;
            paths=dialog.FileNames;
        }
        if(add) AddPaths(paths); else SetTarget(paths[0]);
    }
    internal void SetTarget(string path)
    {
        if(editing<0 || DockEntry.FromPaths([path]).FirstOrDefault() is not DockEntry entry) return;
        int duplicate=IndexOf(entry);
        if(duplicate>=0 && duplicate!=editing) { Notify("该目标已在 Dock 中"); return; }
        var old=items[editing];
        if(duplicate==editing) return;
        Replace(old with {Key=null,Path=entry.Path});
    }

    internal void AddPaths(string[] paths)
    {
        var initial=items.Count;
        foreach(var e in DockEntry.FromPaths(paths)) if(IndexOf(e)<0) items.Add(e);
        if(items.Count==initial) { Notify("所选项目已在 Dock 中"); return; }
        List();
        Changed(initial);
    }

    private async Task BrowseImage()
    {
        var picker=new OpenFileDialog{Filter="图标和图片|*.ico;*.png;*.jpg;*.jpeg",Title="选择图标图案"};
        if(picker.ShowDialog(Window.GetWindow(this))==true) await SetImage(picker.FileName);
    }

    internal async Task SetImage(string path)
    {
        if(editing<0) return;
        var entry=items[editing];
        var id=Id(entry);
        Artwork.IsEnabled=ArtworkButton.IsEnabled=false;
        try
        {
            var image=await CustomIcon.LoadAsync(path);
            if(editing<0 || editing>=items.Count || Id(items[editing])!=id || !IsVisible) return;
            if(image==null) { Notify("无法读取，请选用本地 PNG、ICO 或 JPG 图片"); return; }
            var updated=items[editing] with {Artwork=path};
            images[(id,path)]=new Tile(updated){Icon=image};
            Replace(updated);
        }
        finally { Artwork.IsEnabled=ArtworkButton.IsEnabled=true; }
    }

    private void Offer(object sender,DragEventArgs e)
    {
        e.Handled=true;
        e.Effects=DragDropEffects.None;
        if(!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects=(e.AllowedEffects & DragDropEffects.Link)!=0 ? DragDropEffects.Link : e.AllowedEffects & DragDropEffects.Copy;
    }
    private async void DropHere(object sender,DragEventArgs e)
    {
        Offer(sender,e);
        if(e.Effects==DragDropEffects.None || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        if(editing>=0 && ArtworkButton.IsMouseOver && files.Length==1 && CustomIcon.IsSupported(files[0]))
            await SetImage(files[0]);
        else AddPaths(files);
    }
}
